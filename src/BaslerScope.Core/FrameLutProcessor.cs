namespace BaslerScope.Core;

/// <summary>
/// Convertisseur Mono8 vers Bgra32 en une passe <c>unsafe</c> via table de correspondance (LUT) 256 entrées,
/// combinant correction Gamma (<c>0.3</c> à <c>2.0</c>) et alerte de saturation Zebra (<c>pixel == 255</c>).
/// </summary>
public sealed class FrameLutProcessor
{
    public const double MinGamma = 0.3;
    public const double MaxGamma = 2.0;
    public const double DefaultGamma = 1.0;

    /// <summary>Rouge vif opaque au format Bgra32 little-endian (B=0x00, G=0x00, R=0xFF, A=0xFF).</summary>
    public const uint ZebraColorBgra32 = 0xFFFF0000u;

    private readonly uint[] _liveLut = new uint[256];
    private readonly uint[] _cleanLut = new uint[256];

    private double _gamma = DefaultGamma;
    private bool _zebraEnabled;

    public FrameLutProcessor(double initialGamma = DefaultGamma, bool initialZebraEnabled = false)
    {
        if (double.IsNaN(initialGamma))
        {
            throw new ArgumentOutOfRangeException(nameof(initialGamma), "Gamma cannot be NaN.");
        }

        _gamma = Math.Clamp(initialGamma, MinGamma, MaxGamma);
        _zebraEnabled = initialZebraEnabled;
        RebuildLut(recomputeGammaCurve: true);
    }

    public double Gamma
    {
        get => _gamma;
        set
        {
            if (double.IsNaN(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Gamma cannot be NaN.");
            }

            double clamped = Math.Clamp(value, MinGamma, MaxGamma);
            if (clamped == _gamma)
            {
                return;
            }

            _gamma = clamped;
            RebuildLut(recomputeGammaCurve: true);
        }
    }

    public bool ZebraEnabled
    {
        get => _zebraEnabled;
        set
        {
            if (value == _zebraEnabled)
            {
                return;
            }

            _zebraEnabled = value;
            RebuildLut(recomputeGammaCurve: false);
        }
    }

    /// <summary>
    /// Nombre de mises à jour effectives de la LUT (diagnostic et tests unitaires).
    /// </summary>
    public long LutRebuildCount { get; private set; }

    /// <summary>
    /// Retourne la valeur Bgra32 précalculée pour une intensité Mono8 donnée.
    /// </summary>
    public uint Lookup(byte mono8Value, bool includeZebra = true)
    {
        uint[] lut = (includeZebra && _zebraEnabled) ? _liveLut : _cleanLut;
        return lut[mono8Value];
    }

    /// <summary>
    /// Applique la conversion Mono8 vers Bgra32 en une seule passe ligne par ligne, sans aucune allocation.
    /// </summary>
    public void Apply(
        ReadOnlySpan<byte> sourceMono8,
        int width,
        int height,
        int sourceStride,
        nint destinationBackBuffer,
        int destinationStrideBytes,
        bool includeZebra = true)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        if (sourceStride < width)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceStride), "Source stride must be greater than or equal to width.");
        }

        long minDestinationRowBytes = (long)width * sizeof(uint);
        if (destinationStrideBytes < minDestinationRowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(destinationStrideBytes),
                "Destination stride must be greater than or equal to width * 4 bytes.");
        }

        if (destinationBackBuffer == 0)
        {
            throw new ArgumentNullException(nameof(destinationBackBuffer));
        }

        long requiredSourceBytes = (long)sourceStride * height;
        if (sourceMono8.Length < requiredSourceBytes)
        {
            throw new ArgumentException("Source buffer is smaller than sourceStride * height.", nameof(sourceMono8));
        }

        _ = checked(((long)(height - 1) * destinationStrideBytes) + minDestinationRowBytes);

        uint[] selectedLut = (includeZebra && _zebraEnabled) ? _liveLut : _cleanLut;

        unsafe
        {
            byte* dstBase = (byte*)destinationBackBuffer;

            fixed (byte* srcBase = sourceMono8)
            fixed (uint* lut = selectedLut)
            {
                for (int y = 0; y < height; y++)
                {
                    byte* srcRow = srcBase + ((long)y * sourceStride);
                    uint* dstRow = (uint*)(dstBase + ((long)y * destinationStrideBytes));

                    for (int x = 0; x < width; x++)
                    {
                        dstRow[x] = lut[srcRow[x]];
                    }
                }
            }
        }
    }

    private void RebuildLut(bool recomputeGammaCurve)
    {
        if (recomputeGammaCurve)
        {
            double gamma = _gamma;
            for (int i = 0; i < 256; i++)
            {
                double normalized = i / 255.0;
                int corrected = (int)Math.Round(Math.Pow(normalized, gamma) * 255.0);
                uint v = (uint)Math.Clamp(corrected, 0, 255);
                uint bgra = 0xFF000000u | (v << 16) | (v << 8) | v;

                _cleanLut[i] = bgra;
                _liveLut[i] = bgra;
            }
        }

        _liveLut[255] = _zebraEnabled ? ZebraColorBgra32 : _cleanLut[255];
        LutRebuildCount++;
    }
}
