using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Capa de rosetas del plano (ORC-186 · D02/L02). Cada <see cref="OutletPlacementDto"/> se pinta como un
/// marcador compacto RJ45 en su <see cref="PlanPoint"/> con el código (<c>R-101</c>) en
/// <c>RpMonoFontFamily</c>: <c>RpLinkUpBrush</c> si tiene equipo conectado, <c>RpPortFreeBrush</c> si está libre.
/// Sin manejadores por roseta: el lienzo enruta el puntero y la capa hace la prueba de impacto por distancia.
/// </summary>
public sealed partial class OutletLayer : FloorPlanLayer
{
    /// <summary>Ancho de la chincheta (y diámetro de su cabeza).</summary>
    public const double MarkerSize = 16;

    /// <summary>Alto de la chincheta: la punta inferior marca la posición de la roseta.</summary>
    public static readonly double MarkerHeight = PinGeometry.HeightFor(MarkerSize);

    /// <summary>Distancia de la punta al centro de la cabeza.</summary>
    private static readonly double HeadOffset = PinGeometry.HeadCenterOffset(MarkerSize);

    private const double HitRadius = 10;

    /// <summary>La boca RJ45 está dibujada en una rejilla de 24: se escala al ancho de la chincheta.</summary>
    private const double JackScale = MarkerSize / 24;
    private const double LabelGap = 2;

    private readonly List<OutletVisual> _outlets = new();
    private PortBrushPalette? _palette;
    private OutletId? _hovered;
    private OutletId? _selected;

    /// <summary>Clic sobre una roseta.</summary>
    public event EventHandler<OutletPlacementDto>? OutletClicked;

    /// <summary>Muestra el código bajo cada roseta.</summary>
    public bool ShowLabels { get; set; } = true;

    /// <summary>Rosetas pintadas.</summary>
    public IReadOnlyList<OutletPlacementDto> Outlets => _outlets.Select(o => o.Outlet).ToList();

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Children.Clear();
        _outlets.Clear();
        _hovered = null;
        _palette = PortBrushPalette.Resolve(this);

        foreach (var outlet in plan.Outlets)
        {
            // Chincheta de línea fina: la boca RJ45 va dentro de la cabeza y la punta toca la posición.
            var ring = new Path
            {
                Data = PinGeometry.Create(MarkerSize),
                StrokeThickness = 1.1,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = true,
            };

            // Boca RJ45 esquemática: cuerpo de 10×8 con la pestaña inferior.
            var jack = new Path
            {
                Data = BuildJackGeometry(),
                StrokeThickness = 1.2 / JackScale,
                RenderTransform = new ScaleTransform { ScaleX = JackScale, ScaleY = JackScale },
                IsHitTestVisible = false,
            };

            var marker = new Canvas { Width = MarkerSize, Height = MarkerHeight, IsHitTestVisible = true };
            marker.Children.Add(ring);
            marker.Children.Add(jack);
            SetLeft(marker, outlet.Position.X - MarkerSize / 2);
            SetTop(marker, outlet.Position.Y - MarkerHeight);

            var label = new TextBlock
            {
                Text = outlet.Code,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false,
                Visibility = ShowLabels ? Visibility.Visible : Visibility.Collapsed,
            };

            Children.Add(marker);
            Children.Add(label);
            var visual = new OutletVisual(outlet, ring, jack, label);
            _outlets.Add(visual);
        }

        ApplyBrushes();

        // Centra cada código bajo su marcador una vez medido (sin layout por roseta en el hover).
        foreach (var o in _outlets)
        {
            o.Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(o.Label, o.Outlet.Position.X - o.Label.DesiredSize.Width / 2);
            SetTop(o.Label, o.Outlet.Position.Y + LabelGap);
        }
    }

    public override void OnThemeChanged()
    {
        _palette = PortBrushPalette.Resolve(this);
        ApplyBrushes();
    }

    /// <summary>Marca una roseta como seleccionada (borde de acento) o la desmarca con <c>null</c>.</summary>
    public void SelectOutlet(OutletId? outletId)
    {
        _selected = outletId;
        ApplyBrushes();
    }

    /// <summary>Roseta bajo el punto del plano, o nulo.</summary>
    public OutletPlacementDto? HitTest(PlanPoint p)
    {
        OutletPlacementDto? best = null;
        var bestDistance = HitRadius * HitRadius;
        foreach (var o in _outlets)
        {
            // Zona sensible: toda la chincheta. Es la distancia al segmento vertical que va de la punta
            // (la posición) al centro de la cabeza, así que acierta tanto quien apunta a la cabeza como a la punta.
            var dx = o.Outlet.Position.X - p.X;
            var along = Math.Clamp(o.Outlet.Position.Y - p.Y, 0, HeadOffset);
            var dy = o.Outlet.Position.Y - along - p.Y;
            var d = dx * dx + dy * dy;
            if (d <= bestDistance)
            {
                bestDistance = d;
                best = o.Outlet;
            }
        }

        return best;
    }

    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        var hit = HitTest(p)?.OutletId;
        if (hit != _hovered)
        {
            _hovered = hit;
            ApplyBrushes();
        }

        return false;
    }

    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (HitTest(p) is not { } outlet)
        {
            return false;
        }

        _selected = outlet.OutletId;
        ApplyBrushes();
        OutletClicked?.Invoke(this, outlet);
        return true;
    }

    private void ApplyBrushes()
    {
        var palette = _palette ??= PortBrushPalette.Resolve(this);
        foreach (var o in _outlets)
        {
            var connected = !string.IsNullOrWhiteSpace(o.Outlet.EndpointName);
            var state = connected ? palette.LinkUp : palette.PortFree;
            var emphasised = o.Outlet.OutletId == _selected || o.Outlet.OutletId == _hovered;

            o.Ring.Fill = palette.Elevated;
            o.Ring.Stroke = emphasised ? palette.Accent : state;
            o.Ring.StrokeThickness = emphasised ? 1.8 : 1.1;
            o.Jack.Stroke = state;
            o.Label.Foreground = emphasised ? palette.Accent : palette.TextPrimary;
            o.Label.FontFamily = palette.MonoFont;
        }
    }

    private static Geometry BuildJackGeometry()
    {
        // Centrado en el marcador de 24×24: cuerpo 10×8 (7..17, 7..15) con pestaña 4×3 abajo.
        var figure = new PathFigure { StartPoint = new Point(7, 7), IsClosed = true, IsFilled = false };
        foreach (var (x, y) in new (double X, double Y)[] { (17, 7), (17, 15), (14, 15), (14, 18), (10, 18), (10, 15), (7, 15) })
        {
            figure.Segments.Add(new LineSegment { Point = new Point(x, y) });
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private sealed record OutletVisual(OutletPlacementDto Outlet, Path Ring, Path Jack, TextBlock Label);
}
