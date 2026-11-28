using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Lienzo del plano de planta (ADR-002 §11.3). Pinta fondo y rejilla, apila las
/// <see cref="FloorPlanLayer"/> en orden Z (orden de inserción) y les enruta puntero y teclado
/// de arriba abajo. Las coordenadas locales coinciden con las del plano (1:1): el zoom lo aplica
/// el <c>ScrollViewer</c> contenedor (<c>ZoomMode="Enabled"</c> + <c>ChangeView</c>, igual que el rack §6),
/// nunca un <c>Viewbox</c>.
/// </summary>
public sealed partial class FloorPlanCanvas : Canvas
{
    private const double MinorGridFallbackPx = 20;
    private const int MajorGridEvery = 5;
    private const double MinorGridOpacity = 0.35;
    private const double MajorGridOpacity = 0.7;

    private readonly List<FloorPlanLayer> _layers = new();
    private readonly Path _minorGrid = new() { StrokeThickness = 1, IsHitTestVisible = false };
    private readonly Path _majorGrid = new() { StrokeThickness = 1, IsHitTestVisible = false };

    public FloorPlanCanvas()
    {
        _minorGrid.Opacity = MinorGridOpacity;
        _majorGrid.Opacity = MajorGridOpacity;
        Children.Add(_minorGrid);
        Children.Add(_majorGrid);

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        KeyDown += OnKeyDown;
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += (_, _) => ApplyTheme();
    }

    /// <summary>Plano cargado, o nulo antes de <see cref="Load"/>.</summary>
    public FloorPlanDto? CurrentPlan { get; private set; }

    /// <summary>Capas en orden Z (la última está encima).</summary>
    public IReadOnlyList<FloorPlanLayer> Layers => _layers;

    /// <summary>Fija el tamaño al del plano, redibuja la rejilla y notifica a todas las capas.</summary>
    public void Load(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        CurrentPlan = plan;
        Width = plan.PlanWidthPx;
        Height = plan.PlanHeightPx;

        BuildGrid(plan);
        ApplyTheme();

        foreach (var layer in _layers)
        {
            SizeLayer(layer);
            layer.OnPlanLoaded(plan);
        }
    }

    /// <summary>Añade una capa encima de las existentes (orden de inserción = orden Z).</summary>
    public void AddLayer(FloorPlanLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (ReferenceEquals(layer.Owner, this))
        {
            return;
        }

        layer.Owner?.RemoveLayer(layer);
        layer.Owner = this;
        _layers.Add(layer);
        Children.Add(layer);

        if (CurrentPlan is not null)
        {
            SizeLayer(layer);
            layer.OnPlanLoaded(CurrentPlan);
        }
    }

    public void RemoveLayer(FloorPlanLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (_layers.Remove(layer))
        {
            Children.Remove(layer);
            layer.Owner = null;
        }
    }

    public void ClearLayers()
    {
        foreach (var layer in _layers)
        {
            Children.Remove(layer);
            layer.Owner = null;
        }

        _layers.Clear();
    }

    /// <summary>Convierte un punto local del lienzo a coordenadas del plano.</summary>
    public PlanPoint ToPlan(Point local) => new(local.X, local.Y);

    /// <summary>Convierte un punto del plano a coordenadas locales del lienzo.</summary>
    public Point ToLocal(PlanPoint p) => new(p.X, p.Y);

    /// <summary>
    /// Enruta una tecla a las capas (de arriba abajo). Útil para la página contenedora,
    /// que es quien suele tener el foco. Devuelve <c>true</c> si alguna capa la consumió.
    /// </summary>
    public bool RouteKeyDown(Windows.System.VirtualKey key)
    {
        for (var i = _layers.Count - 1; i >= 0; i--)
        {
            if (_layers[i].HandleKeyDown(key))
            {
                return true;
            }
        }

        return false;
    }

    private void SizeLayer(FloorPlanLayer layer)
    {
        if (CurrentPlan is null)
        {
            return;
        }

        layer.Width = CurrentPlan.PlanWidthPx;
        layer.Height = CurrentPlan.PlanHeightPx;
    }

    private void BuildGrid(FloorPlanDto plan)
    {
        // Rejilla de 1 m si la escala es legible; si no, paso fijo de 20 px.
        var step = plan.PxPerMeter >= 8 ? plan.PxPerMeter : MinorGridFallbackPx;
        var minor = new GeometryGroup();
        var major = new GeometryGroup();

        var index = 0;
        for (var x = 0.0; x <= plan.PlanWidthPx + 0.01; x += step, index++)
        {
            var target = index % MajorGridEvery == 0 ? major : minor;
            target.Children.Add(new LineGeometry { StartPoint = new Point(x, 0), EndPoint = new Point(x, plan.PlanHeightPx) });
        }

        index = 0;
        for (var y = 0.0; y <= plan.PlanHeightPx + 0.01; y += step, index++)
        {
            var target = index % MajorGridEvery == 0 ? major : minor;
            target.Children.Add(new LineGeometry { StartPoint = new Point(0, y), EndPoint = new Point(plan.PlanWidthPx, y) });
        }

        _minorGrid.Data = minor;
        _majorGrid.Data = major;
    }

    /// <summary>Resuelve fondo y rejilla con los tokens del tema real (sin hex).</summary>
    private void ApplyTheme()
    {
        var palette = PortBrushPalette.Resolve(this);
        Background = palette.Surface;
        _minorGrid.Stroke = palette.Border;
        _majorGrid.Stroke = palette.Border;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyTheme();
        foreach (var layer in _layers)
        {
            layer.OnThemeChanged();
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e) =>
        Route(e, static (layer, p, args) => layer.HandlePointerPressed(p, args));

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e) =>
        Route(e, static (layer, p, args) => layer.HandlePointerMoved(p, args));

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) =>
        Route(e, static (layer, p, args) => layer.HandlePointerReleased(p, args));

    private void Route(PointerRoutedEventArgs e, Func<FloorPlanLayer, PlanPoint, PointerRoutedEventArgs, bool> handler)
    {
        if (_layers.Count == 0)
        {
            return;
        }

        var p = ToPlan(e.GetCurrentPoint(this).Position);
        for (var i = _layers.Count - 1; i >= 0; i--)
        {
            if (handler(_layers[i], p, e))
            {
                e.Handled = true;
                return;
            }
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (RouteKeyDown(e.Key))
        {
            e.Handled = true;
        }
    }
}
