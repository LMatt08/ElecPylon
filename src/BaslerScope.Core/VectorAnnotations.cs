namespace BaslerScope.Core;

/// <summary>
/// Coordonnée 2D continue dans le repère natif du capteur <c>[0..SensorWidth] × [0..SensorHeight]</c>,
/// indépendante du zoom, du déplacement (pan) et de l'orientation d'affichage (Flip / Rotation).
/// </summary>
/// <remarks>
/// <para><b>Convention géométrique demi-pixel :</b></para>
/// <list type="bullet">
///   <item><c>(0.0, 0.0)</c> désigne le coin extérieur haut-gauche du pixel <c>(0, 0)</c>.</item>
///   <item><c>(col + 0.5, row + 0.5)</c> désigne le centre optique exact du pixel <c>(col, row)</c> (voir <see cref="FromPixelCenter"/>).</item>
///   <item><c>(SensorWidth / 2.0, SensorHeight / 2.0)</c> désigne le centre géométrique exact de la matrice capteur.</item>
///   <item><c>(SensorWidth, SensorHeight)</c> désigne le coin extérieur bas-droit du pixel <c>(SensorWidth - 1, SensorHeight - 1)</c>.</item>
/// </list>
/// </remarks>
public readonly record struct SensorPoint(double U, double V)
{
    /// <summary>
    /// Retourne la coordonnée capteur correspondant au centre optique du pixel discret <c>(col, row)</c>.
    /// </summary>
    public static SensorPoint FromPixelCenter(int col, int row) => new(col + 0.5, row + 0.5);

    /// <summary>
    /// Retourne le centre géométrique exact d'un capteur de dimensions <paramref name="sensorWidth"/> × <paramref name="sensorHeight"/>.
    /// </summary>
    public static SensorPoint SensorCenter(int sensorWidth, int sensorHeight) =>
        new(sensorWidth * 0.5, sensorHeight * 0.5);
}

/// <summary>
/// Palette sémantique d'annotations vectorielles (indépendante de WPF).
/// </summary>
public enum AnnotationColorKind
{
    Cyan,
    Yellow,
    Green,
    Magenta,
    Orange
}

/// <summary>
/// Annotation géométrique vectorielle exprimée exclusivement en coordonnées capteur natives (<see cref="SensorPoint"/>).
/// </summary>
public abstract record VectorAnnotation(
    Guid Id,
    string? Label,
    AnnotationColorKind Color);

/// <summary>
/// Segment entre deux points capteur (mesure de distance, pas de broches, trait de réticule).
/// </summary>
public sealed record SegmentAnnotation(
    Guid Id,
    SensorPoint Start,
    SensorPoint End,
    string? Label = null,
    AnnotationColorKind Color = AnnotationColorKind.Cyan,
    bool ShowEndTicks = true) : VectorAnnotation(Id, Label, Color);

/// <summary>
/// Cercle en coordonnées capteur (diamètre de pastille, via, trou métallisé ou cible de réticule).
/// </summary>
public sealed record CircleAnnotation(
    Guid Id,
    SensorPoint Center,
    double RadiusSensorPx,
    string? Label = null,
    AnnotationColorKind Color = AnnotationColorKind.Yellow) : VectorAnnotation(Id, Label, Color);

/// <summary>
/// Polygone ou polyligne en coordonnées capteur (contour de boîtier CMS aligné ou incliné, zone de sérigraphie).
/// </summary>
public sealed record PolygonAnnotation(
    Guid Id,
    IReadOnlyList<SensorPoint> Vertices,
    bool IsClosed = true,
    string? Label = null,
    AnnotationColorKind Color = AnnotationColorKind.Green) : VectorAnnotation(Id, Label, Color);

/// <summary>
/// Repère ponctuel (croix à taille écran constante autour d'un point capteur).
/// </summary>
public sealed record CrosshairAnnotation(
    Guid Id,
    SensorPoint Position,
    double GapRadiusScreenPx = 5.0,
    string? Label = null,
    AnnotationColorKind Color = AnnotationColorKind.Cyan) : VectorAnnotation(Id, Label, Color);

/// <summary>
/// Générateur du réticule optique central en coordonnées capteur natives.
/// </summary>
public static class ReticleAnnotationBuilder
{
    private static readonly Guid LeftAxisId = new("10000000-0000-0000-0000-000000000001");
    private static readonly Guid RightAxisId = new("10000000-0000-0000-0000-000000000002");
    private static readonly Guid TopAxisId = new("10000000-0000-0000-0000-000000000003");
    private static readonly Guid BottomAxisId = new("10000000-0000-0000-0000-000000000004");
    private static readonly Guid InnerRingId = new("10000000-0000-0000-0000-000000000005");
    private static readonly Guid OuterRingId = new("10000000-0000-0000-0000-000000000006");

    /// <summary>
    /// Construit un réticule central dégagé au centre (pour ne pas masquer la pastille visée) avec deux cercles cibles.
    /// </summary>
    public static IReadOnlyList<VectorAnnotation> BuildCenterReticle(int sensorWidth, int sensorHeight)
    {
        if (sensorWidth <= 0 || sensorHeight <= 0)
        {
            return [];
        }

        SensorPoint center = SensorPoint.SensorCenter(sensorWidth, sensorHeight);
        double minDim = Math.Min(sensorWidth, sensorHeight);
        double centerGap = Math.Max(6.0, minDim * 0.015);
        double innerRadius = Math.Max(12.0, minDim * 0.05);
        double outerRadius = Math.Max(30.0, minDim * 0.15);

        return
        [
            new SegmentAnnotation(
                LeftAxisId,
                new SensorPoint(0.0, center.V),
                new SensorPoint(Math.Max(0.0, center.U - centerGap), center.V),
                Color: AnnotationColorKind.Cyan,
                ShowEndTicks: false),
            new SegmentAnnotation(
                RightAxisId,
                new SensorPoint(Math.Min(sensorWidth, center.U + centerGap), center.V),
                new SensorPoint(sensorWidth, center.V),
                Color: AnnotationColorKind.Cyan,
                ShowEndTicks: false),
            new SegmentAnnotation(
                TopAxisId,
                new SensorPoint(center.U, 0.0),
                new SensorPoint(center.U, Math.Max(0.0, center.V - centerGap)),
                Color: AnnotationColorKind.Cyan,
                ShowEndTicks: false),
            new SegmentAnnotation(
                BottomAxisId,
                new SensorPoint(center.U, Math.Min(sensorHeight, center.V + centerGap)),
                new SensorPoint(center.U, sensorHeight),
                Color: AnnotationColorKind.Cyan,
                ShowEndTicks: false),
            new CircleAnnotation(
                InnerRingId,
                center,
                innerRadius,
                Color: AnnotationColorKind.Cyan),
            new CircleAnnotation(
                OuterRingId,
                center,
                outerRadius,
                Color: AnnotationColorKind.Cyan)
        ];
    }
}
