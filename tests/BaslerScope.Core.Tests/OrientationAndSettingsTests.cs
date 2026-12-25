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
    public void SensorToOriented_And_OrientedToSensor_FormExactBijectionAcrossDihedralGroup()
    {
        const int w = 1626;
        const int h = 1236;

        SensorPoint[] testPoints =
        [
            new(0.0, 0.0),
            new(w, 0.0),
            new(0.0, h),
            new(w, h),
            SensorPoint.FromPixelCenter(0, 0),
            SensorPoint.FromPixelCenter(w - 1, h - 1),
            SensorPoint.SensorCenter(w, h),
            new(317.25, 891.75) // Point asymétrique sub-pixel sur rectangle non carré
        ];

        int[] angles = [0, 90, 180, 270];
        bool[] bools = [false, true];
        var distinctTransforms = new HashSet<(double X, double Y)>();

        foreach (bool flipH in bools)
        {
            foreach (bool flipV in bools)
            {
                foreach (int angle in angles)
                {
                    var orientation = new ImageOrientation(flipH, flipV, angle);
                    (int ow, int oh) = orientation.GetOrientedSize(w, h);

                    // Empreinte de la symétrie sur le point asymétrique (doit couvrir exactement les 8 éléments de D4).
                    distinctTransforms.Add(orientation.SensorToOriented(317.25, 891.75, w, h));

                    // Le centre géométrique du capteur reste toujours au centre exact de la boîte orientée.
                    (double cx, double cy) = orientation.SensorToOriented(SensorPoint.SensorCenter(w, h), w, h);
                    Assert.Equal(ow * 0.5, cx, precision: 9);
                    Assert.Equal(oh * 0.5, cy, precision: 9);

                    foreach (SensorPoint pt in testPoints)
                    {
                        (double ox, double oy) = orientation.SensorToOriented(pt, w, h);
                        Assert.InRange(ox, 0.0, ow);
                        Assert.InRange(oy, 0.0, oh);

                        SensorPoint roundTrip = orientation.OrientedToSensor(ox, oy, w, h);
                        Assert.Equal(pt.U, roundTrip.U, precision: 9);
                        Assert.Equal(pt.V, roundTrip.V, precision: 9);
                    }

                    // Cohérence différentielle avec TransformVector :
                    // la différence entre deux points projetés est exactement l'image du vecteur différence.
                    (double p0x, double p0y) = orientation.SensorToOriented(100.0, 200.0, w, h);
                    (double p1x, double p1y) = orientation.SensorToOriented(130.0, 270.0, w, h);
                    (double dvx, double dvy) = orientation.TransformVector(30.0, 70.0);
                    Assert.Equal(dvx, p1x - p0x, precision: 9);
                    Assert.Equal(dvy, p1y - p0y, precision: 9);
                }
            }
        }

        Assert.Equal(8, distinctTransforms.Count);
    }

    [Fact]
    public void HalfPixelConvention_MapsTopLeftPixelCenterToExactCornerPixelCenters()
    {
        const int w = 1626;
        const int h = 1236;
        SensorPoint topLeftPixelCenter = SensorPoint.FromPixelCenter(0, 0); // (0.5, 0.5)

        // Identité -> (0.5, 0.5)
        Assert.Equal((0.5, 0.5), ImageOrientation.Identity.SensorToOriented(topLeftPixelCenter, w, h));

        // FlipH seul -> centre du pixel haut-droit (W - 1, 0) == (W - 0.5, 0.5)
        Assert.Equal((w - 0.5, 0.5), new ImageOrientation(true, false, 0).SensorToOriented(topLeftPixelCenter, w, h));

        // FlipV seul -> centre du pixel bas-gauche (0, H - 1) == (0.5, H - 0.5)
        Assert.Equal((0.5, h - 0.5), new ImageOrientation(false, true, 0).SensorToOriented(topLeftPixelCenter, w, h));

        // Rotation 90° horaire -> boîte H × W, centre du pixel haut-droit (H - 1, 0) == (H - 0.5, 0.5)
        Assert.Equal((h - 0.5, 0.5), new ImageOrientation(false, false, 90).SensorToOriented(topLeftPixelCenter, w, h));

        // Rotation 180° -> centre du pixel bas-droit (W - 1, H - 1) == (W - 0.5, H - 0.5)
        Assert.Equal((w - 0.5, h - 0.5), new ImageOrientation(false, false, 180).SensorToOriented(topLeftPixelCenter, w, h));

        // Rotation 270° horaire -> boîte H × W, centre du pixel bas-gauche (0, W - 1) == (0.5, W - 0.5)
        Assert.Equal((0.5, w - 0.5), new ImageOrientation(false, false, 270).SensorToOriented(topLeftPixelCenter, w, h));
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
    public void SettingsStore_AtomicRoundTrip_PersistsAllFieldsWithoutLeftoverTempFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"BaslerScopeTests_{Guid.NewGuid():N}");
        try
        {
            string settingsPath = SettingsStore.GetDefaultSettingsPath(tempDir);
            string customCaptures = Path.Combine(tempDir, "mes_captures");

            var first = new AppSettings
            {
                Gamma = 0.65,
                ZebraEnabled = true,
                ReticleEnabled = true,
                FlipHorizontal = true,
                FlipVertical = false,
                RotationDegrees = 270,
                CaptureDirectory = customCaptures
            };

            Assert.True(SettingsStore.TrySave(settingsPath, first));
            Assert.True(File.Exists(settingsPath));

            // Écrasement atomique d'un fichier existant
            var second = first with { Gamma = 1.25, ReticleEnabled = false };
            Assert.True(SettingsStore.TrySave(settingsPath, second));

            string[] tmpFiles = Directory.GetFiles(tempDir, "*.tmp");
            Assert.Empty(tmpFiles);

            AppSettings loaded = SettingsStore.Load(settingsPath, fallbackBaseDirectory: tempDir);
            Assert.Equal(1.25, loaded.Gamma, precision: 6);
            Assert.True(loaded.ZebraEnabled);
            Assert.False(loaded.ReticleEnabled);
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
    public void SettingsStore_LoadOrMigrate_ImportsLegacyOnce_UpgradesOldBinCaptures_AndPreservesCustomDir()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"BaslerScopeTests_{Guid.NewGuid():N}");
        try
        {
            string legacyBinDir = Path.Combine(tempDir, "bin_release");
            string newAppDataDir = Path.Combine(tempDir, "local_appdata");
            string newPicturesDir = Path.Combine(tempDir, "Pictures", "ElecPylon");
            Directory.CreateDirectory(legacyBinDir);

            string legacyPath = Path.Combine(legacyBinDir, "settings.json");
            string targetPath = Path.Combine(newAppDataDir, "settings.json");

            // Cas 1 : l'ancien settings.json pointait sur l'ancien défaut <bin>\captures -> doit migrer vers Pictures\ElecPylon
            var legacyWithOldDefault = new AppSettings
            {
                Gamma = 0.35,
                ZebraEnabled = true,
                FlipHorizontal = false,
                FlipVertical = true,
                RotationDegrees = 90,
                CaptureDirectory = Path.Combine(legacyBinDir, "captures")
            };
            Assert.True(SettingsStore.TrySave(legacyPath, legacyWithOldDefault));

            AppSettings migrated = SettingsStore.LoadOrMigrate(
                targetPath,
                legacyPath,
                explicitDefaultCaptureDirectory: newPicturesDir);

            Assert.True(File.Exists(targetPath));
            Assert.Equal(0.35, migrated.Gamma, precision: 6);
            Assert.True(migrated.ZebraEnabled);
            Assert.True(migrated.FlipVertical);
            Assert.Equal(90, migrated.RotationDegrees);
            Assert.Equal(newPicturesDir, migrated.CaptureDirectory);

            // Une fois targetPath créé, modifier legacyPath ne doit plus jamais écraser targetPath.
            Assert.True(SettingsStore.TrySave(legacyPath, legacyWithOldDefault with { Gamma = 1.9 }));
            AppSettings reloaded = SettingsStore.LoadOrMigrate(
                targetPath,
                legacyPath,
                explicitDefaultCaptureDirectory: newPicturesDir);
            Assert.Equal(0.35, reloaded.Gamma, precision: 6);

            // Cas 2 : si l'ancien settings.json avait un dossier personnalisé par l'utilisateur, il est conservé.
            string targetPath2 = Path.Combine(newAppDataDir, "settings_custom.json");
            string customLabFolder = Path.Combine(tempDir, "Labo_PCB");
            Assert.True(SettingsStore.TrySave(legacyPath, legacyWithOldDefault with { CaptureDirectory = customLabFolder }));

            AppSettings migratedCustom = SettingsStore.LoadOrMigrate(
                targetPath2,
                legacyPath,
                explicitDefaultCaptureDirectory: newPicturesDir);
            Assert.Equal(customLabFolder, migratedCustom.CaptureDirectory);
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
            AppSettings fromMissing = SettingsStore.Load(settingsPath, fallbackBaseDirectory: tempDir);
            Assert.Equal(1.0, fromMissing.Gamma);
            Assert.False(fromMissing.ZebraEnabled);
            Assert.False(fromMissing.ReticleEnabled);
            Assert.True(fromMissing.ToOrientation().IsIdentity);
            Assert.Equal(Path.Combine(tempDir, "captures"), fromMissing.CaptureDirectory);

            // Fichier JSON corrompu
            File.WriteAllText(settingsPath, "{ invalid json !!!");
            AppSettings fromCorrupted = SettingsStore.Load(settingsPath, fallbackBaseDirectory: tempDir);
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
                  "ReticleEnabled": true,
                  "FlipHorizontal": false,
                  "FlipVertical": true,
                  "RotationDegrees": 45,
                  "CaptureDirectory": "   "
                }
                """);
            AppSettings clamped = SettingsStore.Load(settingsPath, fallbackBaseDirectory: tempDir);
            Assert.Equal(FrameLutProcessor.MinGamma, clamped.Gamma);
            Assert.True(clamped.ZebraEnabled);
            Assert.True(clamped.ReticleEnabled);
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
    public void CaptureDirectoryValidator_VerifiesWritableDir_AndRejectsInvalidTarget()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"BaslerScopeTests_{Guid.NewGuid():N}");
        try
        {
            string validTarget = Path.Combine(tempDir, "sub", "captures,v2");
            Assert.True(CaptureDirectoryValidator.TryEnsureWritable(validTarget, out string normalized, out string? error));
            Assert.Null(error);
            Assert.True(Directory.Exists(normalized));
            Assert.Empty(Directory.GetFiles(normalized)); // Le fichier sonde DeleteOnClose ne laisse aucune trace.

            // Chemin invalide : un fichier existant bloque la création d'un dossier du même nom.
            string blockingFile = Path.Combine(tempDir, "not_a_directory");
            File.WriteAllBytes(blockingFile, [0x01]);
            Assert.False(CaptureDirectoryValidator.TryEnsureWritable(blockingFile, out _, out string? failError));
            Assert.False(string.IsNullOrWhiteSpace(failError));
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
    public void CaptureFileNamer_SupportsRawAndAnnotatedSuffixes_AndResolvesCollisions()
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

            string a0 = CaptureFileNamer.ResolveUniquePngPath(tempDir, timestamp, suffixTag: "annot");
            Assert.Equal("20261224_184512_annot.png", Path.GetFileName(a0));
            File.WriteAllBytes(a0, [1]);

            string a1 = CaptureFileNamer.ResolveUniquePngPath(tempDir, timestamp, suffixTag: "annot");
            Assert.Equal("20261224_184512_annot_1.png", Path.GetFileName(a1));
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
    public void ReticleAnnotationBuilder_CentersGeometryAtExactSensorMidpoint()
    {
        IReadOnlyList<VectorAnnotation> items = ReticleAnnotationBuilder.BuildCenterReticle(1626, 1236);
        Assert.Equal(6, items.Count);

        CircleAnnotation[] circles = items.OfType<CircleAnnotation>().ToArray();
        Assert.Equal(2, circles.Length);
        Assert.All(circles, c =>
        {
            Assert.Equal(813.0, c.Center.U);
            Assert.Equal(618.0, c.Center.V);
            Assert.True(c.RadiusSensorPx > 0.0);
        });
    }
}
