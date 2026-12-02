using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Capa de rosetas del plano (ORC-186 · D02/L02). Cada <see cref="OutletPlacementDto"/> se pinta como una chincheta
/// estándar con el icono de su dispositivo (el equipo conectado, o la roseta si está libre) y el código
/// (<c>R-101</c>) en <c>RpMonoFontFamily</c>: <c>RpLinkUpBrush</c> si tiene equipo conectado, <c>RpPortFreeBrush</c>
/// si está libre. El giro de cada chincheta y la posición de su etiqueta los decide <see cref="PlanPinLayout"/> para
/// que las vecinas no se pisen. Sin manejadores por roseta: el lienzo enruta el puntero y la capa hace la prueba de
/// impacto por distancia.
/// </summary>
public sealed partial class OutletLayer : FloorPlanLayer
{
    /// <summary>Radio sensible alrededor de la chincheta (media anchura estándar).</summary>
    private const double HitRadius = PinGeometry.StandardWidth / 2;

    private readonly List<OutletVisual> _outlets = new();
    private PortBrushPalette? _palette;
    private OutletId? _hovered;
    private OutletId? _selected;

    /// <summary>Clic sobre una roseta.</summary>
    public event EventHandler<OutletPlacementDto>? OutletClicked;

    /// <summary>Muestra el código junto a cada roseta.</summary>
    public bool ShowLabels { get; set; } = true;

    /// <summary>Rosetas pintadas.</summary>
    public IReadOnlyList<OutletPlacementDto> Outlets => _outlets.Select(o => o.Outlet).ToList();

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Children.Clear();
        _outlets.Clear();
        _hovered = null;
        var palette = _palette = PortBrushPalette.Resolve(this);

        foreach (var outlet in plan.Outlets)
        {
            // Chincheta estándar: el icono del dispositivo va en la cabeza y la punta toca la posición.
            var placement = PlanPinLayout.For(plan, outlet);
            var pin = DevicePin.Create(DevicePin.IconKeyFor(outlet), palette.Elevated, palette.PortFree, palette.PortFree);
            pin.PlaceAt(outlet.Position, placement.AngleDeg);

            var label = new TextBlock
            {
                Text = outlet.Code,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                IsHitTestVisible = false,
            };

            Children.Add(pin.Root);
            Children.Add(label);
            _outlets.Add(new OutletVisual(outlet, pin, label, placement));
        }

        ApplyBrushes();

        // Centra cada código en el hueco que le da el encuadre una vez medido (sin layout por roseta en el hover).
        foreach (var o in _outlets)
        {
            var box = o.Placement.Label ?? PlanPinLayout.FallbackLabel(o.Outlet, o.Placement.AngleDeg);
            o.Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SetLeft(o.Label, box.CenterX - (o.Label.DesiredSize.Width / 2));
            SetTop(o.Label, box.Y);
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
            // Zona sensible: toda la chincheta, de la punta (la posición) a la cabeza, con su giro.
            var d = DevicePin.DistanceSquared(o.Outlet.Position, p, o.Placement.AngleDeg);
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

            o.Pin.Outline.Fill = palette.Elevated;
            o.Pin.Paint(emphasised ? palette.Accent : state, state, emphasised);
            o.Label.Foreground = emphasised ? palette.Accent : palette.TextPrimary;
            o.Label.FontFamily = palette.MonoFont;

            // Una etiqueta que el encuadre oculta por falta de sitio se muestra al señalar o seleccionar su roseta.
            var visible = ShowLabels && (o.Placement.Label is not null || emphasised);
            o.Label.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private sealed record OutletVisual(OutletPlacementDto Outlet, DevicePin Pin, TextBlock Label, PinPlacement Placement);
}
