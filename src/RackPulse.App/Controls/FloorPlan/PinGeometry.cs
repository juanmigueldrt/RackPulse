using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Chincheta de mapa de línea fina (diseño <c>design/RackPulse-iconos.figcraft</c>): gota con la cabeza circular
/// arriba y la punta abajo, sin círculo central ni anillo en la punta. El icono del dispositivo va en la cabeza y
/// la punta marca la coordenada real del elemento.
/// </summary>
internal static class PinGeometry
{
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
