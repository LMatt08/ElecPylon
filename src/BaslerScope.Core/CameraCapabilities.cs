namespace BaslerScope.Core;

public sealed record CameraCapabilities(
    string ModelName,
    string SerialNumber,
    int MaxWidth,
    int MaxHeight,
    double MinExposureUs,
    double MaxExposureUs,
    double NominalFps,
    bool SupportsAutoExposureOnce,
    bool SupportsGain);
