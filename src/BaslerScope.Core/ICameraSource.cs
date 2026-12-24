namespace BaslerScope.Core;

public interface ICameraSource : IDisposable
{
    CameraConnectionState State { get; }
    CameraCapabilities? Capabilities { get; }

    event FrameReceivedHandler? FrameReceived;
    event Action<CameraConnectionState, string?>? StateChanged;

    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);

    double ExposureUs { get; set; }
    void TriggerAutoExposureOnce();
}
