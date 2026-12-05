using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.FloorPlan;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Editor de planos v2 · Visual de una pared en el fondo del plano: un <see cref="Path"/> (recta o arco) con el grosor físico
/// escalado al plano; las acristaladas llevan un segundo trazo interior (doble línea). Cada <see cref="Path"/> tiene su propio
/// <see cref="PathGeometry"/> (WinUI no permite compartir geometrías entre elementos).
/// </summary>
internal sealed class WallVisual
{
    /// <summary>Etiqueta (<c>Tag</c>) con la que AutoVerify reconoce el contenedor de paredes.</summary>
    public const string RootTag = "rp-wall";

    private readonly PortBrushPalette _palette;
    private readonly Path _outer = new() { IsHitTestVisible = false, StrokeStartLineCap = PenLineCap.Flat, StrokeEndLineCap = PenLineCap.Flat, StrokeLineJoin = PenLineJoin.Miter };
    private Path? _inner;
    private FloorPlanWallDto _wall;
    private double _pxPerMeter;

    public WallVisual(FloorPlanWallDto wall, double pxPerMeter, double zoom, PortBrushPalette palette)
    {
        _palette = palette;
        _wall = wall;
        Id = wall.Id;
        Root = new Canvas { IsHitTestVisible = false, Tag = RootTag };
        Root.Children.Add(_outer);
        Update(wall, pxPerMeter, zoom);
    }

    /// <summary>Identificador de la pared.</summary>
    public FloorPlanWallId Id { get; }

    /// <summary>Contenedor de los trazos.</summary>
    public Canvas Root { get; }

    /// <summary>Trazos (1 o 2 si es acristalada).</summary>
    public IEnumerable<Path> Paths => Root.Children.OfType<Path>();

    /// <summary>Pared pintada.</summary>
    public FloorPlanWallDto Wall => _wall;

    /// <summary>Aplica el estado de la pared.</summary>
    /// <param name="wall">Pared.</param>
    /// <param name="pxPerMeter">Escala saneada (&gt; 0).</param>
    /// <param name="zoom">Zoom del visor (mínimo de 1 px de pantalla).</param>
    public void Update(FloorPlanWallDto wall, double pxPerMeter, double zoom)
    {
        _wall = wall;
        _pxPerMeter = pxPerMeter;
        var t = Thickness(wall.ThicknessCm, pxPerMeter, zoom);
        _outer.Data = BuildGeometry(wall);
        _outer.StrokeThickness = t;
        if (wall.Kind == WallKind.Glass)
        {
            _outer.Stroke = _palette.WallGlass;
            if (_inner is null)
            {
                _inner = new Path { IsHitTestVisible = false, StrokeStartLineCap = PenLineCap.Flat, StrokeEndLineCap = PenLineCap.Flat, StrokeLineJoin = PenLineJoin.Miter };
                Root.Children.Add(_inner);
            }

            _inner.Data = BuildGeometry(wall);
            _inner.Stroke = _palette.Surface;
            _inner.StrokeThickness = GlassInnerThickness(t, zoom);
        }
        else
        {
            _outer.Stroke = wall.Kind == WallKind.Light ? _palette.WallLight : _palette.WallSolid;
            if (_inner is not null)
            {
                Root.Children.Remove(_inner);
                _inner = null;
            }
        }
    }

    /// <summary>Reajusta solo el grosor mínimo de pantalla tras un cambio de zoom.</summary>
    /// <param name="zoom">Zoom del visor.</param>
    public void ApplyZoom(double zoom) => Update(_wall, _pxPerMeter, zoom);

    /// <summary>Grosor en px de plano: el físico, con un mínimo de 1 px de pantalla.</summary>
    internal static double Thickness(double thicknessCm, double pxPerMeter, double zoom)
        => Math.Max(WallGeometry.CmToPx(thicknessCm, pxPerMeter), 1.0 / Math.Max(zoom, 1e-6));

    /// <summary>
    /// Grosor del trazo interior de una acristalada (px de plano): deja dos bordes de al menos 1 px de pantalla (o el 25 % del
    /// grosor). Si el hueco interior no llega a 1 px de pantalla, devuelve 0 y la pared se ve como un trazo único.
    /// </summary>
    internal static double GlassInnerThickness(double outerThickness, double zoom)
    {
        var onePx = 1.0 / Math.Max(zoom, 1e-6);
        var inner = outerThickness - (2 * Math.Max(outerThickness * 0.25, onePx));
        return inner >= onePx ? inner : 0;
    }

    /// <summary>
    /// Geometría de la línea central. Un barrido de ≥ 179,9° se parte en dos arcos de 90° por el punto medio (un único
    /// <see cref="ArcSegment"/> de 180° es ambiguo en WinUI). Cada llamada devuelve una instancia nueva.
    /// </summary>
    internal static PathGeometry BuildGeometry(FloorPlanWallDto w) => BuildGeometry(w.P1, w.P2, w.SweepDeg);

    /// <summary>Como <see cref="BuildGeometry(FloorPlanWallDto)"/> con extremos y barrido explícitos.</summary>
    internal static PathGeometry BuildGeometry(PlanPoint p1, PlanPoint p2, double sweepDeg)
    {
        var figure = new PathFigure { StartPoint = new Point(p1.X, p1.Y), IsClosed = false, IsFilled = false };
        var info = WallGeometry.Describe(p1, p2, sweepDeg);
        if (info.IsStraight)
        {
            figure.Segments.Add(new LineSegment { Point = new Point(p2.X, p2.Y) });
        }
        else
        {
            var dir = WallGeometry.IsClockwiseOnScreen(sweepDeg) ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
            var size = new Size(info.Radius, info.Radius);
            if (Math.Abs(sweepDeg) >= 179.9)
            {
                figure.Segments.Add(new ArcSegment { Point = new Point(info.Handle.X, info.Handle.Y), Size = size, SweepDirection = dir, IsLargeArc = false });
                figure.Segments.Add(new ArcSegment { Point = new Point(p2.X, p2.Y), Size = size, SweepDirection = dir, IsLargeArc = false });
            }
            else
            {
                figure.Segments.Add(new ArcSegment { Point = new Point(p2.X, p2.Y), Size = size, SweepDirection = dir, IsLargeArc = false });
            }
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}
