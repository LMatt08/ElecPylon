namespace BaslerScope.Core;

public interface ICameraSource : IDisposable
{
    CameraConnectionState State { get; }
    CameraCapabilities? Capabilities { get; }

    /// <summary>
    /// Nombre cumulé de trames incomplètes ou en erreur au niveau transport (ex. erreur GigE sur dongle USB-RJ45),
    /// distinct des écrasements UI dans <see cref="LatestFrameMailbox"/>.
    /// </summary>
    long TransportErrorCount { get; }

    event FrameReceivedHandler? FrameReceived;
    event Action<CameraConnectionState, string?>? StateChanged;
    event Action<double>? ExposureChanged;

    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);

    double ExposureUs { get; set; }
    void TriggerAutoExposureOnce();
}
