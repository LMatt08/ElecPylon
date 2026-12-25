namespace BaslerScope.Core;

/// <summary>
/// État d'orientation de l'image avec convention d'application :
/// <b>1. Rotation horaire (0/90/180/270°)</b> autour de l'origine, puis <b>2. Flip Horizontal / Vertical</b>,
/// suivis du recalage dans la boîte englobante <c>[0..OrientedWidth] × [0..OrientedHeight]</c>.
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
    /// Projette une coordonnée capteur continue <c>(u, v)</c> dans <c>[0..sensorWidth] × [0..sensorHeight]</c>
    /// vers le repère de l'image orientée <c>[0..OrientedWidth] × [0..OrientedHeight]</c>,
    /// en cohérence exacte avec <c>LayoutTransform</c> et <c>TransformedBitmap</c> (Rotation horaire puis Flip H/V).
    /// </summary>
    public (double X, double Y) SensorToOriented(double u, double v, int sensorWidth, int sensorHeight)
    {
        ValidateSensorDimensions(sensorWidth, sensorHeight);

        (double xRot, double yRot) = RotationDegrees switch
        {
            90 => (sensorHeight - v, u),
            180 => (sensorWidth - u, sensorHeight - v),
            270 => (v, sensorWidth - u),
            _ => (u, v)
        };

        (int orientedW, int orientedH) = GetOrientedSize(sensorWidth, sensorHeight);
        double x = FlipHorizontal ? orientedW - xRot : xRot;
        double y = FlipVertical ? orientedH - yRot : yRot;
        return (x, y);
    }

    /// <summary>
    /// Surcharge typée de <see cref="SensorToOriented(double, double, int, int)"/> pour <see cref="SensorPoint"/>.
    /// </summary>
    public (double X, double Y) SensorToOriented(SensorPoint point, int sensorWidth, int sensorHeight) =>
        SensorToOriented(point.U, point.V, sensorWidth, sensorHeight);

    /// <summary>
    /// Transformation réciproque exacte de <see cref="SensorToOriented(double, double, int, int)"/> :
    /// convertit un point <c>(x, y)</c> de l'image orientée <c>[0..OrientedWidth] × [0..OrientedHeight]</c>
    /// vers la coordonnée capteur native <see cref="SensorPoint"/> dans <c>[0..sensorWidth] × [0..sensorHeight]</c>.
    /// </summary>
    public SensorPoint OrientedToSensor(double x, double y, int sensorWidth, int sensorHeight)
    {
        ValidateSensorDimensions(sensorWidth, sensorHeight);

        (int orientedW, int orientedH) = GetOrientedSize(sensorWidth, sensorHeight);
        double xRot = FlipHorizontal ? orientedW - x : x;
        double yRot = FlipVertical ? orientedH - y : y;

        return RotationDegrees switch
        {
            90 => new SensorPoint(yRot, sensorHeight - xRot),
            180 => new SensorPoint(sensorWidth - xRot, sensorHeight - yRot),
            270 => new SensorPoint(sensorWidth - yRot, xRot),
            _ => new SensorPoint(xRot, yRot)
        };
    }

    /// <summary>
    /// Transforme un vecteur directionnel 2D dans le repère écran (X vers la droite, Y vers le bas) selon l'ordre
    /// Rotation horaire d'abord, puis Flip H/V ensuite (autour de (0, 0), sans translation de boîte englobante).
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

    private static void ValidateSensorDimensions(int sensorWidth, int sensorHeight)
    {
        if (sensorWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sensorWidth), "Sensor width must be positive.");
        }

        if (sensorHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sensorHeight), "Sensor height must be positive.");
        }
    }
}
