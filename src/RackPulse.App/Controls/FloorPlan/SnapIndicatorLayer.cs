using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// ORC-237 · Indicador del punto acoplado a la rejilla: cruz fina + anillo sutil (<c>palette.Accent</c>) de tamaño
/// constante en pantalla. Lo muestran las capas de dibujo, edición de vértices y redimensionado mientras el ajuste está
/// activo (vía <see cref="FloorPlanCanvas.ReportSnapPoint"/>); se oculta con <c>Alt</c> o sin interacción. Nunca consume
/// eventos de puntero.
/// </summary>
public sealed partial class SnapIndicatorLayer : FloorPlanLayer
{
    private const double CrossHalfPx = 6.0;
    private const double RingRadiusPx = 5.0;

    private readonly Line _h = new() { IsHitTestVisible = false };
    private readonly Line _v = new() { IsHitTestVisible = false };
    private readonly Ellipse _ring = new() { IsHitTestVisible = false };
    private PortBrushPalette? _palette;
    private double _zoom = 1.0;

    public SnapIndicatorLayer()
    {
        IsHitTestVisible = false;
        Children.Add(_ring);
        Children.Add(_h);
        Children.Add(_v);
        Loaded += (_, _) => ApplyTheme();
        Hide();
    }

    /// <summary>Zoom del visor (la cruz y el anillo mantienen tamaño constante en pantalla).</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1.0;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                if (IsIndicatorVisible)
                {
                    Render(LastPoint);
                }
            }
        }
    }

    /// <summary>El indicador está visible.</summary>
    public bool IsIndicatorVisible { get; private set; }

    /// <summary>Último punto acoplado mostrado.</summary>
    public PlanPoint LastPoint { get; private set; }

    /// <summary>Muestra el indicador en <paramref name="p"/>.</summary>
    /// <param name="p">Punto acoplado (px de mundo).</param>
    public void Show(PlanPoint p)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
        {
            Hide();
            return;
        }

        LastPoint = p;
        IsIndicatorVisible = true;
        Render(p);
    }

    /// <summary>Oculta el indicador.</summary>
    public void Hide()
    {
        IsIndicatorVisible = false;
        _h.Visibility = Visibility.Collapsed;
        _v.Visibility = Visibility.Collapsed;
        _ring.Visibility = Visibility.Collapsed;
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan) => Hide();

    /// <inheritdoc />
    public override void OnThemeChanged() => ApplyTheme();

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void ApplyTheme()
    {
        _palette = PortBrushPalette.Resolve(this);
        _h.Stroke = _palette.Accent;
        _v.Stroke = _palette.Accent;
        _ring.Stroke = _palette.Accent;
        _ring.Fill = RoomDrawingLayer.Translucent(_palette.Accent, 0.12);
        if (IsIndicatorVisible)
        {
            Render(LastPoint);
        }
    }

    private void Render(PlanPoint p)
    {
        var palette = Palette;
        var z = _zoom;
        var half = CrossHalfPx / z;
        var r = RingRadiusPx / z;
        _h.Stroke ??= palette.Accent;
        _v.Stroke ??= palette.Accent;
        _ring.Stroke ??= palette.Accent;
        _h.StrokeThickness = 1.25 / z;
        _v.StrokeThickness = 1.25 / z;
        _ring.StrokeThickness = 1.25 / z;
        _h.X1 = p.X - half;
        _h.X2 = p.X + half;
        _h.Y1 = p.Y;
        _h.Y2 = p.Y;
        _v.X1 = p.X;
        _v.X2 = p.X;
        _v.Y1 = p.Y - half;
        _v.Y2 = p.Y + half;
        _ring.Width = r * 2;
        _ring.Height = r * 2;
        _ring.Opacity = 0.85;
        SetLeft(_ring, p.X - r);
        SetTop(_ring, p.Y - r);
        _h.Visibility = Visibility.Visible;
        _v.Visibility = Visibility.Visible;
        _ring.Visibility = Visibility.Visible;
    }
}
