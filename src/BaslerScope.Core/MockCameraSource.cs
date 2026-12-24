using System.Diagnostics;

namespace BaslerScope.Core;

public sealed class MockCameraSource : ICameraSource
{
    private const double DefaultMinExposureUs = 50.0;
    private const double DefaultMaxExposureUs = 500_000.0;
    private const double DefaultExposureUs = 10_000.0;

    private readonly int _width;
    private readonly int _height;
    private readonly double _targetFps;
    private readonly byte[] _frameBuffer;
    private readonly byte[] _gradientRow;
    private readonly byte[] _darkRow;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private CancellationTokenSource? _grabCts;
    private Task? _grabTask;
    private int _state = (int)CameraConnectionState.Disconnected;
    private int _disposed;
    private long _frameCounter;
    private double _exposureUs = DefaultExposureUs;

    public MockCameraSource(
        int width = 1626,
        int height = 1236,
        double targetFps = 20.0)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (targetFps <= 0 || double.IsNaN(targetFps) || double.IsInfinity(targetFps))
        {
            throw new ArgumentOutOfRangeException(nameof(targetFps));
        }

        _width = width;
        _height = height;
        _targetFps = targetFps;
        _frameBuffer = new byte[checked(width * height)];
        _gradientRow = new byte[width];
        _darkRow = new byte[width];

        Capabilities = new CameraCapabilities(
            ModelName: "MockCam-Mono8",
            SerialNumber: "MOCK-0001",
            MaxWidth: width,
            MaxHeight: height,
            MinExposureUs: DefaultMinExposureUs,
            MaxExposureUs: DefaultMaxExposureUs,
            NominalFps: targetFps,
            SupportsAutoExposureOnce: true,
            SupportsGain: false);

        InitializeBaseRows();
    }

    public CameraConnectionState State => (CameraConnectionState)Volatile.Read(ref _state);

    public CameraCapabilities? Capabilities { get; }

    public long TransportErrorCount => 0;

    public double ExposureUs
    {
        get => Volatile.Read(ref _exposureUs);
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            double clamped = Math.Clamp(value, DefaultMinExposureUs, DefaultMaxExposureUs);
            Volatile.Write(ref _exposureUs, clamped);
        }
    }

    public event FrameReceivedHandler? FrameReceived;
    public event Action<CameraConnectionState, string?>? StateChanged;
    public event Action<double>? ExposureChanged;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool started = false;
        try
        {
            ThrowIfDisposed();
            if (_grabTask is { IsCompleted: false })
            {
                return;
            }

            SetState(CameraConnectionState.Connecting, "Initialisation de la mire...");
            SetState(CameraConnectionState.Connected, "Mire prête");

            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _grabCts = cts;
            SetState(CameraConnectionState.Grabbing, "Flux simulé actif");
            _grabTask = Task.Run(() => RunAcquisitionLoopAsync(cts.Token), CancellationToken.None);
            started = true;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (started)
        {
            ExposureChanged?.Invoke(ExposureUs);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? taskToWait;
        CancellationTokenSource? ctsToDispose;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ctsToDispose = _grabCts;
            taskToWait = _grabTask;
            _grabCts = null;
            _grabTask = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (ctsToDispose is not null)
        {
            await ctsToDispose.CancelAsync().ConfigureAwait(false);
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

        ctsToDispose?.Dispose();

        if (Volatile.Read(ref _disposed) == 0 && State == CameraConnectionState.Grabbing)
        {
            SetState(CameraConnectionState.Connected, "Flux simulé arrêté");
        }
    }

    public void TriggerAutoExposureOnce()
    {
        ThrowIfDisposed();
        Volatile.Write(ref _exposureUs, DefaultExposureUs);
        ExposureChanged?.Invoke(DefaultExposureUs);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cts = Interlocked.Exchange(ref _grabCts, null);
        Task? task = Interlocked.Exchange(ref _grabTask, null);

        if (cts is not null)
        {
            cts.Cancel();
        }

        if (task is not null)
        {
            try
            {
                task.Wait(TimeSpan.FromMilliseconds(250));
            }
            catch (AggregateException)
            {
                // Ignorer l'annulation pendant la fermeture.
            }
        }

        cts?.Dispose();
        _lifecycleLock.Dispose();
        SetState(CameraConnectionState.Disconnected, "Source fermée");
    }

    private void InitializeBaseRows()
    {
        int maxX = Math.Max(1, _width - 1);
        for (int x = 0; x < _width; x++)
        {
            // Dégradé continu 0..254 : ne touche jamais 255 à l'expo nominale pour isoler la zone saturée (test Zebra/Gamma).
            _gradientRow[x] = (byte)((x * 254) / maxX);

            // Bande sombre 8..48 simulant les boîtiers noirs sur PCB (test Gamma).
            _darkRow[x] = (byte)(8 + ((x * 40) / maxX));
        }
    }

    private async Task RunAcquisitionLoopAsync(CancellationToken cancellationToken)
    {
        TimeSpan interval = TimeSpan.FromSeconds(1.0 / _targetFps);
        using var timer = new PeriodicTimer(interval);

        try
        {
            EmitNextFrame();

            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                EmitNextFrame();
            }
        }
        catch (OperationCanceledException)
        {
            // Sortie normale sur StopAsync/Dispose.
        }
        catch (Exception ex)
        {
            SetState(CameraConnectionState.Faulted, ex.Message);
        }
    }

    private void EmitNextFrame()
    {
        long frameNumber = Interlocked.Increment(ref _frameCounter);
        RenderPattern(frameNumber);

        FrameReceivedHandler? handler = FrameReceived;
        if (handler is null)
        {
            return;
        }

        var frame = new FrameView(
            _frameBuffer.AsSpan(),
            _width,
            _height,
            _width,
            frameNumber,
            Stopwatch.GetTimestamp());

        handler(in frame);
    }

    private void RenderPattern(long frameNumber)
    {
        int bandTop = _height / 4;
        int bandBottom = (_height * 3) / 4;

        // Zone saturée de référence à 255 (en haut à droite) pour valider le Zebra.
        int satStartX = Math.Min(_width - 1, (_width * 4) / 5);
        int satEndY = Math.Max(1, bandTop);

        // Barre mobile claire pour confirmer la fluidité du live.
        int barWidth = Math.Max(1, Math.Min(_width, Math.Max(4, _width / 64)));
        int barStartX = (int)((frameNumber * 6) % _width);
        int barEndX = Math.Min(_width, barStartX + barWidth);

        // Gain visuel simulé selon l'exposition (exactement 256 == x1.0 à l'expo nominale 10 000 µs).
        double exposureRatio = Volatile.Read(ref _exposureUs) / DefaultExposureUs;
        int gainQ8 = Math.Clamp((int)Math.Round(Math.Sqrt(exposureRatio) * 256.0), 16, 2048);
        byte barValue = (byte)Math.Clamp((220 * gainQ8) >> 8, 0, 254);

        Span<byte> buffer = _frameBuffer;
        ReadOnlySpan<byte> gradientRow = _gradientRow;
        ReadOnlySpan<byte> darkRow = _darkRow;

        for (int y = 0; y < _height; y++)
        {
            Span<byte> row = buffer.Slice(y * _width, _width);
            ReadOnlySpan<byte> srcRow = y >= bandBottom ? darkRow : gradientRow;

            if (gainQ8 == 256)
            {
                srcRow.CopyTo(row);
            }
            else
            {
                for (int x = 0; x < _width; x++)
                {
                    int scaled = (srcRow[x] * gainQ8) >> 8;
                    row[x] = (byte)(scaled > 255 ? 255 : scaled);
                }
            }

            if (y < satEndY)
            {
                row[satStartX..].Fill(255);
            }
            else if (y < bandBottom)
            {
                row[barStartX..barEndX].Fill(barValue);
            }
        }
    }

    private void SetState(CameraConnectionState newState, string? detail)
    {
        int previous = Interlocked.Exchange(ref _state, (int)newState);
        if (previous != (int)newState)
        {
            StateChanged?.Invoke(newState, detail);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
