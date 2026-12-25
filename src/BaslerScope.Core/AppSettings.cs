using System.Text;
using System.Text.Json;

namespace BaslerScope.Core;

public sealed record AppSettings
{
    public const string ApplicationFolderName = "ElecPylon";

    public double Gamma { get; init; } = FrameLutProcessor.DefaultGamma;
    public bool ZebraEnabled { get; init; }
    public bool ReticleEnabled { get; init; }
    public bool FlipHorizontal { get; init; }
    public bool FlipVertical { get; init; }
    public int RotationDegrees { get; init; }
    public string CaptureDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Retourne le dossier de capture par défaut (<c>Pictures\ElecPylon</c> en production,
    /// ou <c>&lt;overrideBaseDirectory&gt;\captures</c> lorsqu'un répertoire racine isolé est injecté en test).
    /// </summary>
    public static string GetDefaultCaptureDirectory(string? overrideBaseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideBaseDirectory))
        {
            return Path.Combine(overrideBaseDirectory, "captures");
        }

        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrWhiteSpace(pictures))
        {
            return Path.Combine(pictures, ApplicationFolderName);
        }

        return Path.Combine(AppContext.BaseDirectory, "captures");
    }

    public static AppSettings CreateDefault(string? overrideBaseDirectory = null) =>
        new()
        {
            Gamma = FrameLutProcessor.DefaultGamma,
            ZebraEnabled = false,
            ReticleEnabled = false,
            FlipHorizontal = false,
            FlipVertical = false,
            RotationDegrees = 0,
            CaptureDirectory = GetDefaultCaptureDirectory(overrideBaseDirectory)
        };

    public AppSettings Normalize(string? overrideBaseDirectory = null, string? explicitDefaultCaptureDirectory = null)
    {
        double cleanGamma = double.IsNaN(Gamma) || double.IsInfinity(Gamma)
            ? FrameLutProcessor.DefaultGamma
            : Math.Clamp(Gamma, FrameLutProcessor.MinGamma, FrameLutProcessor.MaxGamma);

        string fallbackCaptureDir = !string.IsNullOrWhiteSpace(explicitDefaultCaptureDirectory)
            ? explicitDefaultCaptureDirectory
            : GetDefaultCaptureDirectory(overrideBaseDirectory);

        string cleanDirectory = string.IsNullOrWhiteSpace(CaptureDirectory)
            ? fallbackCaptureDir
            : CaptureDirectory.Trim();

        return this with
        {
            Gamma = cleanGamma,
            RotationDegrees = ImageOrientation.NormalizeRotation(RotationDegrees),
            CaptureDirectory = cleanDirectory
        };
    }

    public ImageOrientation ToOrientation() =>
        new(FlipHorizontal, FlipVertical, RotationDegrees);
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Chemin nominal de persistance utilisateur (<c>%LOCALAPPDATA%\ElecPylon\settings.json</c>),
    /// ou <c>&lt;overrideDirectory&gt;\settings.json</c> si un dossier de test est fourni.
    /// </summary>
    public static string GetDefaultSettingsPath(string? overrideDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return Path.Combine(overrideDirectory, "settings.json");
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string root = !string.IsNullOrWhiteSpace(localAppData)
            ? Path.Combine(localAppData, AppSettings.ApplicationFolderName)
            : AppContext.BaseDirectory;

        return Path.Combine(root, "settings.json");
    }

    /// <summary>
    /// Ancien emplacement Jalon 2 (<c>AppContext.BaseDirectory\settings.json</c>) utilisé pour la migration douce.
    /// </summary>
    public static string GetLegacySettingsPath(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;
        return Path.Combine(root, "settings.json");
    }

    public static AppSettings Load(
        string filePath,
        string? fallbackBaseDirectory = null,
        string? explicitDefaultCaptureDirectory = null)
    {
        AppSettings fallbackDefaults = BuildDefaults(fallbackBaseDirectory, explicitDefaultCaptureDirectory);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return fallbackDefaults;
        }

        try
        {
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
            return parsed is null
                ? fallbackDefaults
                : parsed.Normalize(fallbackBaseDirectory, fallbackDefaults.CaptureDirectory);
        }
        catch
        {
            // Retour silencieux aux valeurs par défaut si le fichier est corrompu ou inaccessible.
            return fallbackDefaults;
        }
    }

    /// <summary>
    /// Charge <paramref name="targetPath"/> s'il existe ; sinon, importe une seule fois <paramref name="legacyPath"/>
    /// s'il est présent (en remplaçant l'ancien sous-dossier binaire <c>captures</c> auto-généré par le nouveau
    /// dossier de capture par défaut, tout en conservant un éventuel chemin personnalisé) et écrit immédiatement
    /// le fichier migré de façon atomique dans <paramref name="targetPath"/>.
    /// </summary>
    public static AppSettings LoadOrMigrate(
        string targetPath,
        string? legacyPath = null,
        string? explicitDefaultCaptureDirectory = null)
    {
        string cleanDefaultCaptureDir = !string.IsNullOrWhiteSpace(explicitDefaultCaptureDirectory)
            ? explicitDefaultCaptureDirectory
            : AppSettings.GetDefaultCaptureDirectory();

        if (!string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath))
        {
            return Load(targetPath, explicitDefaultCaptureDirectory: cleanDefaultCaptureDir);
        }

        if (!string.IsNullOrWhiteSpace(legacyPath)
            && File.Exists(legacyPath)
            && !PathsAreEqual(targetPath, legacyPath))
        {
            try
            {
                string json = File.ReadAllText(legacyPath, Encoding.UTF8);
                AppSettings? legacyParsed = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                if (legacyParsed is not null)
                {
                    string? legacyDir = Path.GetDirectoryName(legacyPath);
                    string? oldAutoCapturesDir = string.IsNullOrWhiteSpace(legacyDir)
                        ? null
                        : Path.Combine(legacyDir, "captures");

                    string migratedCaptureDir = legacyParsed.CaptureDirectory;
                    if (string.IsNullOrWhiteSpace(migratedCaptureDir)
                        || (oldAutoCapturesDir is not null && PathsAreEqual(migratedCaptureDir, oldAutoCapturesDir)))
                    {
                        migratedCaptureDir = cleanDefaultCaptureDir;
                    }

                    AppSettings migrated = (legacyParsed with { CaptureDirectory = migratedCaptureDir })
                        .Normalize(explicitDefaultCaptureDirectory: cleanDefaultCaptureDir);

                    TrySave(targetPath, migrated, explicitDefaultCaptureDirectory: cleanDefaultCaptureDir);
                    return migrated;
                }
            }
            catch
            {
                // En cas d'ancien fichier illisible ou corrompu, repli propre sur les valeurs par défaut.
            }
        }

        return BuildDefaults(fallbackBaseDirectory: null, explicitDefaultCaptureDirectory: cleanDefaultCaptureDir);
    }

    /// <summary>
    /// Sauvegarde atomique via écriture dans un fichier temporaire voisin suivie d'un <see cref="File.Move(string, string, bool)"/>.
    /// </summary>
    public static bool TrySave(
        string filePath,
        AppSettings settings,
        string? explicitDefaultCaptureDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        string? directory = Path.GetDirectoryName(filePath);
        string tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AppSettings normalized = settings.Normalize(
                overrideBaseDirectory: directory,
                explicitDefaultCaptureDirectory: explicitDefaultCaptureDirectory);
            string json = JsonSerializer.Serialize(normalized, SerializerOptions);

            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, filePath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Ignorer en nettoyage d'erreur.
                }
            }
        }
    }

    private static AppSettings BuildDefaults(string? fallbackBaseDirectory, string? explicitDefaultCaptureDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitDefaultCaptureDirectory))
        {
            return AppSettings.CreateDefault() with { CaptureDirectory = explicitDefaultCaptureDirectory.Trim() };
        }

        return AppSettings.CreateDefault(fallbackBaseDirectory);
    }

    private static bool PathsAreEqual(string? pathA, string? pathB)
    {
        if (string.IsNullOrWhiteSpace(pathA) || string.IsNullOrWhiteSpace(pathB))
        {
            return false;
        }

        try
        {
            string fullA = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pathA.Trim()));
            string fullB = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pathB.Trim()));
            return string.Equals(fullA, fullB, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(pathA.Trim(), pathB.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}

public static class CaptureDirectoryValidator
{
    /// <summary>
    /// Vérifie qu'un dossier de capture peut être créé et accepte réellement l'écriture d'un fichier.
    /// </summary>
    public static bool TryEnsureWritable(
        string? directoryPath,
        out string normalizedFullPath,
        out string? errorMessage)
    {
        normalizedFullPath = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            errorMessage = "Chemin de dossier vide.";
            return false;
        }

        try
        {
            normalizedFullPath = Path.GetFullPath(directoryPath.Trim());
            Directory.CreateDirectory(normalizedFullPath);

            string probePath = Path.Combine(normalizedFullPath, $".elecpylon_write_probe_{Guid.NewGuid():N}.tmp");
            using var probeStream = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);

            probeStream.WriteByte(0x4F);
            probeStream.Flush();
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Formate un chemin long en libellé court lisible (ex. <c>…\Pictures\ElecPylon</c>) pour la barre d'outils.
    /// </summary>
    public static string FormatShortDisplay(string? directoryPath, int maxLength = 26)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return "--";
        }

        string trimmed = Path.TrimEndingDirectorySeparator(directoryPath.Trim());
        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        string leaf = Path.GetFileName(trimmed);
        string? parentDir = Path.GetDirectoryName(trimmed);
        string parentLeaf = string.IsNullOrWhiteSpace(parentDir) ? string.Empty : Path.GetFileName(parentDir);

        if (!string.IsNullOrWhiteSpace(parentLeaf) && !string.IsNullOrWhiteSpace(leaf))
        {
            string combined = $"…\\{parentLeaf}\\{leaf}";
            if (combined.Length <= maxLength + 6)
            {
                return combined;
            }
        }

        if (!string.IsNullOrWhiteSpace(leaf))
        {
            return leaf.Length <= maxLength ? $"…\\{leaf}" : $"…{leaf[^(maxLength - 1)..]}";
        }

        return $"…{trimmed[^(maxLength - 1)..]}";
    }
}

public static class CaptureFileNamer
{
    public static string ResolveUniquePngPath(string directory, DateTime timestamp, string? suffixTag = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Capture directory cannot be empty.", nameof(directory));
        }

        string baseTimestamp = timestamp.ToString("yyyyMMdd_HHmmss");
        string stem = string.IsNullOrWhiteSpace(suffixTag)
            ? baseTimestamp
            : $"{baseTimestamp}_{suffixTag.Trim()}";

        string candidate = Path.Combine(directory, $"{stem}.png");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        int suffix = 1;
        while (true)
        {
            candidate = Path.Combine(directory, $"{stem}_{suffix}.png");
            if (!File.Exists(candidate))
            {
                return candidate;
            }

            suffix++;
        }
    }
}
