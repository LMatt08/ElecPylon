using System.Text.Json;

namespace BaslerScope.Core;

public sealed record AppSettings
{
    public double Gamma { get; init; } = FrameLutProcessor.DefaultGamma;
    public bool ZebraEnabled { get; init; }
    public bool FlipHorizontal { get; init; }
    public bool FlipVertical { get; init; }
    public int RotationDegrees { get; init; }
    public string CaptureDirectory { get; init; } = string.Empty;

    public static string GetDefaultCaptureDirectory(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;
        return Path.Combine(root, "captures");
    }

    public static AppSettings CreateDefault(string? baseDirectory = null) =>
        new()
        {
            Gamma = FrameLutProcessor.DefaultGamma,
            ZebraEnabled = false,
            FlipHorizontal = false,
            FlipVertical = false,
            RotationDegrees = 0,
            CaptureDirectory = GetDefaultCaptureDirectory(baseDirectory)
        };

    public AppSettings Normalize(string? baseDirectory = null)
    {
        double cleanGamma = double.IsNaN(Gamma) || double.IsInfinity(Gamma)
            ? FrameLutProcessor.DefaultGamma
            : Math.Clamp(Gamma, FrameLutProcessor.MinGamma, FrameLutProcessor.MaxGamma);

        string cleanDirectory = string.IsNullOrWhiteSpace(CaptureDirectory)
            ? GetDefaultCaptureDirectory(baseDirectory)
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

    public static string GetDefaultSettingsPath(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;
        return Path.Combine(root, "settings.json");
    }

    public static AppSettings Load(string filePath, string? fallbackBaseDirectory = null)
    {
        string? baseDir = fallbackBaseDirectory ?? (string.IsNullOrWhiteSpace(filePath) ? null : Path.GetDirectoryName(filePath));

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return AppSettings.CreateDefault(baseDir);
        }

        try
        {
            string json = File.ReadAllText(filePath);
            AppSettings? parsed = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
            return parsed is null
                ? AppSettings.CreateDefault(baseDir)
                : parsed.Normalize(baseDir);
        }
        catch
        {
            // Retour silencieux aux valeurs par défaut si le fichier est corrompu ou inaccessible.
            return AppSettings.CreateDefault(baseDir);
        }
    }

    public static bool TrySave(string filePath, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        try
        {
            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AppSettings normalized = settings.Normalize(directory);
            string json = JsonSerializer.Serialize(normalized, SerializerOptions);
            File.WriteAllText(filePath, json);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public static class CaptureFileNamer
{
    public static string ResolveUniquePngPath(string directory, DateTime timestamp)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Capture directory cannot be empty.", nameof(directory));
        }

        string stem = timestamp.ToString("yyyyMMdd_HHmmss");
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
