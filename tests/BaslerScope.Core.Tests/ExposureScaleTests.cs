using BaslerScope.Core;
using Xunit;

namespace BaslerScope.Core.Tests;

public sealed class ExposureScaleTests
{
    [Fact]
    public void Endpoints_SnapExactlyToMinAndMax_AndMidpointIsGeometricMean()
    {
        const double minUs = 35.0;
        const double maxUs = 500_000.0;

        Assert.Equal(0.0, ExposureScale.ExposureToNormalized(minUs, minUs, maxUs));
        Assert.Equal(1.0, ExposureScale.ExposureToNormalized(maxUs, minUs, maxUs));

        Assert.Equal(minUs, ExposureScale.NormalizedToExposure(0.0, minUs, maxUs));
        Assert.Equal(maxUs, ExposureScale.NormalizedToExposure(1.0, minUs, maxUs));

        double midUs = ExposureScale.NormalizedToExposure(0.5, minUs, maxUs);
        double expectedGeometricMean = Math.Sqrt(minUs * maxUs);
        Assert.Equal(expectedGeometricMean, midUs, precision: 6);
    }

    [Theory]
    [InlineData(50.0)]
    [InlineData(250.0)]
    [InlineData(1_500.0)]
    [InlineData(10_000.0)]
    [InlineData(45_000.0)]
    [InlineData(500_000.0)]
    public void RoundTrip_ExposureToNormalizedAndBack_IsAccurate(double exposureUs)
    {
        const double minUs = 35.0;
        const double maxUs = 500_000.0;

        double t = ExposureScale.ExposureToNormalized(exposureUs, minUs, maxUs);
        double roundTripped = ExposureScale.NormalizedToExposure(t, minUs, maxUs);

        Assert.InRange(t, 0.0, 1.0);
        Assert.Equal(exposureUs, roundTripped, precision: 5);
    }

    [Fact]
    public void Clamping_AndDegenerateBounds_AreHandledSafely()
    {
        Assert.Equal(0.0, ExposureScale.ExposureToNormalized(5.0, 35.0, 500_000.0));
        Assert.Equal(1.0, ExposureScale.ExposureToNormalized(2_000_000.0, 35.0, 500_000.0));

        Assert.Equal(35.0, ExposureScale.NormalizedToExposure(-0.5, 35.0, 500_000.0));
        Assert.Equal(500_000.0, ExposureScale.NormalizedToExposure(1.5, 35.0, 500_000.0));

        // Plage dégénérée min == max
        Assert.Equal(0.0, ExposureScale.ExposureToNormalized(100.0, 100.0, 100.0));
        Assert.Equal(100.0, ExposureScale.NormalizedToExposure(0.5, 100.0, 100.0));
    }

    [Fact]
    public void GetEffectiveSliderMaxUs_CapsAtErgonomic500Ms()
    {
        Assert.Equal(500_000.0, ExposureScale.GetEffectiveSliderMaxUs(35.0, 10_000_000.0));
        Assert.Equal(200_000.0, ExposureScale.GetEffectiveSliderMaxUs(35.0, 200_000.0));
        Assert.Equal(600_000.0, ExposureScale.GetEffectiveSliderMaxUs(600_000.0, 1_000_000.0));
    }

    [Fact]
    public void SnapToCameraBounds_AlignsOnIncrementWithoutExceedingMax()
    {
        // Exemple SFNC 1.x acA1600-20gm : pas de 35 µs à partir de 35 µs.
        Assert.Equal(35.0, ExposureScale.SnapToCameraBounds(10.0, 35.0, 100.0, incrementUs: 35.0));
        Assert.Equal(70.0, ExposureScale.SnapToCameraBounds(60.0, 35.0, 100.0, incrementUs: 35.0));

        // 95 µs est plus proche de 105 µs, mais maxUs = 100 µs : doit retomber sur le dernier pas valide (70 µs).
        Assert.Equal(70.0, ExposureScale.SnapToCameraBounds(95.0, 35.0, 100.0, incrementUs: 35.0));

        // Sans incrément (SFNC 2.x continu) : simple clamping.
        Assert.Equal(95.5, ExposureScale.SnapToCameraBounds(95.5, 35.0, 100.0, incrementUs: null));
    }

    [Fact]
    public void FormatExposure_ProducesReadableBenchUnits()
    {
        Assert.Equal("--", ExposureScale.FormatExposure(0.0));
        Assert.Equal("--", ExposureScale.FormatExposure(double.NaN));
        Assert.Equal("450 µs", ExposureScale.FormatExposure(450.2));
        Assert.Equal("2.50 ms", ExposureScale.FormatExposure(2_500.0));
        Assert.Equal("25.0 ms", ExposureScale.FormatExposure(25_000.0));
    }

    [Fact]
    public void InvalidArguments_ThrowArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ExposureScale.ExposureToNormalized(double.NaN, 35.0, 1000.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExposureScale.NormalizedToExposure(double.NaN, 35.0, 1000.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExposureScale.ExposureToNormalized(100.0, 0.0, 1000.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExposureScale.ExposureToNormalized(100.0, 500.0, 100.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExposureScale.SnapToCameraBounds(double.NaN, 35.0, 1000.0));
    }
}
