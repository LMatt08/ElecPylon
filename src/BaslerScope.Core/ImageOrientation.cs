namespace BaslerScope.Core;

/// <summary>
/// État d'orientation de l'image avec convention d'application :
/// <b>1. Rotation horaire (0/90/180/270°)</b> autour de l'origine, puis <b>2. Flip Horizontal / Vertical</b>.
/// Cette convention garantit que les touches H et V inversent toujours l'image dans le repère de l'écran.
/// </summary>
public readonly record struct ImageOrientation
{
    public static ImageOrientation Identity => default;

    public bool FlipHorizontal { get; }
    public bool FlipVertical { get; }
    public int RotationDegrees { get; }

    public ImageOrientation(bool flipHorizontal, bool flipVertical, int rotationDegrees)
    {
        FlipHorizontal = flipHorizontal;
        FlipVertical = flipVertical;
        RotationDegrees = NormalizeRotation(rotationDegrees);
    }

    public bool IsQuarterTurn => RotationDegrees is 90 or 270;

    public bool IsIdentity => !FlipHorizontal && !FlipVertical && RotationDegrees == 0;

    public ImageOrientation ToggleFlipHorizontal() =>
        new(!FlipHorizontal, FlipVertical, RotationDegrees);

    public ImageOrientation ToggleFlipVertical() =>
        new(FlipHorizontal, !FlipVertical, RotationDegrees);

    /// <summary>
    /// Fait tourner l'image affichée de 90° dans le sens horaire à l'écran.
    /// Comme le Flip est appliqué après la Rotation, un nombre impair de flips inverse l'orientation du plan :
    /// on ajuste alors l'angle interne de -90° (+270° mod 360) pour que le résultat visuel tourne toujours de +90° horaire.
    /// </summary>
    public ImageOrientation Rotate90Clockwise()
    {
        int delta = (FlipHorizontal ^ FlipVertical) ? -90 : 90;
        return new ImageOrientation(FlipHorizontal, FlipVertical, RotationDegrees + delta);
    }

    public (int Width, int Height) GetOrientedSize(int width, int height)
    {
        if (width < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        return IsQuarterTurn ? (height, width) : (width, height);
    }

    /// <summary>
    /// Transforme un vecteur 2D dans le repère écran (X vers la droite, Y vers le bas) selon l'ordre
    /// Rotation horaire d'abord, puis Flip H/V ensuite (autour de (0, 0)).
    /// </summary>
    public (double X, double Y) TransformVector(double x, double y)
    {
        (double rx, double ry) = RotationDegrees switch
        {
            90 => (-y, x),
            180 => (-x, -y),
            270 => (y, -x),
            _ => (x, y)
        };

        if (FlipHorizontal)
        {
            rx = -rx;
        }

        if (FlipVertical)
        {
            ry = -ry;
        }

        return (rx, ry);
    }

    public static int NormalizeRotation(int degrees)
    {
        int mod = ((degrees % 360) + 360) % 360;
        return mod is 0 or 90 or 180 or 270 ? mod : 0;
    }
}
