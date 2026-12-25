using System.Globalization;
using System.Windows;
using System.Windows.Media;
using BaslerScope.Core;

namespace BaslerScope.App;

/// <summary>
/// Calque vectoriel léger superposé en coordonnées écran 1:1 au-dessus de l'image caméra.
/// Garantit une épaisseur de trait et une taille de texte constantes quel que soit le zoom,
/// et partage exactement le même moteur de projection pour la rastérisation haute résolution à l'export.
/// </summary>
public sealed class AnnotationOverlayLayer : FrameworkElement
{
    private const double BaseStrokeThickness = 1.4;
    private const double BaseHaloThickness = 2.8;
    private const double BaseTickHalfLength = 5.0;
    private const double BaseCrosshairArmLength = 14.0;
    private const double BaseFontSize = 12.0;

    private static readonly Typeface LabelTypeface = new(
        new FontFamily("Consolas"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    private static readonly SolidColorBrush HaloStrokeBrush = CreateFrozenBrush(0xB8, 0x00, 0x00, 0x00);
    private static readonly SolidColorBrush LabelBackgroundBrush = CreateFrozenBrush(0xD8, 0x12, 0x12, 0x14);
    private static readonly SolidColorBrush CyanBrush = CreateFrozenBrush(0xFF, 0x22, 0xD3, 0xEE);
    private static readonly SolidColorBrush YellowBrush = CreateFrozenBrush(0xFF, 0xFA, 0xCC, 0x15);
    private static readonly SolidColorBrush GreenBrush = CreateFrozenBrush(0xFF, 0x4A, 0xDE, 0x80);
    private static readonly SolidColorBrush MagentaBrush = CreateFrozenBrush(0xFF, 0xF4, 0x72, 0xB6);
    private static readonly SolidColorBrush OrangeBrush = CreateFrozenBrush(0xFF, 0xFB, 0x92, 0x3C);

    // Crayons pré-gelés pour le rendu écran nominal (visualScale == 1.0 : zéro allocation lors du zoom/pan).
    private static readonly Pen ScreenHaloPen = CreateFrozenPen(HaloStrokeBrush, BaseHaloThickness);
    private static readonly Pen ScreenCyanPen = CreateFrozenPen(CyanBrush, BaseStrokeThickness);
    private static readonly Pen ScreenYellowPen = CreateFrozenPen(YellowBrush, BaseStrokeThickness);
    private static readonly Pen ScreenGreenPen = CreateFrozenPen(GreenBrush, BaseStrokeThickness);
    private static readonly Pen ScreenMagentaPen = CreateFrozenPen(MagentaBrush, BaseStrokeThickness);
    private static readonly Pen ScreenOrangePen = CreateFrozenPen(OrangeBrush, BaseStrokeThickness);

    private IReadOnlyList<VectorAnnotation> _annotations = [];
    private ImageOrientation _orientation;
    private int _sensorWidth;
    private int _sensorHeight;
    private double _zoom = 1.0;
    private double _panX;
    private double _panY;

    public AnnotationOverlayLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public void UpdateView(
        IReadOnlyList<VectorAnnotation> annotations,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double zoom,
        double panX,
        double panY)
    {
        _annotations = annotations ?? [];
        _orientation = orientation;
        _sensorWidth = sensorWidth;
        _sensorHeight = sensorHeight;
        _zoom = zoom;
        _panX = panX;
        _panY = panY;

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (_annotations.Count == 0 || _sensorWidth <= 0 || _sensorHeight <= 0 || _zoom <= 0.0)
        {
            return;
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DrawAnnotations(
            drawingContext,
            _annotations,
            _orientation,
            _sensorWidth,
            _sensorHeight,
            scale: _zoom,
            offsetX: _panX,
            offsetY: _panY,
            visualScale: 1.0,
            pixelsPerDip: pixelsPerDip);
    }

    /// <summary>
    /// Projette et dessine les annotations capteur vers un <see cref="DrawingContext"/> cible
    /// (utilisé à la fois pour l'affichage écran à épaisseur constante et pour l'export <c>RenderTargetBitmap</c> à 96 DPI).
    /// </summary>
    public static void DrawAnnotations(
        DrawingContext dc,
        IReadOnlyList<VectorAnnotation> annotations,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double scale,
        double offsetX,
        double offsetY,
        double visualScale,
        double pixelsPerDip)
    {
        if (annotations.Count == 0 || sensorWidth <= 0 || sensorHeight <= 0 || scale <= 0.0)
        {
            return;
        }

        double effectiveVisualScale = Math.Max(0.5, visualScale);
        Pen haloPen = Math.Abs(effectiveVisualScale - 1.0) < 1e-3
            ? ScreenHaloPen
            : CreateFrozenPen(HaloStrokeBrush, BaseHaloThickness * effectiveVisualScale);

        for (int i = 0; i < annotations.Count; i++)
        {
            VectorAnnotation annotation = annotations[i];
            SolidColorBrush colorBrush = GetColorBrush(annotation.Color);
            Pen mainPen = GetMainPen(annotation.Color, colorBrush, effectiveVisualScale);

            switch (annotation)
            {
                case SegmentAnnotation segment:
                    DrawSegment(dc, segment, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY, effectiveVisualScale, pixelsPerDip, haloPen, mainPen, colorBrush);
                    break;

                case CircleAnnotation circle:
                    DrawCircle(dc, circle, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY, effectiveVisualScale, pixelsPerDip, haloPen, mainPen, colorBrush);
                    break;

                case PolygonAnnotation polygon:
                    DrawPolygon(dc, polygon, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY, effectiveVisualScale, pixelsPerDip, haloPen, mainPen, colorBrush);
                    break;

                case CrosshairAnnotation crosshair:
                    DrawCrosshair(dc, crosshair, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY, effectiveVisualScale, pixelsPerDip, haloPen, mainPen, colorBrush);
                    break;
            }
        }
    }

    private static Point ProjectPoint(
        SensorPoint point,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double scale,
        double offsetX,
        double offsetY)
    {
        (double ox, double oy) = orientation.SensorToOriented(point, sensorWidth, sensorHeight);
        return new Point((ox * scale) + offsetX, (oy * scale) + offsetY);
    }

    private static void DrawSegment(
        DrawingContext dc,
        SegmentAnnotation segment,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double scale,
        double offsetX,
        double offsetY,
        double visualScale,
        double pixelsPerDip,
        Pen haloPen,
        Pen mainPen,
        SolidColorBrush colorBrush)
    {
        Point p1 = ProjectPoint(segment.Start, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY);
        Point p2 = ProjectPoint(segment.End, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY);

        dc.DrawLine(haloPen, p1, p2);

        Point tick1A = default;
        Point tick1B = default;
        Point tick2A = default;
        Point tick2B = default;
        bool hasTicks = false;

        if (segment.ShowEndTicks)
        {
            Vector dir = p2 - p1;
            double len = dir.Length;
            if (len > 1e-3)
            {
                Vector normal = new(-dir.Y / len, dir.X / len);
                Vector halfTick = normal * (BaseTickHalfLength * visualScale);
                tick1A = p1 - halfTick;
                tick1B = p1 + halfTick;
                tick2A = p2 - halfTick;
                tick2B = p2 + halfTick;
                hasTicks = true;

                dc.DrawLine(haloPen, tick1A, tick1B);
                dc.DrawLine(haloPen, tick2A, tick2B);
            }
        }

        dc.DrawLine(mainPen, p1, p2);
        if (hasTicks)
        {
            dc.DrawLine(mainPen, tick1A, tick1B);
            dc.DrawLine(mainPen, tick2A, tick2B);
        }

        if (!string.IsNullOrWhiteSpace(segment.Label))
        {
            Point mid = new(((p1.X + p2.X) * 0.5) + (6.0 * visualScale), ((p1.Y + p2.Y) * 0.5) - (18.0 * visualScale));
            DrawLabelBadge(dc, segment.Label, mid, visualScale, pixelsPerDip, colorBrush);
        }
    }

    private static void DrawCircle(
        DrawingContext dc,
        CircleAnnotation circle,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double scale,
        double offsetX,
        double offsetY,
        double visualScale,
        double pixelsPerDip,
        Pen haloPen,
        Pen mainPen,
        SolidColorBrush colorBrush)
    {
        if (circle.RadiusSensorPx <= 0.0)
        {
            return;
        }

        Point center = ProjectPoint(circle.Center, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY);
        double radius = circle.RadiusSensorPx * scale;

        dc.DrawEllipse(null, haloPen, center, radius, radius);
        dc.DrawEllipse(null, mainPen, center, radius, radius);

        if (!string.IsNullOrWhiteSpace(circle.Label))
        {
            Point labelOrigin = new(center.X + (radius * 0.72) + (4.0 * visualScale), center.Y - (radius * 0.72) - (16.0 * visualScale));
            DrawLabelBadge(dc, circle.Label, labelOrigin, visualScale, pixelsPerDip, colorBrush);
        }
    }

    private static void DrawPolygon(
        DrawingContext dc,
        PolygonAnnotation polygon,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double scale,
        double offsetX,
        double offsetY,
        double visualScale,
        double pixelsPerDip,
        Pen haloPen,
        Pen mainPen,
        SolidColorBrush colorBrush)
    {
        IReadOnlyList<SensorPoint> vertices = polygon.Vertices;
        if (vertices is null || vertices.Count < 2)
        {
            return;
        }

        var geometry = new StreamGeometry();
        Point minAnchor = new(double.MaxValue, double.MaxValue);

        using (StreamGeometryContext ctx = geometry.Open())
        {
            Point first = ProjectPoint(vertices[0], orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY);
            minAnchor = first;
            ctx.BeginFigure(first, isFilled: false, isClosed: polygon.IsClosed);

            for (int i = 1; i < vertices.Count; i++)
            {
                Point pt = ProjectPoint(vertices[i], orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY);
                if (pt.Y < minAnchor.Y || (Math.Abs(pt.Y - minAnchor.Y) < 1.0 && pt.X < minAnchor.X))
                {
                    minAnchor = pt;
                }

                ctx.LineTo(pt, isStroked: true, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(null, haloPen, geometry);
        dc.DrawGeometry(null, mainPen, geometry);

        if (!string.IsNullOrWhiteSpace(polygon.Label))
        {
            Point labelOrigin = new(minAnchor.X, minAnchor.Y - (20.0 * visualScale));
            DrawLabelBadge(dc, polygon.Label, labelOrigin, visualScale, pixelsPerDip, colorBrush);
        }
    }

    private static void DrawCrosshair(
        DrawingContext dc,
        CrosshairAnnotation crosshair,
        ImageOrientation orientation,
        int sensorWidth,
        int sensorHeight,
        double scale,
        double offsetX,
        double offsetY,
        double visualScale,
        double pixelsPerDip,
        Pen haloPen,
        Pen mainPen,
        SolidColorBrush colorBrush)
    {
        Point p = ProjectPoint(crosshair.Position, orientation, sensorWidth, sensorHeight, scale, offsetX, offsetY);
        double gap = Math.Max(2.0, crosshair.GapRadiusScreenPx) * visualScale;
        double arm = gap + (BaseCrosshairArmLength * visualScale);

        Point l1 = new(p.X - arm, p.Y);
        Point l2 = new(p.X - gap, p.Y);
        Point r1 = new(p.X + gap, p.Y);
        Point r2 = new(p.X + arm, p.Y);
        Point t1 = new(p.X, p.Y - arm);
        Point t2 = new(p.X, p.Y - gap);
        Point b1 = new(p.X, p.Y + gap);
        Point b2 = new(p.X, p.Y + arm);

        dc.DrawLine(haloPen, l1, l2);
        dc.DrawLine(haloPen, r1, r2);
        dc.DrawLine(haloPen, t1, t2);
        dc.DrawLine(haloPen, b1, b2);

        dc.DrawLine(mainPen, l1, l2);
        dc.DrawLine(mainPen, r1, r2);
        dc.DrawLine(mainPen, t1, t2);
        dc.DrawLine(mainPen, b1, b2);

        if (!string.IsNullOrWhiteSpace(crosshair.Label))
        {
            Point labelOrigin = new(p.X + gap + (4.0 * visualScale), p.Y - gap - (18.0 * visualScale));
            DrawLabelBadge(dc, crosshair.Label, labelOrigin, visualScale, pixelsPerDip, colorBrush);
        }
    }

    private static void DrawLabelBadge(
        DrawingContext dc,
        string text,
        Point origin,
        double visualScale,
        double pixelsPerDip,
        SolidColorBrush foreground)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            BaseFontSize * visualScale,
            foreground,
            Math.Max(1.0, pixelsPerDip));

        double padX = 5.0 * visualScale;
        double padY = 2.0 * visualScale;
        Rect bgRect = new(
            origin.X,
            origin.Y,
            formatted.Width + (padX * 2.0),
            formatted.Height + (padY * 2.0));

        Pen borderPen = CreateFrozenPen(foreground, Math.Max(1.0, 1.0 * visualScale));
        dc.DrawRoundedRectangle(LabelBackgroundBrush, borderPen, bgRect, 3.0 * visualScale, 3.0 * visualScale);
        dc.DrawText(formatted, new Point(origin.X + padX, origin.Y + padY));
    }

    private static SolidColorBrush GetColorBrush(AnnotationColorKind color) =>
        color switch
        {
            AnnotationColorKind.Yellow => YellowBrush,
            AnnotationColorKind.Green => GreenBrush,
            AnnotationColorKind.Magenta => MagentaBrush,
            AnnotationColorKind.Orange => OrangeBrush,
            _ => CyanBrush
        };

    private static Pen GetMainPen(AnnotationColorKind color, SolidColorBrush brush, double visualScale)
    {
        if (Math.Abs(visualScale - 1.0) < 1e-3)
        {
            return color switch
            {
                AnnotationColorKind.Yellow => ScreenYellowPen,
                AnnotationColorKind.Green => ScreenGreenPen,
                AnnotationColorKind.Magenta => ScreenMagentaPen,
                AnnotationColorKind.Orange => ScreenOrangePen,
                _ => ScreenCyanPen
            };
        }

        return CreateFrozenPen(brush, BaseStrokeThickness * visualScale);
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }
}
