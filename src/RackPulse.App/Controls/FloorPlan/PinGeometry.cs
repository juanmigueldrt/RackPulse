using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Chincheta de mapa de línea fina (diseño <c>design/RackPulse-iconos.figcraft</c>): gota con la cabeza circular
/// arriba y la punta abajo, sin círculo central ni anillo en la punta. El icono del dispositivo va en la cabeza y
/// la punta marca la coordenada real del elemento.
/// </summary>
internal static class PinGeometry
{
    /// <summary>
    /// Ancho único de todas las chinchetas (racks y rosetas del plano, locales del mapa): así todo dispositivo se
    /// ve del mismo tamaño. El mapa dibuja la misma medida (20 × 29) con <c>.rp-marker</c> en <c>Assets/Map/maplibre-host.html</c>.
    /// </summary>
    public const double StandardWidth = 20;

    /// <summary>Lado del icono del dispositivo dentro de la cabeza.</summary>
    public const double IconSize = 10;

    /// <summary>Grosor de línea normal.</summary>
    public const double StrokeNormal = 1.25;

    /// <summary>Grosor de línea de la chincheta resaltada (selección o puntero encima).</summary>
    public const double StrokeEmphasised = 2;

    /// <summary>Relación alto/ancho de la chincheta (rejilla de diseño 20×29).</summary>
    public const double AspectRatio = 29.0 / 20.0;

    /// <summary>Alto de la chincheta para un ancho dado.</summary>
    public static double HeightFor(double width) => width * AspectRatio;

    /// <summary>Distancia de la punta al centro de la cabeza (donde va el icono) para un ancho dado.</summary>
    public static double HeadCenterOffset(double width) => HeightFor(width) - (width / 2);

    /// <summary>Contorno cerrado de la chincheta con el origen en su esquina superior izquierda.</summary>
    public static Geometry Create(double width)
    {
        var s = width / 20.0;
        var figure = new PathFigure { StartPoint = new Point(10 * s, 29 * s), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new BezierSegment
        {
            Point1 = new Point(7 * s, 24 * s),
            Point2 = new Point(0, 16.5 * s),
            Point3 = new Point(0, 10 * s),
        });
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(20 * s, 10 * s),
            Size = new Size(10 * s, 10 * s),
            IsLargeArc = true,
            SweepDirection = SweepDirection.Clockwise,
        });
        figure.Segments.Add(new BezierSegment
        {
            Point1 = new Point(20 * s, 16.5 * s),
            Point2 = new Point(13 * s, 24 * s),
            Point3 = new Point(10 * s, 29 * s),
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}

/// <summary>
/// Chincheta de dispositivo de tamaño estándar: contorno más el icono de <c>Themes/Icons.xaml</c> en la cabeza.
/// La usan todas las capas del plano para que racks y rosetas se vean iguales.
/// </summary>
internal sealed class DevicePin
{
    private DevicePin(Canvas root, Path outline, Path? icon)
    {
        Root = root;
        Outline = outline;
        Icon = icon;
    }

    /// <summary>Ancho de la chincheta.</summary>
    public static double Width => PinGeometry.StandardWidth;

    /// <summary>Alto de la chincheta.</summary>
    public static double Height { get; } = PinGeometry.HeightFor(PinGeometry.StandardWidth);

    /// <summary>Distancia de la punta al centro de la cabeza.</summary>
    public static double HeadOffset { get; } = PinGeometry.HeadCenterOffset(PinGeometry.StandardWidth);

    /// <summary>Contenedor que se añade a la capa.</summary>
    public Canvas Root { get; }

    /// <summary>Contorno de la chincheta.</summary>
    public Path Outline { get; }

    /// <summary>Icono del dispositivo, o nulo si el recurso no existe.</summary>
    public Path? Icon { get; }

    /// <summary>Crea una chincheta con el icono indicado (clave <c>RpIcon*</c>).</summary>
    public static DevicePin Create(string iconKey, Brush fill, Brush stroke, Brush iconBrush)
    {
        var root = new Canvas { Width = Width, Height = Height, IsHitTestVisible = false };
        var outline = new Path
        {
            Data = PinGeometry.Create(Width),
            Fill = fill,
            Stroke = stroke,
            StrokeThickness = PinGeometry.StrokeNormal,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        root.Children.Add(outline);

        var icon = PlanIcons.Create(iconKey, PinGeometry.IconSize, iconBrush);
        if (icon is not null)
        {
            Canvas.SetLeft(icon, (Width - PinGeometry.IconSize) / 2);
            Canvas.SetTop(icon, (Width - PinGeometry.IconSize) / 2);
            root.Children.Add(icon);
        }

        return new DevicePin(root, outline, icon);
    }

    /// <summary>Icono del dispositivo que representa una roseta: el del equipo conectado, o el de roseta si está libre.</summary>
    public static string IconKeyFor(OutletPlacementDto outlet) =>
        outlet.EndpointKind is { } kind ? EndpointKindCatalog.Get(kind).IconKey : "RpIconWallOutlet";

    /// <summary>Verdadero si el punto cae sobre la chincheta cuya punta está en <paramref name="tip"/>.</summary>
    public static bool Contains(PlanPoint tip, PlanPoint p, double radius, double angleDeg = 0) =>
        DistanceSquared(tip, p, angleDeg) <= radius * radius;

    /// <summary>
    /// Distancia al cuadrado al segmento que va de la punta al centro de la cabeza (girada <paramref name="angleDeg"/>):
    /// acierta tanto quien apunta a la cabeza como a la punta.
    /// </summary>
    public static double DistanceSquared(PlanPoint tip, PlanPoint p, double angleDeg = 0)
    {
        var rad = angleDeg * Math.PI / 180;
        var ux = Math.Sin(rad);
        var uy = -Math.Cos(rad);
        var along = Math.Clamp(((p.X - tip.X) * ux) + ((p.Y - tip.Y) * uy), 0, HeadOffset);
        var dx = tip.X + (along * ux) - p.X;
        var dy = tip.Y + (along * uy) - p.Y;
        return (dx * dx) + (dy * dy);
    }

    /// <summary>
    /// Coloca la chincheta con la punta en <paramref name="tip"/> y la cabeza girada <paramref name="angleDeg"/>
    /// alrededor de la punta (0 = arriba, 90 = derecha). El icono se mantiene derecho.
    /// </summary>
    public void PlaceAt(PlanPoint tip, double angleDeg = 0)
    {
        Canvas.SetLeft(Root, tip.X - (Width / 2));
        Canvas.SetTop(Root, tip.Y - Height);
        var angle = double.IsFinite(angleDeg) ? angleDeg : 0;
        Root.RenderTransform = new RotateTransform { Angle = angle, CenterX = Width / 2, CenterY = Height };
        if (Icon is not null)
        {
            Icon.RenderTransform = new RotateTransform { Angle = -angle, CenterX = PinGeometry.IconSize / 2, CenterY = PinGeometry.IconSize / 2 };
        }
    }

    /// <summary>Pinta el contorno y el icono; <paramref name="emphasised"/> engrosa la línea.</summary>
    public void Paint(Brush stroke, Brush iconBrush, bool emphasised)
    {
        Outline.Stroke = stroke;
        Outline.StrokeThickness = emphasised ? PinGeometry.StrokeEmphasised : PinGeometry.StrokeNormal;
        if (Icon is not null)
        {
            Icon.Fill = iconBrush;
        }
    }
}
