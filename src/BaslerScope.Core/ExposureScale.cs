using System.Globalization;

namespace BaslerScope.Core;

/// <summary>
/// Utilitaires sans état de conversion logarithmique et d'alignement GenICam pour le temps d'exposition (µs).
/// </summary>
public static class ExposureScale
{
    /// <summary>
    /// Plafond ergonomique du curseur UI (500 ms = 2 fps min) évitant de bloquer le capteur sur des poses de plusieurs secondes.
    /// </summary>
    public const double ErgonomicMaxExposureUs = 500_000.0;

    /// <summary>
    /// Calcule la borne haute effective du curseur UI à partir des capacités matérielles de la caméra.
    /// </summary>
    public static double GetEffectiveSliderMaxUs(double cameraMinUs, double cameraMaxUs)
    {
        ValidateBounds(cameraMinUs, cameraMaxUs);
        double capped = Math.Min(cameraMaxUs, ErgonomicMaxExposureUs);
        return Math.Max(cameraMinUs, capped);
    }

    /// <summary>
    /// Convertit un temps d'exposition en µs vers une position normalisée <c>[0.0, 1.0]</c> sur échelle logarithmique.
    /// </summary>
    public static double ExposureToNormalized(double exposureUs, double minUs, double maxUs)
    {
        if (double.IsNaN(exposureUs))
        {
            throw new ArgumentOutOfRangeException(nameof(exposureUs), "Exposure cannot be NaN.");
        }

        ValidateBounds(minUs, maxUs);

        if (maxUs <= minUs)
        {
            return 0.0;
        }

        if (exposureUs <= minUs)
        {
            return 0.0;
        }

        if (exposureUs >= maxUs)
        {
            return 1.0;
        }

        double ratio = Math.Log(exposureUs / minUs) / Math.Log(maxUs / minUs);
        return Math.Clamp(ratio, 0.0, 1.0);
    }

    /// <summary>
    /// Convertit une position normalisée <c>[0.0, 1.0]</c> en temps d'exposition µs sur échelle logarithmique.
    /// </summary>
    public static double NormalizedToExposure(double normalizedPosition, double minUs, double maxUs)
    {
        if (double.IsNaN(normalizedPosition))
        {
            throw new ArgumentOutOfRangeException(nameof(normalizedPosition), "Normalized slider position cannot be NaN.");
        }

        ValidateBounds(minUs, maxUs);

        if (maxUs <= minUs || normalizedPosition <= 0.0)
        {
            return minUs;
        }

        if (normalizedPosition >= 1.0)
        {
            return maxUs;
        }

        double exposureUs = minUs * Math.Pow(maxUs / minUs, normalizedPosition);
        return Math.Clamp(exposureUs, minUs, maxUs);
    }

    /// <summary>
    /// Clampe une consigne d'exposition dans <c>[minUs, maxUs]</c> et l'aligne sur l'incrément GenApi éventuel
    /// sans jamais dépasser <paramref name="maxUs"/>.
    /// </summary>
    public static double SnapToCameraBounds(double targetUs, double minUs, double maxUs, double? incrementUs = null)
    {
        if (double.IsNaN(targetUs))
        {
            throw new ArgumentOutOfRangeException(nameof(targetUs), "Target exposure cannot be NaN.");
        }

        ValidateBounds(minUs, maxUs);

        double clamped = Math.Clamp(targetUs, minUs, maxUs);

        if (incrementUs is double step && step > 0.0 && !double.IsNaN(step) && !double.IsInfinity(step))
        {
            double steps = Math.Round((clamped - minUs) / step);
            double snapped = minUs + (steps * step);

            if (snapped > maxUs)
            {
                double maxValidSteps = Math.Floor((maxUs - minUs) / step);
                snapped = minUs + (maxValidSteps * step);
            }

            return Math.Clamp(snapped, minUs, maxUs);
        }

        return clamped;
    }

    /// <summary>
    /// Formate une exposition en µs ou ms de façon compacte et lisible pour l'établi.
    /// </summary>
    public static string FormatExposure(double exposureUs)
    {
        if (double.IsNaN(exposureUs) || double.IsInfinity(exposureUs) || exposureUs <= 0.0)
        {
            return "--";
        }

        if (exposureUs < 1_000.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{exposureUs:0} µs");
        }

        double ms = exposureUs / 1_000.0;
        return ms < 10.0
            ? string.Create(CultureInfo.InvariantCulture, $"{ms:0.00} ms")
            : string.Create(CultureInfo.InvariantCulture, $"{ms:0.0} ms");
    }

    private static void ValidateBounds(double minUs, double maxUs)
    {
        if (double.IsNaN(minUs) || double.IsInfinity(minUs) || minUs <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(minUs), "Minimum exposure must be a finite positive value.");
        }

        if (double.IsNaN(maxUs) || double.IsInfinity(maxUs) || maxUs < minUs)
        {
            throw new ArgumentOutOfRangeException(nameof(maxUs), "Maximum exposure must be a finite value greater than or equal to minUs.");
        }
    }
}
