using System.Diagnostics;
using Basler.Pylon;
using BaslerScope.Core;

namespace BaslerScope.Pylon;

/// <summary>
/// Source d'acquisition matérielle Basler GigE via le SDK officiel <c>Basler.Pylon</c>.
/// Compatible SFNC 1.x (<c>acA</c>) et SFNC 2.x (<c>a2A</c>), reconnexion automatique toutes les 2 s,
/// et sérialisation complète des accès GenApi sur une tâche de supervision unique (zéro deadlock).
/// </summary>
public sealed class BaslerCameraSource : ICameraSource
{
    private const int GrabBufferCount = 16;
    private const long GigEHeartbeatTimeoutMs = 1_500;
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(2.0);
    private static readonly TimeSpan AutoExposurePollInterval = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan IdleSupervisorInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan AutoExposureTimeout = TimeSpan.FromSeconds(3.0);
    private static readonly EventHandler<EventArgs> AcquireContinuousHandler = static (sender, args) =>
    {
        if (sender is not null)
        {
            Configuration.AcquireContinuous(sender, args);
        }
    };

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _wakeSignal = new(0, int.MaxValue);

    private CancellationTokenSource? _supervisorCts;
    private Task? _supervisorTask;

    private CameraCapabilities? _capabilities;
    private int _state = (int)CameraConnectionState.Disconnected;
    private string? _lastStateDetail;
    private int _disposed;
    private int _isGrabStopping;
    private int _connectionLostFlag;

    private long _frameCounter;
    private long _transportErrorCount;

    private double _currentExposureUs = 10_000.0;
    private double _pendingExposureUs;
    private int _hasPendingExposure;
    private int _hasUserRequestedExposure;
    private double _lastUserRequestedExposureUs;
    private int _autoOnceRequested;

    public CameraConnectionState State => (CameraConnectionState)Volatile.Read(ref _state);

    public CameraCapabilities? Capabilities => Volatile.Read(ref _capabilities);

    public long TransportErrorCount => Interlocked.Read(ref _transportErrorCount);

    public double ExposureUs
    {
        get => Volatile.Read(ref _currentExposureUs);
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Exposure must be a finite positive value in microseconds.");
            }

            CameraCapabilities? caps = Capabilities;
            double clamped = caps is not null
                ? Math.Clamp(value, caps.MinExposureUs, caps.MaxExposureUs)
                : value;

            Volatile.Write(ref _currentExposureUs, clamped);
            Volatile.Write(ref _pendingExposureUs, clamped);
            Volatile.Write(ref _lastUserRequestedExposureUs, clamped);
            Volatile.Write(ref _hasUserRequestedExposure, 1);
            Interlocked.Exchange(ref _autoOnceRequested, 0);
            Interlocked.Exchange(ref _hasPendingExposure, 1);
            SignalSupervisor();
        }
    }

    public event FrameReceivedHandler? FrameReceived;
    public event Action<CameraConnectionState, string?>? StateChanged;
    public event Action<double>? ExposureChanged;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_supervisorTask is { IsCompleted: false })
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _supervisorCts = cts;
            _supervisorTask = Task.Run(() => RunSupervisorLoopAsync(cts.Token), CancellationToken.None);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? taskToWait;
        CancellationTokenSource? ctsToCancel;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ctsToCancel = _supervisorCts;
            taskToWait = _supervisorTask;
            _supervisorCts = null;
            _supervisorTask = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (ctsToCancel is not null)
        {
            await ctsToCancel.CancelAsync().ConfigureAwait(false);
            SignalSupervisor();
        }

        if (taskToWait is not null)
        {
            try
            {
                await taskToWait.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Arrêt demandé par l'appelant.
            }
        }

        ctsToCancel?.Dispose();

        if (Volatile.Read(ref _disposed) == 0)
        {
            SetState(CameraConnectionState.Disconnected, "Acquisition arrêtée");
        }
    }

    public void TriggerAutoExposureOnce()
    {
        ThrowIfDisposed();
        Interlocked.Exchange(ref _hasPendingExposure, 0);
        Interlocked.Exchange(ref _autoOnceRequested, 1);
        SignalSupervisor();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _isGrabStopping, 1);

        CancellationTokenSource? cts = Interlocked.Exchange(ref _supervisorCts, null);
        Task? task = Interlocked.Exchange(ref _supervisorTask, null);

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Déjà fermé.
            }

            SignalSupervisor();
        }

        // Attente bornée pour ne jamais figer le thread UI si une ouverture réseau GigE est en cours.
        // Le bloc finally de RunSupervisorLoopAsync reste l'unique propriétaire de TeardownCameraInstance.
        bool completedQuickly = false;
        if (task is not null)
        {
            try
            {
                completedQuickly = task.Wait(TimeSpan.FromMilliseconds(300));
            }
            catch (AggregateException)
            {
                completedQuickly = true;
            }
        }
        else
        {
            completedQuickly = true;
        }

        if (completedQuickly)
        {
            cts?.Dispose();
        }
        else if (task is not null && cts is not null)
        {
            _ = task.ContinueWith(
                static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                cts,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        SetState(CameraConnectionState.Disconnected, "Source fermée");
    }

    private async Task RunSupervisorLoopAsync(CancellationToken cancellationToken)
    {
        SetState(CameraConnectionState.Connecting, "Recherche caméra Basler GigE...");

        while (!cancellationToken.IsCancellationRequested)
        {
            ICameraInfo? gigEDevice = TryFindFirstGigECamera();
            if (gigEDevice is null)
            {
                SetState(CameraConnectionState.Disconnected, "Aucune caméra GigE — reconnexion auto (2 s)");
                if (!await WaitDelayOrCancelAsync(ReconnectInterval, cancellationToken).ConfigureAwait(false))
                {
                    break;
                }

                continue;
            }

            Camera? camera = null;
            try
            {
                string modelHint = gigEDevice.ContainsKey(CameraInfoKey.ModelName)
                    ? (gigEDevice[CameraInfoKey.ModelName] ?? "Basler GigE")
                    : "Basler GigE";
                SetState(CameraConnectionState.Connecting, $"Ouverture {modelHint}...");

                Volatile.Write(ref _connectionLostFlag, 0);
                Volatile.Write(ref _isGrabStopping, 0);

                camera = new Camera(gigEDevice);
                camera.CameraOpened += AcquireContinuousHandler;
                camera.ConnectionLost += OnCameraConnectionLost;

                camera.Open();

                ProbedCameraSession session = ConfigureAndProbeCamera(camera);
                Volatile.Write(ref _capabilities, session.Capabilities);
                Volatile.Write(ref _currentExposureUs, session.InitialExposureUs);

                SetState(CameraConnectionState.Connected, session.Capabilities.ModelName);
                ExposureChanged?.Invoke(session.InitialExposureUs);

                camera.Parameters[PLCameraInstance.MaxNumBuffer].TrySetValue(GrabBufferCount, IntegerValueCorrection.Nearest);
                camera.Parameters[PLCameraInstance.OutputQueueSize].TrySetValue(1, IntegerValueCorrection.Nearest);

                IStreamGrabber grabber = camera.StreamGrabber
                    ?? throw new InvalidOperationException("StreamGrabber Basler indisponible.");
                grabber.ImageGrabbed += OnStreamGrabberImageGrabbed;
                grabber.Start(GrabStrategy.LatestImages, GrabLoop.ProvidedByStreamGrabber);

                SetState(CameraConnectionState.Grabbing, $"{session.Capabilities.ModelName} (GigE)");

                await MonitorActiveSessionAsync(camera, session, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    SetState(CameraConnectionState.Disconnected, $"Déconnectée ({CompactMessage(ex.Message)}) — reconnexion auto...");
                }
            }
            finally
            {
                TeardownCameraInstance(camera);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            SetState(CameraConnectionState.Disconnected, "Caméra déconnectée — reconnexion auto (2 s)");
            if (!await WaitDelayOrCancelAsync(ReconnectInterval, cancellationToken).ConfigureAwait(false))
            {
                break;
            }
        }
    }

    private async Task MonitorActiveSessionAsync(
        Camera camera,
        ProbedCameraSession session,
        CancellationToken cancellationToken)
    {
        bool monitoringAutoOnce = false;
        long autoOnceDeadlineTicks = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (Volatile.Read(ref _connectionLostFlag) != 0 || !camera.IsConnected)
            {
                return;
            }

            // 1. Traitement prioritaire d'une demande Auto Exposure Once.
            if (Interlocked.Exchange(ref _autoOnceRequested, 0) != 0)
            {
                Interlocked.Exchange(ref _hasPendingExposure, 0);
                if (TryStartAutoExposureOnce(camera, session))
                {
                    monitoringAutoOnce = true;
                    autoOnceDeadlineTicks = Stopwatch.GetTimestamp() + (long)(AutoExposureTimeout.TotalSeconds * Stopwatch.Frequency);
                }
            }

            // 2. Application d'une consigne manuelle d'exposition (coalescée depuis le slider UI).
            if (Interlocked.Exchange(ref _hasPendingExposure, 0) != 0)
            {
                monitoringAutoOnce = false;
                double requestedUs = Volatile.Read(ref _pendingExposureUs);
                if (TryApplyManualExposure(camera, session, requestedUs, out double appliedUs))
                {
                    Volatile.Write(ref _currentExposureUs, appliedUs);
                    Volatile.Write(ref _lastUserRequestedExposureUs, appliedUs);
                }
            }

            // 3. Suivi non bloquant de la convergence de ExposureAuto = Once.
            if (monitoringAutoOnce)
            {
                if (TryPollAutoExposure(
                        camera,
                        session,
                        timedOut: Stopwatch.GetTimestamp() >= autoOnceDeadlineTicks,
                        out double polledUs,
                        out bool finished))
                {
                    double previous = Volatile.Read(ref _currentExposureUs);
                    Volatile.Write(ref _currentExposureUs, polledUs);

                    if (finished)
                    {
                        Volatile.Write(ref _lastUserRequestedExposureUs, polledUs);
                        Volatile.Write(ref _hasUserRequestedExposure, 1);
                        monitoringAutoOnce = false;
                        ExposureChanged?.Invoke(polledUs);
                    }
                    else if (Math.Abs(polledUs - previous) >= 0.5)
                    {
                        ExposureChanged?.Invoke(polledUs);
                    }
                }
                else
                {
                    monitoringAutoOnce = false;
                }
            }

            TimeSpan waitDuration = monitoringAutoOnce ? AutoExposurePollInterval : IdleSupervisorInterval;
            try
            {
                await _wakeSignal.WaitAsync(waitDuration, cancellationToken).ConfigureAwait(false);
                DrainExtraWakeSignals();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private ProbedCameraSession ConfigureAndProbeCamera(Camera camera)
    {
        IParameterCollection parameters = camera.Parameters;

        string modelName = ReadCameraInfoOrNode(camera, CameraInfoKey.ModelName, "DeviceModelName", "Basler GigE");
        string serialNumber = ReadCameraInfoOrNode(camera, CameraInfoKey.SerialNumber, "DeviceSerialNumber", "UNKNOWN");

        // Détection rapide de coupure PoE / dongle USB-RJ45 hors session de débogage pas-à-pas.
        if (!Debugger.IsAttached)
        {
            TrySetHeartbeatTimeout(parameters, GigEHeartbeatTimeoutMs);
        }

        // Forcer Mono8 à l'ouverture si disponible et modifiable.
        if (parameters.Contains("PixelFormat") && parameters[(EnumName)"PixelFormat"] is IEnumParameter pixelFormat)
        {
            if (pixelFormat.IsWritable && pixelFormat.CanSetValue("Mono8"))
            {
                try
                {
                    pixelFormat.SetValue("Mono8");
                }
                catch
                {
                    // Certains firmwares verrouillent PixelFormat selon le mode actif.
                }
            }
        }

        int maxWidth = ReadMaxIntParameter(parameters, "Width", fallback: 1626);
        int maxHeight = ReadMaxIntParameter(parameters, "Height", fallback: 1236);

        // Plafond de sécurité sur la limite haute d'auto-exposition (500 ms max dans le noir).
        CapAutoExposureUpperLimit(parameters, "AutoExposureTimeUpperLimit", "AutoExposureTimeLowerLimit");
        CapAutoExposureUpperLimit(parameters, "AutoExposureTimeAbsUpperLimit", "AutoExposureTimeAbsLowerLimit");

        // Sondage dynamique SFNC 2.x (ExposureTime) puis SFNC 1.x (ExposureTimeAbs).
        string? exposureNodeName = ProbeFloatNode(parameters, "ExposureTime")
                                   ?? ProbeFloatNode(parameters, "ExposureTimeAbs");

        double minExposureUs = 50.0;
        double maxExposureUs = ExposureScale.ErgonomicMaxExposureUs;
        double currentExposureUs = 10_000.0;

        if (exposureNodeName is not null)
        {
            IFloatParameter expParam = parameters[(FloatName)exposureNodeName];
            minExposureUs = Math.Max(1.0, expParam.GetMinimum());
            maxExposureUs = Math.Max(minExposureUs, expParam.GetMaximum());
            currentExposureUs = Math.Clamp(expParam.GetValue(), minExposureUs, maxExposureUs);
        }

        // Sondage dynamique de ExposureAuto (Once / Off).
        string? exposureAutoNodeName = null;
        bool supportsAutoOnce = false;
        if (parameters.Contains("ExposureAuto"))
        {
            IEnumParameter autoParam = parameters[(EnumName)"ExposureAuto"];
            if (autoParam.IsReadable)
            {
                exposureAutoNodeName = "ExposureAuto";
                supportsAutoOnce = autoParam.IsWritable && autoParam.CanSetValue("Once");
            }
        }

        bool supportsGain = (parameters.Contains("Gain") && parameters[(FloatName)"Gain"].IsReadable)
                            || (parameters.Contains("GainRaw") && parameters[(IntegerName)"GainRaw"].IsReadable);

        double nominalFps = ReadResultingFps(parameters, fallback: 20.0);

        var capabilities = new CameraCapabilities(
            ModelName: modelName,
            SerialNumber: serialNumber,
            MaxWidth: maxWidth,
            MaxHeight: maxHeight,
            MinExposureUs: minExposureUs,
            MaxExposureUs: maxExposureUs,
            NominalFps: nominalFps,
            SupportsAutoExposureOnce: supportsAutoOnce,
            SupportsGain: supportsGain);

        var session = new ProbedCameraSession(
            capabilities,
            exposureNodeName,
            exposureAutoNodeName,
            currentExposureUs);

        // Si l'utilisateur avait déjà réglé une exposition avant une reconnexion PoE, on la restaure proprement.
        if (Volatile.Read(ref _hasUserRequestedExposure) != 0 && exposureNodeName is not null)
        {
            double targetToRestore = Volatile.Read(ref _lastUserRequestedExposureUs);
            if (TryApplyManualExposure(camera, session, targetToRestore, out double restoredUs))
            {
                return session with { InitialExposureUs = restoredUs };
            }
        }

        return session;
    }

    private static bool TryApplyManualExposure(
        Camera camera,
        ProbedCameraSession session,
        double requestedUs,
        out double appliedUs)
    {
        appliedUs = requestedUs;
        if (session.ExposureNodeName is null || !camera.IsConnected)
        {
            return false;
        }

        try
        {
            IParameterCollection parameters = camera.Parameters;

            // Si ExposureAuto est actif (Once / Continuous), le repasser à Off pour déverrouiller l'écriture manuelle.
            if (session.ExposureAutoNodeName is not null)
            {
                IEnumParameter autoParam = parameters[(EnumName)session.ExposureAutoNodeName];
                if (autoParam.IsReadable && autoParam.IsWritable && autoParam.GetValue() != "Off" && autoParam.CanSetValue("Off"))
                {
                    autoParam.SetValue("Off");
                }
            }

            IFloatParameter expParam = parameters[(FloatName)session.ExposureNodeName];
            if (!expParam.IsReadable || !expParam.IsWritable)
            {
                return false;
            }

            double minUs = Math.Max(1.0, expParam.GetMinimum());
            double maxUs = Math.Max(minUs, expParam.GetMaximum());
            double? incrementUs = expParam.GetIncrement();

            double snapped = ExposureScale.SnapToCameraBounds(requestedUs, minUs, maxUs, incrementUs);
            expParam.SetValue(snapped);
            appliedUs = expParam.IsReadable ? expParam.GetValue() : snapped;
            return true;
        }
        catch
        {
            // Ignorer toute erreur transitoire GenApi/GVCP (ex. câble débranché simultanément).
            return false;
        }
    }

    private static bool TryStartAutoExposureOnce(Camera camera, ProbedCameraSession session)
    {
        if (session.ExposureAutoNodeName is null || !camera.IsConnected)
        {
            return false;
        }

        try
        {
            IEnumParameter autoParam = camera.Parameters[(EnumName)session.ExposureAutoNodeName];
            if (!autoParam.IsWritable || !autoParam.CanSetValue("Once"))
            {
                return false;
            }

            autoParam.SetValue("Once");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryPollAutoExposure(
        Camera camera,
        ProbedCameraSession session,
        bool timedOut,
        out double currentExposureUs,
        out bool finished)
    {
        currentExposureUs = 0.0;
        finished = true;

        if (session.ExposureNodeName is null || !camera.IsConnected)
        {
            return false;
        }

        try
        {
            IParameterCollection parameters = camera.Parameters;

            if (session.ExposureAutoNodeName is not null)
            {
                IEnumParameter autoParam = parameters[(EnumName)session.ExposureAutoNodeName];
                if (autoParam.IsReadable)
                {
                    string mode = autoParam.GetValue();
                    if (mode == "Off")
                    {
                        finished = true;
                    }
                    else if (timedOut)
                    {
                        if (autoParam.IsWritable && autoParam.CanSetValue("Off"))
                        {
                            autoParam.SetValue("Off");
                        }

                        finished = true;
                    }
                    else
                    {
                        finished = false;
                    }
                }
            }

            IFloatParameter expParam = parameters[(FloatName)session.ExposureNodeName];
            if (!expParam.IsReadable)
            {
                return false;
            }

            currentExposureUs = expParam.GetValue();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void OnCameraConnectionLost(object? sender, EventArgs e)
    {
        // Anti-deadlock strict : aucun appel pylon bloquant ni UI synchrone dans ce callback.
        Volatile.Write(ref _connectionLostFlag, 1);
        SignalSupervisor();
    }

    private void OnStreamGrabberImageGrabbed(object? sender, ImageGrabbedEventArgs e)
    {
        // Libération déterministe immédiate du buffer vers le pool de 16 buffers du StreamGrabber.
        using IGrabResult grabResult = e.GrabResult;

        if (Volatile.Read(ref _isGrabStopping) != 0 || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (!grabResult.GrabSucceeded)
        {
            // Trame GigE incomplète (ex. 0xE1000014 sur dongle USB-RJ45) : pas d'exception, pas de déconnexion.
            Interlocked.Increment(ref _transportErrorCount);
            return;
        }

        int width = grabResult.Width;
        int height = grabResult.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        int paddingX = Math.Max(0, grabResult.PaddingX);
        int stride = checked(width + paddingX);
        int requiredBytes = checked(stride * height);

        ReadOnlySpan<byte> pixels;
        if (grabResult.PixelData is byte[] managedBuffer)
        {
            if (managedBuffer.Length < requiredBytes)
            {
                Interlocked.Increment(ref _transportErrorCount);
                return;
            }

            pixels = managedBuffer.AsSpan(0, requiredBytes);
        }
        else
        {
            nint ptr = grabResult.PixelDataPointer;
            if (ptr == 0 || grabResult.PayloadSize < requiredBytes)
            {
                Interlocked.Increment(ref _transportErrorCount);
                return;
            }

            unsafe
            {
                pixels = new ReadOnlySpan<byte>((void*)ptr, requiredBytes);
            }
        }

        FrameReceivedHandler? handler = FrameReceived;
        if (handler is null)
        {
            return;
        }

        long frameNumber = Interlocked.Increment(ref _frameCounter);
        var view = new FrameView(pixels, width, height, stride, frameNumber, Stopwatch.GetTimestamp());
        handler(in view);
    }

    private void TeardownCameraInstance(Camera? camera)
    {
        if (camera is null)
        {
            return;
        }

        Volatile.Write(ref _isGrabStopping, 1);

        try
        {
            camera.CameraOpened -= AcquireContinuousHandler;
            camera.ConnectionLost -= OnCameraConnectionLost;
        }
        catch
        {
            // Ignorer à la fermeture.
        }

        IStreamGrabber? grabber = camera.StreamGrabber;
        if (grabber is not null)
        {
            try
            {
                grabber.ImageGrabbed -= OnStreamGrabberImageGrabbed;
            }
            catch
            {
                // Ignorer à la fermeture.
            }

            try
            {
                if (grabber.IsGrabbing)
                {
                    grabber.Stop();
                }
            }
            catch
            {
                // Peut échouer si le périphérique a déjà disparu physiquement.
            }
        }

        try
        {
            if (camera.IsOpen)
            {
                camera.Close();
            }
        }
        catch
        {
            // Ignorer si déjà fermée suite à ConnectionLost.
        }

        try
        {
            camera.Dispose();
        }
        catch
        {
            // Nettoyage final sans propagation.
        }
    }

    private static ICameraInfo? TryFindFirstGigECamera()
    {
        try
        {
            List<ICameraInfo> devices = CameraFinder.Enumerate(DeviceType.GigE);
            return devices.Count > 0 ? devices[0] : null;
        }
        catch
        {
            return null;
        }
    }

    private static void TrySetHeartbeatTimeout(IParameterCollection parameters, long timeoutMs)
    {
        try
        {
            IIntegerParameter heartbeat = parameters[PLTransportLayer.HeartbeatTimeout];
            if (heartbeat.IsReadable && heartbeat.IsWritable)
            {
                long clamped = Math.Clamp(timeoutMs, heartbeat.GetMinimum(), heartbeat.GetMaximum());
                heartbeat.SetValue(clamped);
            }
        }
        catch
        {
            // Paramètre absent sur certains transports émulés.
        }
    }

    private static void CapAutoExposureUpperLimit(
        IParameterCollection parameters,
        string upperNodeName,
        string lowerNodeName)
    {
        try
        {
            if (!parameters.Contains(upperNodeName))
            {
                return;
            }

            IFloatParameter upper = parameters[(FloatName)upperNodeName];
            if (!upper.IsReadable || !upper.IsWritable)
            {
                return;
            }

            double minAllowed = Math.Max(1.0, upper.GetMinimum());
            double maxAllowed = Math.Max(minAllowed, upper.GetMaximum());
            double desiredCap = Math.Min(maxAllowed, ExposureScale.ErgonomicMaxExposureUs);
            double snappedCap = ExposureScale.SnapToCameraBounds(desiredCap, minAllowed, maxAllowed, upper.GetIncrement());

            // Si une ancienne limite basse dans la caméra dépasse 500 ms, la rabaisser d'abord pour éviter un conflit GenApi.
            if (parameters.Contains(lowerNodeName))
            {
                IFloatParameter lower = parameters[(FloatName)lowerNodeName];
                if (lower.IsReadable && lower.GetValue() > snappedCap && lower.IsWritable)
                {
                    lower.SetValue(lower.GetMinimum());
                }
            }

            if (upper.GetValue() > snappedCap)
            {
                upper.SetValue(snappedCap);
            }
        }
        catch
        {
            // Optionnel selon les modèles de caméras.
        }
    }

    private static string? ProbeFloatNode(IParameterCollection parameters, string nodeName)
    {
        try
        {
            if (parameters.Contains(nodeName))
            {
                IFloatParameter param = parameters[(FloatName)nodeName];
                if (param.IsReadable)
                {
                    return nodeName;
                }
            }
        }
        catch
        {
            // Ignorer et passer au nœud suivant.
        }

        return null;
    }

    private static int ReadMaxIntParameter(IParameterCollection parameters, string nodeName, int fallback)
    {
        try
        {
            if (parameters.Contains(nodeName))
            {
                IIntegerParameter param = parameters[(IntegerName)nodeName];
                if (param.IsReadable)
                {
                    long max = param.GetMaximum();
                    if (max is > 0 and <= int.MaxValue)
                    {
                        return (int)max;
                    }
                }
            }
        }
        catch
        {
            // Fallback.
        }

        return fallback;
    }

    private static double ReadResultingFps(IParameterCollection parameters, double fallback)
    {
        string[] candidates = ["ResultingFrameRate", "ResultingFrameRateAbs", "AcquisitionFrameRate", "AcquisitionFrameRateAbs"];
        foreach (string name in candidates)
        {
            try
            {
                if (parameters.Contains(name))
                {
                    IFloatParameter param = parameters[(FloatName)name];
                    if (param.IsReadable)
                    {
                        double val = param.GetValue();
                        if (val is > 0.1 and < 10_000.0)
                        {
                            return val;
                        }
                    }
                }
            }
            catch
            {
                // Passer au candidat suivant.
            }
        }

        return fallback;
    }

    private static string ReadCameraInfoOrNode(Camera camera, string infoKey, string nodeName, string fallback)
    {
        try
        {
            if (camera.CameraInfo is ICameraInfo info && info.ContainsKey(infoKey))
            {
                string? val = info[infoKey];
                if (!string.IsNullOrWhiteSpace(val))
                {
                    return val.Trim();
                }
            }
        }
        catch
        {
            // Fallback sur le nœud GenICam.
        }

        try
        {
            if (camera.Parameters.Contains(nodeName))
            {
                IStringParameter param = camera.Parameters[(StringName)nodeName];
                if (param.IsReadable)
                {
                    string val = param.GetValue();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        return val.Trim();
                    }
                }
            }
        }
        catch
        {
            // Fallback final.
        }

        return fallback;
    }

    private static async Task<bool> WaitDelayOrCancelAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static string CompactMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "erreur E/S";
        }

        string singleLine = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 64 ? singleLine : $"{singleLine[..61]}...";
    }

    private void SignalSupervisor()
    {
        try
        {
            _wakeSignal.Release();
        }
        catch (ObjectDisposedException)
        {
            // Fermeture en cours.
        }
        catch (SemaphoreFullException)
        {
            // Déjà signalé.
        }
    }

    private void DrainExtraWakeSignals()
    {
        while (_wakeSignal.CurrentCount > 0)
        {
            if (!_wakeSignal.Wait(0))
            {
                break;
            }
        }
    }

    private void SetState(CameraConnectionState newState, string? detail)
    {
        int previousState = Interlocked.Exchange(ref _state, (int)newState);
        string? previousDetail = Interlocked.Exchange(ref _lastStateDetail, detail);

        if (previousState != (int)newState || !string.Equals(previousDetail, detail, StringComparison.Ordinal))
        {
            StateChanged?.Invoke(newState, detail);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private sealed record ProbedCameraSession(
        CameraCapabilities Capabilities,
        string? ExposureNodeName,
        string? ExposureAutoNodeName,
        double InitialExposureUs);
}
