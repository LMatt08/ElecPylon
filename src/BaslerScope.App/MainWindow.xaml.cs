using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BaslerScope.Core;
using Microsoft.Win32;

namespace BaslerScope.App;

public partial class MainWindow : Window
{
    private const int FpsBufferCapacity = 256;
    private const double StandardDpi = 96.0;
    private const double MinZoom = 0.05;
    private const double MaxZoom = 32.0;
    private const double WheelZoomFactor = 1.15;

    private static readonly SolidColorBrush ButtonIdleBackground = CreateFrozenBrush(0x26, 0x26, 0x26);
    private static readonly SolidColorBrush ButtonIdleBorder = CreateFrozenBrush(0x3F, 0x3F, 0x46);
    private static readonly SolidColorBrush ButtonActiveBackground = CreateFrozenBrush(0x1D, 0x4E, 0xD8);
    private static readonly SolidColorBrush ButtonActiveBorder = CreateFrozenBrush(0x60, 0xA5, 0xFA);
    private static readonly SolidColorBrush ButtonWarningBackground = CreateFrozenBrush(0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush ButtonWarningBorder = CreateFrozenBrush(0xF5, 0x9E, 0x0B);
    private static readonly SolidColorBrush StatusNormalBrush = CreateFrozenBrush(0xE0, 0xE0, 0xE0);
    private static readonly SolidColorBrush StatusWarningBrush = CreateFrozenBrush(0xFC, 0xD3, 0x4D);
    private static readonly SolidColorBrush NotificationInfoBrush = CreateFrozenBrush(0x86, 0xEF, 0xAC);
    private static readonly SolidColorBrush NotificationErrorBrush = CreateFrozenBrush(0xFC, 0xA5, 0xA5);

    private readonly ICameraSource _camera;
    private readonly bool _isMockMode;
    private readonly string? _sdkFallbackErrorType;
    private readonly string? _startupNotice;
    private readonly string _settingsPath;
    private readonly FrameLutProcessor _lutProcessor;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _notificationTimer;
    private readonly Action<CameraConnectionState, string?> _stateChangedCallback;
    private readonly Action<double> _exposureChangedCallback;

    // Triple buffer SPSC lock-free (LatestImageOnly, zéro allocation en régime permanent).
    private readonly LatestFrameMailbox _mailbox = new();

    // Buffer circulaire de timestamps (thread UI uniquement) pour lisser le FPS sur ~1 s.
    private readonly long[] _frameTimestamps = new long[FpsBufferCapacity];
    private readonly long _fpsWindowTicks = Stopwatch.Frequency;
    private int _timestampHead;
    private int _timestampCount;

    // Transformations zoom/pan réutilisées sans allocation en cours de navigation.
    private readonly ScaleTransform _zoomScaleTransform = new(1.0, 1.0, 0.0, 0.0);
    private readonly TranslateTransform _panTranslateTransform = new(0.0, 0.0);

    // Annotations vectorielles en coordonnées capteur (socle Jalons 6 & 7 + réticule Jalon 5).
    private readonly List<VectorAnnotation> _userAnnotations = [];
    private IReadOnlyList<VectorAnnotation> _cachedReticleAnnotations = [];
    private List<VectorAnnotation> _combinedAnnotations = [];
    private int _reticleCachedWidth;
    private int _reticleCachedHeight;
    private bool _annotationsDirty = true;

    private int _isClosing;
    private bool _suppressUiCallbacks;
    private bool _suppressExposureSliderFeedback;
    private bool _isGammaThumbDragging;
    private bool _settingsDirty;

    // État image et outils d'établi.
    private WriteableBitmap? _bitmap;
    private Int32Rect _dirtyRect;
    private int _currentFrameWidth;
    private int _currentFrameHeight;
    private int _lastReportedWidth;
    private int _lastReportedHeight;
    private string? _lastReportedModel;
    private ImageOrientation _orientation;
    private string _captureDirectory;
    private bool _reticleEnabled;
    private bool _isFrozen;
    private bool _isFitMode = true;
    private double _zoom = 1.0;
    private double _panX;
    private double _panY;
    private bool _isPanning;
    private Point _panLastMouse;

    // Comptage UI skip hors mode Freeze uniquement.
    private long _liveUiSkipCount;
    private long _lastObservedMailboxOverwrites;

    private CameraConnectionState _latestState;
    private string? _latestStateDetail;

    public MainWindow(
        ICameraSource camera,
        bool isMockMode,
        string? sdkFallbackErrorType = null,
        string? startupNotice = null)
    {
        _camera = camera ?? throw new ArgumentNullException(nameof(camera));
        _isMockMode = isMockMode;
        _sdkFallbackErrorType = sdkFallbackErrorType;
        _startupNotice = startupNotice;
        _latestState = camera.State;

        _settingsPath = SettingsStore.GetDefaultSettingsPath();
        string legacySettingsPath = SettingsStore.GetLegacySettingsPath();
        AppSettings initialSettings = SettingsStore.LoadOrMigrate(_settingsPath, legacySettingsPath);

        _lutProcessor = new FrameLutProcessor(initialSettings.Gamma, initialSettings.ZebraEnabled);
        _reticleEnabled = initialSettings.ReticleEnabled;
        _orientation = initialSettings.ToOrientation();
        _captureDirectory = initialSettings.CaptureDirectory;

        InitializeComponent();

        var zoomGroup = new TransformGroup();
        zoomGroup.Children.Add(_zoomScaleTransform);
        zoomGroup.Children.Add(_panTranslateTransform);
        ImageZoomHost.RenderTransform = zoomGroup;

        // Sauvegarde Gamma uniquement à la fin d'ajustement du curseur (zéro écriture disque pendant le glissement).
        GammaSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(OnGammaSliderDragStarted));
        GammaSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnGammaSliderDragCompleted));
        GammaSlider.AddHandler(
            UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(OnGammaSliderPreviewMouseLeftButtonUp),
            handledEventsToo: true);

        _stateChangedCallback = OnCameraStateChanged;
        _exposureChangedCallback = OnCameraExposureChanged;

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _statusTimer.Tick += OnStatusTimerTick;

        _notificationTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3.5)
        };
        _notificationTimer.Tick += OnNotificationTimerTick;

        SyncUiFromState();
        RefreshCameraHeaderAndExposureControls();

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    /// <summary>
    /// Construit le groupe de transformation d'orientation partagé entre l'affichage (<c>LayoutTransform</c>)
    /// et l'export (<c>TransformedBitmap</c>) : <b>Rotation horaire d'abord, puis Flip H/V ensuite</b>.
    /// </summary>
    public static Transform BuildOrientationTransform(ImageOrientation orientation)
    {
        var group = new TransformGroup();
        group.Children.Add(new RotateTransform(orientation.RotationDegrees, 0.0, 0.0));
        group.Children.Add(new ScaleTransform(
            orientation.FlipHorizontal ? -1.0 : 1.0,
            orientation.FlipVertical ? -1.0 : 1.0,
            0.0,
            0.0));
        group.Freeze();
        return group;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _camera.FrameReceived += OnFrameReceived;
        _camera.StateChanged += _stateChangedCallback;
        _camera.ExposureChanged += _exposureChangedCallback;

        CompositionTarget.Rendering += OnCompositionTargetRendering;
        _statusTimer.Start();

        if (!string.IsNullOrWhiteSpace(_startupNotice))
        {
            ShowNotification(_startupNotice, isError: true);
        }

        try
        {
            await _camera.StartAsync();
        }
        catch (Exception ex)
        {
            _latestState = CameraConnectionState.Faulted;
            _latestStateDetail = ex.Message;
            RefreshCameraHeaderAndExposureControls();
            UpdateStatusBar();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (Interlocked.Exchange(ref _isClosing, 1) != 0)
        {
            return;
        }

        CompositionTarget.Rendering -= OnCompositionTargetRendering;
        _statusTimer.Stop();
        _statusTimer.Tick -= OnStatusTimerTick;
        _notificationTimer.Stop();
        _notificationTimer.Tick -= OnNotificationTimerTick;

        SaveSettingsIfDirty();

        _camera.FrameReceived -= OnFrameReceived;
        _camera.StateChanged -= _stateChangedCallback;
        _camera.ExposureChanged -= _exposureChangedCallback;

        _camera.Dispose();
    }

    private void OnCameraStateChanged(CameraConnectionState state, string? detail)
    {
        if (Volatile.Read(ref _isClosing) != 0)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            () =>
            {
                if (Volatile.Read(ref _isClosing) != 0)
                {
                    return;
                }

                _latestState = state;
                _latestStateDetail = detail;

                if (state != CameraConnectionState.Grabbing)
                {
                    _timestampCount = 0;
                    _timestampHead = 0;
                }

                RefreshCameraHeaderAndExposureControls();
                UpdateStatusBar();
            });
    }

    private void OnCameraExposureChanged(double actualExposureUs)
    {
        if (Volatile.Read(ref _isClosing) != 0)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            () =>
            {
                if (Volatile.Read(ref _isClosing) != 0)
                {
                    return;
                }

                ApplyCameraExposureToUi(actualExposureUs);
            });
    }

    private void OnFrameReceived(in FrameView frame)
    {
        if (Volatile.Read(ref _isClosing) != 0)
        {
            return;
        }

        _mailbox.Publish(in frame);
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _isClosing) != 0 || _isFrozen)
        {
            return;
        }

        AccumulateLiveUiSkips();

        if (!_mailbox.TryAcquireLatest(out LatestFrameView frame))
        {
            return;
        }

        if (PresentFrame(in frame))
        {
            RecordRenderedFrameTimestamp(Stopwatch.GetTimestamp());
        }
    }

    private bool PresentFrame(in LatestFrameView frame)
    {
        int width = frame.Width;
        int height = frame.Height;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        bool resolutionChanged = _bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height;

        // Branche froide : allocation unique du WriteableBitmap (96 DPI) tant que la résolution est stable.
        if (resolutionChanged)
        {
            _bitmap = new WriteableBitmap(width, height, StandardDpi, StandardDpi, PixelFormats.Bgra32, null);
            _dirtyRect = new Int32Rect(0, 0, width, height);
            _currentFrameWidth = width;
            _currentFrameHeight = height;
            _annotationsDirty = true;
            LiveImage.Source = _bitmap;
        }

        RenderMono8WithLut(frame.Pixels, width, height, _bitmap!, _dirtyRect, includeZebra: true);

        if (resolutionChanged)
        {
            if (_isFitMode)
            {
                ApplyFitView();
            }
            else
            {
                RefreshAnnotationOverlay();
            }
        }

        return true;
    }

    private void RefreshDisplayedFrameFromHeldSlot()
    {
        if (!_mailbox.TryGetCurrent(out LatestFrameView frame))
        {
            return;
        }

        PresentFrame(in frame);
    }

    private void RenderMono8WithLut(
        ReadOnlySpan<byte> sourceMono8,
        int width,
        int height,
        WriteableBitmap target,
        Int32Rect dirtyRect,
        bool includeZebra)
    {
        target.Lock();
        try
        {
            _lutProcessor.Apply(
                sourceMono8,
                width,
                height,
                sourceStride: width,
                destinationBackBuffer: target.BackBuffer,
                destinationStrideBytes: target.BackBufferStride,
                includeZebra: includeZebra);

            target.AddDirtyRect(dirtyRect);
        }
        finally
        {
            target.Unlock();
        }
    }

    private IReadOnlyList<VectorAnnotation> GetActiveAnnotations(int sensorWidth, int sensorHeight)
    {
        if (sensorWidth <= 0 || sensorHeight <= 0)
        {
            return [];
        }

        if (_reticleEnabled && (_reticleCachedWidth != sensorWidth || _reticleCachedHeight != sensorHeight || _cachedReticleAnnotations.Count == 0))
        {
            _cachedReticleAnnotations = ReticleAnnotationBuilder.BuildCenterReticle(sensorWidth, sensorHeight);
            _reticleCachedWidth = sensorWidth;
            _reticleCachedHeight = sensorHeight;
            _annotationsDirty = true;
        }
        else if (!_reticleEnabled && _cachedReticleAnnotations.Count > 0)
        {
            _cachedReticleAnnotations = [];
            _annotationsDirty = true;
        }

        if (_annotationsDirty)
        {
            _combinedAnnotations = new List<VectorAnnotation>(_cachedReticleAnnotations.Count + _userAnnotations.Count);
            _combinedAnnotations.AddRange(_cachedReticleAnnotations);
            _combinedAnnotations.AddRange(_userAnnotations);
            _annotationsDirty = false;
        }

        return _combinedAnnotations;
    }

    private void RefreshAnnotationOverlay()
    {
        IReadOnlyList<VectorAnnotation> active = GetActiveAnnotations(_currentFrameWidth, _currentFrameHeight);
        AnnotationOverlay.UpdateView(
            active,
            _orientation,
            _currentFrameWidth,
            _currentFrameHeight,
            _zoom,
            _panX,
            _panY);
    }

    private void AccumulateLiveUiSkips()
    {
        long currentOverwrites = _mailbox.OverwrittenFrames;
        if (!_isFrozen)
        {
            long delta = currentOverwrites - _lastObservedMailboxOverwrites;
            if (delta > 0)
            {
                _liveUiSkipCount += delta;
            }
        }

        _lastObservedMailboxOverwrites = currentOverwrites;
    }

    private void ApplyCameraExposureToUi(double actualExposureUs)
    {
        if (actualExposureUs <= 0.0 || double.IsNaN(actualExposureUs) || double.IsInfinity(actualExposureUs))
        {
            return;
        }

        CameraCapabilities? caps = _camera.Capabilities;
        double minUs = caps is not null ? Math.Max(1.0, caps.MinExposureUs) : 50.0;
        double sliderMaxUs = caps is not null
            ? ExposureScale.GetEffectiveSliderMaxUs(minUs, Math.Max(minUs, caps.MaxExposureUs))
            : ExposureScale.ErgonomicMaxExposureUs;

        _suppressExposureSliderFeedback = true;
        try
        {
            double normalized = actualExposureUs >= sliderMaxUs
                ? 1.0
                : ExposureScale.ExposureToNormalized(actualExposureUs, minUs, sliderMaxUs);

            ExposureSlider.Value = normalized;
            ExposureValueText.Text = ExposureScale.FormatExposure(actualExposureUs);
            ExposureValueText.ToolTip = string.Create(CultureInfo.InvariantCulture, $"{actualExposureUs:0.#} µs");
        }
        finally
        {
            _suppressExposureSliderFeedback = false;
        }
    }

    private void TriggerAutoExposure()
    {
        CameraCapabilities? caps = _camera.Capabilities;
        if (!IsCameraInteractiveState(_latestState) || caps is null)
        {
            ShowNotification("Caméra non connectée.", isError: false);
            return;
        }

        if (!caps.SupportsAutoExposureOnce)
        {
            ShowNotification("Auto-exposition (Once) non supportée par cette caméra.", isError: true);
            return;
        }

        _camera.TriggerAutoExposureOnce();
        ShowNotification("Auto-exposition (Once) lancée...", isError: false);
    }

    private static bool IsCameraInteractiveState(CameraConnectionState state) =>
        state is CameraConnectionState.Connected or CameraConnectionState.Grabbing;

    private void ToggleFreeze()
    {
        SetFrozen(!_isFrozen);
    }

    private void SetFrozen(bool freeze)
    {
        if (_isFrozen == freeze)
        {
            return;
        }

        if (freeze)
        {
            AccumulateLiveUiSkips();
            _isFrozen = true;
            _timestampCount = 0;
            _timestampHead = 0;
        }
        else
        {
            if (_mailbox.TryAcquireLatest(out LatestFrameView freshFrame))
            {
                PresentFrame(in freshFrame);
            }

            _lastObservedMailboxOverwrites = _mailbox.OverwrittenFrames;
            _timestampCount = 0;
            _timestampHead = 0;
            _isFrozen = false;
        }

        UpdateFreezeVisuals();
        UpdateStatusBar();
    }

    private void ApplyOrientationChange(
        ImageOrientation newOrientation,
        Func<double, double, double, double, (double U, double V)>? mapCenterPoint = null)
    {
        (int oldIw, int oldIh) = _orientation.GetOrientedSize(_currentFrameWidth, _currentFrameHeight);
        _orientation = newOrientation;
        LiveImage.LayoutTransform = BuildOrientationTransform(_orientation);

        if (_isFitMode)
        {
            ApplyFitView();
        }
        else if (mapCenterPoint is not null && oldIw > 0 && oldIh > 0 && _zoom > 0)
        {
            double vw = ViewportCanvas.ActualWidth;
            double vh = ViewportCanvas.ActualHeight;
            if (vw > 0 && vh > 0)
            {
                double cx = vw * 0.5;
                double cy = vh * 0.5;
                double u = (cx - _panX) / _zoom;
                double v = (cy - _panY) / _zoom;
                (double newU, double newV) = mapCenterPoint(u, v, oldIw, oldIh);
                _panX = cx - (newU * _zoom);
                _panY = cy - (newV * _zoom);
                ApplyZoomPanTransform();
            }
            else
            {
                RefreshAnnotationOverlay();
            }
        }
        else
        {
            RefreshAnnotationOverlay();
        }

        UpdateOrientationButtonsVisuals();
        SaveSettingsNow();
    }

    private void ToggleFlipHorizontal()
    {
        ApplyOrientationChange(
            _orientation.ToggleFlipHorizontal(),
            static (u, v, oldW, _) => (oldW - u, v));
    }

    private void ToggleFlipVertical()
    {
        ApplyOrientationChange(
            _orientation.ToggleFlipVertical(),
            static (u, v, _, oldH) => (u, oldH - v));
    }

    private void Rotate90Clockwise()
    {
        ApplyOrientationChange(
            _orientation.Rotate90Clockwise(),
            static (u, v, _, oldH) => (oldH - v, u));
    }

    private void ToggleZebra()
    {
        _lutProcessor.ZebraEnabled = !_lutProcessor.ZebraEnabled;
        UpdateZebraButtonVisuals();
        RefreshDisplayedFrameFromHeldSlot();
        SaveSettingsNow();
    }

    private void ToggleReticle()
    {
        _reticleEnabled = !_reticleEnabled;
        _annotationsDirty = true;
        UpdateReticleButtonVisuals();
        RefreshAnnotationOverlay();
        SaveSettingsNow();
    }

    private void SetGamma(double gamma, bool persistImmediately)
    {
        double clamped = Math.Clamp(gamma, FrameLutProcessor.MinGamma, FrameLutProcessor.MaxGamma);
        bool changed = Math.Abs(_lutProcessor.Gamma - clamped) > 1e-6;
        _lutProcessor.Gamma = clamped;

        _suppressUiCallbacks = true;
        try
        {
            if (Math.Abs(GammaSlider.Value - clamped) > 1e-6)
            {
                GammaSlider.Value = clamped;
            }

            GammaValueText.Text = $"{clamped:0.00}";
        }
        finally
        {
            _suppressUiCallbacks = false;
        }

        if (changed)
        {
            _settingsDirty = true;
            RefreshDisplayedFrameFromHeldSlot();
        }

        if (persistImmediately)
        {
            SaveSettingsIfDirty();
        }
    }

    private void ApplyFitView()
    {
        _isFitMode = true;
        UpdateFitButtonVisuals();

        double vw = ViewportCanvas.ActualWidth;
        double vh = ViewportCanvas.ActualHeight;
        (int iw, int ih) = _orientation.GetOrientedSize(_currentFrameWidth, _currentFrameHeight);

        if (vw <= 0 || vh <= 0 || iw <= 0 || ih <= 0)
        {
            ZoomValueText.Text = "Fit";
            RefreshAnnotationOverlay();
            return;
        }

        _zoom = Math.Clamp(Math.Min(vw / iw, vh / ih), MinZoom, MaxZoom);
        _panX = (vw - (iw * _zoom)) * 0.5;
        _panY = (vh - (ih * _zoom)) * 0.5;
        ApplyZoomPanTransform();
    }

    private void SetZoom100()
    {
        double vw = ViewportCanvas.ActualWidth;
        double vh = ViewportCanvas.ActualHeight;
        (int iw, int ih) = _orientation.GetOrientedSize(_currentFrameWidth, _currentFrameHeight);

        _isFitMode = false;
        UpdateFitButtonVisuals();

        if (vw <= 0 || vh <= 0 || iw <= 0 || ih <= 0)
        {
            _zoom = 1.0;
            _panX = 0.0;
            _panY = 0.0;
            ApplyZoomPanTransform();
            return;
        }

        Point anchor = new(vw * 0.5, vh * 0.5);
        ZoomAroundViewportPoint(1.0, anchor);
    }

    private void ZoomAroundViewportPoint(double targetZoom, Point viewportAnchor)
    {
        double clampedZoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
        double oldZoom = _zoom > 0 ? _zoom : 1.0;

        _panX = viewportAnchor.X - ((viewportAnchor.X - _panX) * (clampedZoom / oldZoom));
        _panY = viewportAnchor.Y - ((viewportAnchor.Y - _panY) * (clampedZoom / oldZoom));
        _zoom = clampedZoom;

        ApplyZoomPanTransform();
    }

    private void ApplyZoomPanTransform()
    {
        _zoomScaleTransform.ScaleX = _zoom;
        _zoomScaleTransform.ScaleY = _zoom;
        _panTranslateTransform.X = _panX;
        _panTranslateTransform.Y = _panY;

        RenderOptions.SetBitmapScalingMode(
            LiveImage,
            _zoom >= 1.5 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);

        ZoomValueText.Text = _isFitMode
            ? $"Fit {_zoom * 100.0:0}%"
            : $"{_zoom * 100.0:0}%";

        RefreshAnnotationOverlay();
    }

    /// <summary>
    /// Construit l'image d'export avec Gamma + Orientation appliqués, toujours sans Zebra,
    /// en mode Brut (<paramref name="includeAnnotations"/> = <c>false</c>) ou Annoté (<c>true</c>) à 96.0 DPI exacts.
    /// </summary>
    private BitmapSource? CreateExportBitmap(bool includeAnnotations, out int exportedAnnotationCount)
    {
        exportedAnnotationCount = 0;

        if (!_mailbox.TryGetCurrent(out LatestFrameView frame) || frame.Width <= 0 || frame.Height <= 0)
        {
            return null;
        }

        var cleanBitmap = new WriteableBitmap(frame.Width, frame.Height, StandardDpi, StandardDpi, PixelFormats.Bgra32, null);
        RenderMono8WithLut(
            frame.Pixels,
            frame.Width,
            frame.Height,
            cleanBitmap,
            new Int32Rect(0, 0, frame.Width, frame.Height),
            includeZebra: false);
        cleanBitmap.Freeze();

        BitmapSource orientedBitmap;
        if (_orientation.IsIdentity)
        {
            orientedBitmap = cleanBitmap;
        }
        else
        {
            var transformed = new TransformedBitmap(cleanBitmap, BuildOrientationTransform(_orientation));
            transformed.Freeze();
            orientedBitmap = transformed;
        }

        if (!includeAnnotations)
        {
            return orientedBitmap;
        }

        (int orientedW, int orientedH) = _orientation.GetOrientedSize(frame.Width, frame.Height);
        IReadOnlyList<VectorAnnotation> activeAnnotations = GetActiveAnnotations(frame.Width, frame.Height);
        exportedAnnotationCount = activeAnnotations.Count;

        double visualScale = Math.Max(1.0, Math.Max(orientedW, orientedH) / 1200.0);

        var drawingVisual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(drawingVisual, BitmapScalingMode.NearestNeighbor);

        using (DrawingContext dc = drawingVisual.RenderOpen())
        {
            dc.DrawImage(orientedBitmap, new Rect(0.0, 0.0, orientedW, orientedH));

            if (activeAnnotations.Count > 0)
            {
                AnnotationOverlayLayer.DrawAnnotations(
                    dc,
                    activeAnnotations,
                    _orientation,
                    frame.Width,
                    frame.Height,
                    scale: 1.0,
                    offsetX: 0.0,
                    offsetY: 0.0,
                    visualScale: visualScale,
                    pixelsPerDip: 1.0);
            }
        }

        var renderTarget = new RenderTargetBitmap(
            orientedW,
            orientedH,
            StandardDpi,
            StandardDpi,
            PixelFormats.Pbgra32);
        renderTarget.Render(drawingVisual);
        renderTarget.Freeze();
        return renderTarget;
    }

    private void CopyFrameToClipboard(bool includeAnnotations)
    {
        BitmapSource? exportBitmap = CreateExportBitmap(includeAnnotations, out int annotationCount);
        if (exportBitmap is null)
        {
            ShowNotification("Aucune image disponible à copier.", isError: false);
            return;
        }

        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                Clipboard.SetImage(exportBitmap);
                string modeLabel = includeAnnotations
                    ? (annotationCount > 0 ? $"annotée ({annotationCount} élém.)" : "annotée (0 annotation active)")
                    : "brute";
                ShowNotification($"Image {modeLabel} copiée dans le presse-papiers.", isError: false);
                return;
            }
            catch (ExternalException)
            {
                if (attempt < maxAttempts)
                {
                    Thread.Sleep(15);
                }
            }
        }

        ShowNotification("Presse-papiers verrouillé par une autre application.", isError: true);
    }

    private void SaveFrameToPng(bool includeAnnotations)
    {
        BitmapSource? exportBitmap = CreateExportBitmap(includeAnnotations, out int annotationCount);
        if (exportBitmap is null)
        {
            ShowNotification("Aucune image disponible à enregistrer.", isError: false);
            return;
        }

        string candidateDir = string.IsNullOrWhiteSpace(_captureDirectory)
            ? AppSettings.GetDefaultCaptureDirectory()
            : _captureDirectory;

        if (!CaptureDirectoryValidator.TryEnsureWritable(candidateDir, out string targetDir, out string? writeError))
        {
            ShowNotification($"Dossier de capture inaccessible : {writeError}", isError: true, toolTip: candidateDir);
            return;
        }

        try
        {
            DateTime now = DateTime.Now;
            string? suffix = includeAnnotations ? "annot" : null;
            string filePath = CaptureFileNamer.ResolveUniquePngPath(targetDir, now, suffix);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(exportBitmap));

            using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            encoder.Save(stream);

            string tag = includeAnnotations
                ? (annotationCount > 0 ? "PNG annoté" : "PNG annoté (0 annotation)")
                : "PNG brut";
            ShowNotification($"{tag} enregistré : {Path.GetFileName(filePath)}", isError: false, toolTip: filePath);
        }
        catch (Exception ex)
        {
            ShowNotification($"Échec export PNG : {ex.Message}", isError: true);
        }
    }

    private void SelectCaptureFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choisir le dossier de capture PNG"
        };

        if (!string.IsNullOrWhiteSpace(_captureDirectory) && Directory.Exists(_captureDirectory))
        {
            dialog.InitialDirectory = _captureDirectory;
        }

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        if (!CaptureDirectoryValidator.TryEnsureWritable(dialog.FolderName, out string validatedPath, out string? errorMessage))
        {
            ShowNotification(
                $"Dossier refusé (écriture impossible) : {errorMessage}",
                isError: true,
                toolTip: dialog.FolderName);
            return;
        }

        _captureDirectory = validatedPath;
        UpdateCaptureDirectoryVisuals();
        SaveSettingsNow();
        ShowNotification($"Dossier de capture actif : {_captureDirectory}", isError: false, toolTip: _captureDirectory);
    }

    private void OpenCaptureFolderInExplorer()
    {
        string candidateDir = string.IsNullOrWhiteSpace(_captureDirectory)
            ? AppSettings.GetDefaultCaptureDirectory()
            : _captureDirectory;

        if (!CaptureDirectoryValidator.TryEnsureWritable(candidateDir, out string validatedPath, out string? errorMessage))
        {
            ShowNotification(
                $"Impossible d'ouvrir le dossier de capture : {errorMessage}",
                isError: true,
                toolTip: candidateDir);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = validatedPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowNotification($"Échec ouverture Explorateur : {ex.Message}", isError: true, toolTip: validatedPath);
        }
    }

    private void ShowNotification(string message, bool isError, string? toolTip = null)
    {
        NotificationText.Foreground = isError ? NotificationErrorBrush : NotificationInfoBrush;
        NotificationText.Text = message;
        NotificationText.ToolTip = toolTip ?? message;

        _notificationTimer.Stop();
        _notificationTimer.Start();
    }

    private void OnNotificationTimerTick(object? sender, EventArgs e)
    {
        _notificationTimer.Stop();
        NotificationText.Text = string.Empty;
        NotificationText.ToolTip = null;
    }

    private void SaveSettingsIfDirty()
    {
        if (_settingsDirty)
        {
            SaveSettingsNow();
        }
    }

    private void SaveSettingsNow()
    {
        var snapshot = new AppSettings
        {
            Gamma = _lutProcessor.Gamma,
            ZebraEnabled = _lutProcessor.ZebraEnabled,
            ReticleEnabled = _reticleEnabled,
            FlipHorizontal = _orientation.FlipHorizontal,
            FlipVertical = _orientation.FlipVertical,
            RotationDegrees = _orientation.RotationDegrees,
            CaptureDirectory = _captureDirectory
        };

        if (SettingsStore.TrySave(_settingsPath, snapshot))
        {
            _settingsDirty = false;
        }
    }

    private void SyncUiFromState()
    {
        _suppressUiCallbacks = true;
        try
        {
            GammaSlider.Value = _lutProcessor.Gamma;
            GammaValueText.Text = $"{_lutProcessor.Gamma:0.00}";
        }
        finally
        {
            _suppressUiCallbacks = false;
        }

        LiveImage.LayoutTransform = BuildOrientationTransform(_orientation);
        UpdateZebraButtonVisuals();
        UpdateReticleButtonVisuals();
        UpdateOrientationButtonsVisuals();
        UpdateFreezeVisuals();
        UpdateFitButtonVisuals();
        UpdateCaptureDirectoryVisuals();
        RefreshAnnotationOverlay();
    }

    private void RefreshCameraHeaderAndExposureControls()
    {
        CameraCapabilities? caps = _camera.Capabilities;
        string model = caps?.ModelName ?? (_isMockMode ? "MockCam-Mono8" : "Basler GigE (attente)");

        if (!string.Equals(model, _lastReportedModel, StringComparison.Ordinal))
        {
            _lastReportedModel = model;

            if (!string.IsNullOrWhiteSpace(_sdkFallbackErrorType))
            {
                Title = $"BaslerScopeViewer — {model} [FALLBACK SDK: {_sdkFallbackErrorType}]";
                ModelText.Text = $"Caméra: {model} [FALLBACK SDK: {_sdkFallbackErrorType}]";
                ModelText.Foreground = StatusWarningBrush;
                ModelText.ToolTip = _startupNotice;
            }
            else if (_isMockMode)
            {
                Title = $"BaslerScopeViewer — {model} [--mock]";
                ModelText.Text = $"Caméra: {model} (--mock)";
                ModelText.Foreground = StatusNormalBrush;
                ModelText.ToolTip = "Mode simulation demandé via --mock";
            }
            else
            {
                Title = $"BaslerScopeViewer — {model}";
                ModelText.Text = $"Caméra: {model}";
                ModelText.Foreground = StatusNormalBrush;
                ModelText.ToolTip = null;
            }
        }

        bool interactive = IsCameraInteractiveState(_latestState) && caps is not null;
        ExposureSlider.IsEnabled = interactive;
        AutoExposureButton.IsEnabled = interactive && caps!.SupportsAutoExposureOnce;

        if (caps is not null)
        {
            double minUs = Math.Max(1.0, caps.MinExposureUs);
            double sliderMaxUs = ExposureScale.GetEffectiveSliderMaxUs(minUs, Math.Max(minUs, caps.MaxExposureUs));
            ExposureSlider.ToolTip = $"Exposition log : {ExposureScale.FormatExposure(minUs)} .. {ExposureScale.FormatExposure(sliderMaxUs)}";

            if (interactive)
            {
                ApplyCameraExposureToUi(_camera.ExposureUs);
            }
        }
    }

    private void UpdateCaptureDirectoryVisuals()
    {
        CaptureDirText.Text = CaptureDirectoryValidator.FormatShortDisplay(_captureDirectory);
        string tip = $"Dossier de capture actif : {_captureDirectory}";
        CaptureDirText.ToolTip = tip;
        FolderButton.ToolTip = $"{tip} (cliquer pour modifier)";
        OpenFolderButton.ToolTip = $"Ouvrir dans l'Explorateur : {_captureDirectory}";
    }

    private void UpdateZebraButtonVisuals()
    {
        SetButtonHighlight(ZebraButton, _lutProcessor.ZebraEnabled);
    }

    private void UpdateReticleButtonVisuals()
    {
        SetButtonHighlight(ReticleButton, _reticleEnabled);
    }

    private void UpdateOrientationButtonsVisuals()
    {
        SetButtonHighlight(FlipHButton, _orientation.FlipHorizontal);
        SetButtonHighlight(FlipVButton, _orientation.FlipVertical);
        RotateButton.Content = $"{_orientation.RotationDegrees}° (R)";
        SetButtonHighlight(RotateButton, _orientation.RotationDegrees != 0);
    }

    private void UpdateFreezeVisuals()
    {
        FreezeBadge.Visibility = _isFrozen ? Visibility.Visible : Visibility.Collapsed;
        FreezeButton.Content = _isFrozen ? "Live" : "Freeze";

        if (_isFrozen)
        {
            FreezeButton.Background = ButtonWarningBackground;
            FreezeButton.BorderBrush = ButtonWarningBorder;
        }
        else
        {
            FreezeButton.Background = ButtonIdleBackground;
            FreezeButton.BorderBrush = ButtonIdleBorder;
        }
    }

    private void UpdateFitButtonVisuals()
    {
        SetButtonHighlight(FitButton, _isFitMode);
    }

    private static void SetButtonHighlight(Button button, bool isActive)
    {
        button.Background = isActive ? ButtonActiveBackground : ButtonIdleBackground;
        button.BorderBrush = isActive ? ButtonActiveBorder : ButtonIdleBorder;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    // --- Événements clavier / souris / barre d'outils ---

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox)
        {
            return;
        }

        ModifierKeys modifiers = Keyboard.Modifiers;

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (e.Key == Key.C)
            {
                CopyFrameToClipboard(includeAnnotations: true);
                e.Handled = true;
            }

            return;
        }

        if (modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.C:
                    CopyFrameToClipboard(includeAnnotations: false);
                    e.Handled = true;
                    break;

                case Key.S:
                    SaveFrameToPng(includeAnnotations: true);
                    e.Handled = true;
                    break;
            }

            return;
        }

        if (modifiers != ModifierKeys.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                ToggleFreeze();
                e.Handled = true;
                break;

            case Key.A:
                TriggerAutoExposure();
                e.Handled = true;
                break;

            case Key.G:
                ToggleReticle();
                e.Handled = true;
                break;

            case Key.H:
                ToggleFlipHorizontal();
                e.Handled = true;
                break;

            case Key.V:
                ToggleFlipVertical();
                e.Handled = true;
                break;

            case Key.R:
                Rotate90Clockwise();
                e.Handled = true;
                break;

            case Key.Z:
                ToggleZebra();
                e.Handled = true;
                break;

            case Key.F:
            case Key.D0:
            case Key.NumPad0:
                ApplyFitView();
                e.Handled = true;
                break;

            case Key.D1:
            case Key.NumPad1:
                SetZoom100();
                e.Handled = true;
                break;

            case Key.S:
                SaveFrameToPng(includeAnnotations: false);
                e.Handled = true;
                break;
        }
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isFitMode)
        {
            ApplyFitView();
        }
    }

    private void OnViewportMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_currentFrameWidth <= 0 || _currentFrameHeight <= 0 || e.Delta == 0)
        {
            return;
        }

        Point cursor = e.GetPosition(ViewportCanvas);
        double factor = e.Delta > 0 ? WheelZoomFactor : (1.0 / WheelZoomFactor);

        _isFitMode = false;
        UpdateFitButtonVisuals();
        ZoomAroundViewportPoint(_zoom * factor, cursor);
        e.Handled = true;
    }

    private void OnViewportMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_currentFrameWidth <= 0 || _currentFrameHeight <= 0)
        {
            return;
        }

        _isPanning = true;
        _panLastMouse = e.GetPosition(ViewportCanvas);
        ViewportCanvas.Cursor = Cursors.SizeAll;
        ViewportCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void OnViewportMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndPanning();
            return;
        }

        Point current = e.GetPosition(ViewportCanvas);
        Vector delta = current - _panLastMouse;
        if (Math.Abs(delta.X) < 0.01 && Math.Abs(delta.Y) < 0.01)
        {
            return;
        }

        _isFitMode = false;
        UpdateFitButtonVisuals();

        _panX += delta.X;
        _panY += delta.Y;
        _panLastMouse = current;
        ApplyZoomPanTransform();
    }

    private void OnViewportMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isPanning)
        {
            EndPanning();
            e.Handled = true;
        }
    }

    private void OnViewportLostMouseCapture(object sender, MouseEventArgs e)
    {
        _isPanning = false;
        ViewportCanvas.Cursor = Cursors.Arrow;
    }

    private void EndPanning()
    {
        _isPanning = false;
        ViewportCanvas.Cursor = Cursors.Arrow;
        if (ViewportCanvas.IsMouseCaptured)
        {
            ViewportCanvas.ReleaseMouseCapture();
        }
    }

    private void OnHideToolbarClick(object sender, RoutedEventArgs e)
    {
        ToolbarBar.Visibility = Visibility.Collapsed;
        ShowToolbarButton.Visibility = Visibility.Visible;
    }

    private void OnShowToolbarClick(object sender, RoutedEventArgs e)
    {
        ToolbarBar.Visibility = Visibility.Visible;
        ShowToolbarButton.Visibility = Visibility.Collapsed;
    }

    private void OnFreezeClick(object sender, RoutedEventArgs e) => ToggleFreeze();

    private void OnExposureSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressExposureSliderFeedback || _suppressUiCallbacks || !IsInitialized)
        {
            return;
        }

        CameraCapabilities? caps = _camera.Capabilities;
        if (caps is null || !IsCameraInteractiveState(_latestState))
        {
            return;
        }

        double minUs = Math.Max(1.0, caps.MinExposureUs);
        double sliderMaxUs = ExposureScale.GetEffectiveSliderMaxUs(minUs, Math.Max(minUs, caps.MaxExposureUs));
        double targetUs = ExposureScale.NormalizedToExposure(e.NewValue, minUs, sliderMaxUs);

        ExposureValueText.Text = ExposureScale.FormatExposure(targetUs);
        ExposureValueText.ToolTip = string.Create(CultureInfo.InvariantCulture, $"{targetUs:0.#} µs");
        _camera.ExposureUs = targetUs;
    }

    private void OnAutoExposureClick(object sender, RoutedEventArgs e) => TriggerAutoExposure();

    private void OnGammaSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiCallbacks || !IsInitialized)
        {
            return;
        }

        SetGamma(e.NewValue, persistImmediately: false);
    }

    private void OnGammaSliderDragStarted(object sender, DragStartedEventArgs e)
    {
        _isGammaThumbDragging = true;
    }

    private void OnGammaSliderDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isGammaThumbDragging = false;
        SaveSettingsIfDirty();
    }

    private void OnGammaSliderPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isGammaThumbDragging)
        {
            SaveSettingsIfDirty();
        }
    }

    private void OnGammaResetClick(object sender, RoutedEventArgs e) =>
        SetGamma(FrameLutProcessor.DefaultGamma, persistImmediately: true);

    private void OnZebraClick(object sender, RoutedEventArgs e) => ToggleZebra();

    private void OnReticleClick(object sender, RoutedEventArgs e) => ToggleReticle();

    private void OnFlipHClick(object sender, RoutedEventArgs e) => ToggleFlipHorizontal();

    private void OnFlipVClick(object sender, RoutedEventArgs e) => ToggleFlipVertical();

    private void OnRotateClick(object sender, RoutedEventArgs e) => Rotate90Clockwise();

    private void OnFitClick(object sender, RoutedEventArgs e) => ApplyFitView();

    private void OnZoom100Click(object sender, RoutedEventArgs e) => SetZoom100();

    private void OnCopyRawClick(object sender, RoutedEventArgs e) => CopyFrameToClipboard(includeAnnotations: false);

    private void OnCopyAnnotatedClick(object sender, RoutedEventArgs e) => CopyFrameToClipboard(includeAnnotations: true);

    private void OnSaveRawPngClick(object sender, RoutedEventArgs e) => SaveFrameToPng(includeAnnotations: false);

    private void OnSaveAnnotatedPngClick(object sender, RoutedEventArgs e) => SaveFrameToPng(includeAnnotations: true);

    private void OnSelectFolderClick(object sender, RoutedEventArgs e) => SelectCaptureFolder();

    private void OnOpenFolderClick(object sender, RoutedEventArgs e) => OpenCaptureFolderInExplorer();

    // --- Télémétrie et barre d'état ---

    private void RecordRenderedFrameTimestamp(long timestampTicks)
    {
        _frameTimestamps[_timestampHead] = timestampTicks;
        _timestampHead = (_timestampHead + 1) % FpsBufferCapacity;
        if (_timestampCount < FpsBufferCapacity)
        {
            _timestampCount++;
        }
    }

    private double ComputeRollingFps(long nowTicks)
    {
        if (_isFrozen || _latestState != CameraConnectionState.Grabbing)
        {
            return 0.0;
        }

        long cutoffTicks = nowTicks - _fpsWindowTicks;
        int count = 0;
        long oldest = long.MaxValue;
        long newest = long.MinValue;

        for (int i = 0; i < _timestampCount; i++)
        {
            int index = (_timestampHead - 1 - i + FpsBufferCapacity) % FpsBufferCapacity;
            long ts = _frameTimestamps[index];
            if (ts < cutoffTicks)
            {
                break;
            }

            if (ts < oldest)
            {
                oldest = ts;
            }

            if (ts > newest)
            {
                newest = ts;
            }

            count++;
        }

        if (count < 2 || newest <= oldest)
        {
            return 0.0;
        }

        return (count - 1) * (double)Stopwatch.Frequency / (newest - oldest);
    }

    private void OnStatusTimerTick(object? sender, EventArgs e)
    {
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        AccumulateLiveUiSkips();

        double fps = ComputeRollingFps(Stopwatch.GetTimestamp());
        FpsText.Text = $"FPS: {fps:0.0}";

        int width = _currentFrameWidth;
        int height = _currentFrameHeight;
        if (width != _lastReportedWidth || height != _lastReportedHeight)
        {
            _lastReportedWidth = width;
            _lastReportedHeight = height;
            ResolutionText.Text = width > 0 && height > 0
                ? $"Résolution: {width} × {height}"
                : "Résolution: --";
        }

        string? detail = _latestStateDetail;
        StateText.Text = string.IsNullOrWhiteSpace(detail)
            ? $"État: {_latestState}"
            : $"État: {_latestState} ({detail})";

        UiSkipText.Text = $"UI skip: {_liveUiSkipCount}";

        long transportErrors = _camera.TransportErrorCount;
        TransportErrorText.Text = $"Err. réseau: {transportErrors}";
        TransportErrorText.Foreground = transportErrors > 0 ? StatusWarningBrush : StatusNormalBrush;
    }
}
