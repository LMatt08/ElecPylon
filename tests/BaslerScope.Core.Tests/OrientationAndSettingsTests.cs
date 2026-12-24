using BaslerScope.Core;
using Xunit;

namespace BaslerScope.Core.Tests;

public sealed class OrientationAndSettingsTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Rotate90Clockwise_EvenFlipParity_AdvancesInternalAngleForward(bool flipH, bool flipV)
    {
        var o = new ImageOrientation(flipH, flipV, 0);

        o = o.Rotate90Clockwise();
        Assert.Equal(90, o.RotationDegrees);

        o = o.Rotate90Clockwise();
        Assert.Equal(180, o.RotationDegrees);

        o = o.Rotate90Clockwise();
        Assert.Equal(270, o.RotationDegrees);

        o = o.Rotate90Clockwise();
        Assert.Equal(0, o.RotationDegrees);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Rotate90Clockwise_OddFlipParity_AdvancesInternalAngleBackwardForClockwiseScreenResult(bool flipH, bool flipV)
    {
        var o = new ImageOrientation(flipH, flipV, 0);

        o = o.Rotate90Clockwise();
        Assert.Equal(270, o.RotationDegrees);

        o = o.Rotate90Clockwise();
        Assert.Equal(180, o.RotationDegrees);

        o = o.Rotate90Clockwise();
        Assert.Equal(90, o.RotationDegrees);

        o = o.Rotate90Clockwise();
        Assert.Equal(0, o.RotationDegrees);
    }

    [Fact]
    public void Rotate90Clockwise_AndFlips_MatchExactScreenAxesAcrossAll16States()
    {
        int[] angles = [0, 90, 180, 270];
        bool[] bools = [false, true];

        foreach (bool flipH in bools)
        {
            foreach (bool flipV in bools)
            {
                foreach (int angle in angles)
                {
                    var state = new ImageOrientation(flipH, flipV, angle);
                    (double vx, double vy) = state.TransformVector(3.0, 7.0);

                    // R doit toujours faire tourner le vecteur affiché de +90° horaire à l'écran : (vx, vy) -> (-vy, vx).
                    (double rx, double ry) = state.Rotate90Clockwise().TransformVector(3.0, 7.0);
                    Assert.Equal(-vy, rx, precision: 9);
                    Assert.Equal(vx, ry, precision: 9);

                    // H doit toujours inverser X à l'écran sans changer Y.
                    (double hx, double hy) = state.ToggleFlipHorizontal().TransformVector(3.0, 7.0);
                    Assert.Equal(-vx, hx, precision: 9);
                    Assert.Equal(vy, hy, precision: 9);

                    // V doit toujours inverser Y à l'écran sans changer X.
                    (double fx, double fy) = state.ToggleFlipVertical().TransformVector(3.0, 7.0);
                    Assert.Equal(vx, fx, precision: 9);
                    Assert.Equal(-vy, fy, precision: 9);
                }
            }
        }
    }

    [Fact]
    public void GetOrientedSize_SwapsDimensionsAt90And270Only()
    {
        Assert.Equal((1626, 1236), new ImageOrientation(false, false, 0).GetOrientedSize(1626, 1236));
        Assert.Equal((1236, 1626), new ImageOrientation(false, false, 90).GetOrientedSize(1626, 1236));
        Assert.Equal((1626, 1236), new ImageOrientation(true, false, 180).GetOrientedSize(1626, 1236));
        Assert.Equal((1236, 1626), new ImageOrientation(false, true, 270).GetOrientedSize(1626, 1236));
    }

    [Fact]
    public void SettingsStore_RoundTrip_PersistsAndNormalizesValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"BaslerScopeTests_{Guid.NewGuid():N}");
        try
        {
            string settingsPath = SettingsStore.GetDefaultSettingsPath(tempDir);
            string customCaptures = Path.Combine(tempDir, "mes_captures");

            var saved = new AppSettings
            {
                Gamma = 0.65,
                ZebraEnabled = true,
                FlipHorizontal = true,
                FlipVertical = false,
                RotationDegrees = 270,
                CaptureDirectory = customCaptures
            };

            Assert.True(SettingsStore.TrySave(settingsPath, saved));
            Assert.True(File.Exists(settingsPath));

            AppSettings loaded = SettingsStore.Load(settingsPath);
            Assert.Equal(0.65, loaded.Gamma, precision: 6);
            Assert.True(loaded.ZebraEnabled);
            Assert.True(loaded.FlipHorizontal);
            Assert.False(loaded.FlipVertical);
            Assert.Equal(270, loaded.RotationDegrees);
            Assert.Equal(customCaptures, loaded.CaptureDirectory);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SettingsStore_MissingOrCorruptedJson_ReturnsDefaultsSilently()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"BaslerScopeTests_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            string settingsPath = SettingsStore.GetDefaultSettingsPath(tempDir);

            // Fichier absent
            AppSettings fromMissing = SettingsStore.Load(settingsPath);
            Assert.Equal(1.0, fromMissing.Gamma);
            Assert.False(fromMissing.ZebraEnabled);
            Assert.True(fromMissing.ToOrientation().IsIdentity);
            Assert.Equal(Path.Combine(tempDir, "captures"), fromMissing.CaptureDirectory);

            // Fichier JSON corrompu
            File.WriteAllText(settingsPath, "{ invalid json !!!");
            AppSettings fromCorrupted = SettingsStore.Load(settingsPath);
            Assert.Equal(1.0, fromCorrupted.Gamma);
            Assert.False(fromCorrupted.ZebraEnabled);
            Assert.True(fromCorrupted.ToOrientation().IsIdentity);

            // Valeurs hors bornes dans le JSON
            File.WriteAllText(
                settingsPath,
                """
                {
                  "Gamma": 0.01,
                  "ZebraEnabled": true,
                  "FlipHorizontal": false,
                  "FlipVertical": true,
                  "RotationDegrees": 45,
                  "CaptureDirectory": "   "
                }
                """);
            AppSettings clamped = SettingsStore.Load(settingsPath);
            Assert.Equal(FrameLutProcessor.MinGamma, clamped.Gamma);
            Assert.True(clamped.ZebraEnabled);
            Assert.Equal(0, clamped.RotationDegrees);
            Assert.Equal(Path.Combine(tempDir, "captures"), clamped.CaptureDirectory);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void CaptureFileNamer_ResolvesCollisionsWithinSameSecond()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"BaslerScopeTests_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            var timestamp = new DateTime(2026, 12, 24, 18, 45, 12);

            string p0 = CaptureFileNamer.ResolveUniquePngPath(tempDir, timestamp);
            Assert.Equal("20261224_184512.png", Path.GetFileName(p0));
            File.WriteAllBytes(p0, [1]);

            string p1 = CaptureFileNamer.ResolveUniquePngPath(tempDir, timestamp);
            Assert.Equal("20261224_184512_1.png", Path.GetFileName(p1));
            File.WriteAllBytes(p1, [1]);

            string p2 = CaptureFileNamer.ResolveUniquePngPath(tempDir, timestamp);
            Assert.Equal("20261224_184512_2.png", Path.GetFileName(p2));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
