using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Lienzo del plano de planta (ADR-002 §11.3). Apila las <see cref="FloorPlanLayer"/> en orden Z (orden de inserción)
/// y les enruta puntero y teclado de arriba abajo. Las coordenadas locales coinciden con las del plano (1:1).
/// <para>
/// ORC-233 (lienzo infinito): se monta dentro de un <see cref="InfiniteCanvasHost"/>, que aplica zoom/pan, pinta el fondo
/// (<see cref="SurfaceBrush"/>) y la rejilla infinita (<see cref="GridBrush"/>) en todo el viewport y le reenvía el puntero
/// de cualquier punto (<see cref="RouteHostPointer"/>), con coordenadas de mundo arbitrarias (negativas o más allá del
/// plano). Este lienzo ya no pinta fondo ni rejilla limitados a <c>[0, W] × [0, H]</c>; solo la imagen de fondo
/// (ORC-208) queda anclada en <c>(0, 0, PlanWidthPx, PlanHeightPx)</c>.
/// </para>
/// </summary>
public sealed partial class FloorPlanCanvas : Canvas, IInfiniteCanvasContent
{
    private readonly List<FloorPlanLayer> _layers = new();

    // P1 · ORC-208: plano de fondo subido (imagen o PDF rasterizado), debajo de todas las capas.
    private readonly Image _planImage = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private double _planImageOpacity = DefaultPlanImageOpacity;
    private string? _planImagePath;
    private int _planImageVersion;
    private double _planImageContrast = 1.0;  // ORC-252: 1 = sin procesar (BitmapImage directo).
    private double _shownContrast = 1.0;
    private byte[]? _planBytes;               // ORC-252: bytes del archivo actual (re-procesar sin releer disco).
    private FloorId? _appearanceFloor;

    private Brush? _surfaceBrush;
    private Brush? _gridBrush;
    private IReadOnlyList<PlanPoint>? _extraBoundsPoints;

    /// <summary>Opacidad por defecto del plano de fondo.</summary>
    public const double DefaultPlanImageOpacity = 0.65;

    public FloorPlanCanvas()
    {
        // ORC-233: sin fondo propio (lo pinta el host en todo el viewport). Con Background nulo este Canvas no participa
        // en el hit-testing de su área vacía: el clic llega al host, que lo reenvía por RouteHostPointer.
        Background = null;
        _planImage.Opacity = _planImageOpacity;
        Canvas.SetLeft(_planImage, 0);
        Canvas.SetTop(_planImage, 0);
        Children.Add(_planImage);

        // Sin suscripciones propias a PointerPressed/Moved/Released: el enrutado lo hace el host (evita doble enrutado).
        KeyDown += OnKeyDown;
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += (_, _) => ApplyTheme();
    }

    /// <summary>Plano cargado, o nulo antes de <see cref="Load"/>.</summary>
    public FloorPlanDto? CurrentPlan { get; private set; }

    /// <summary>Opacidad (0..1) del plano de fondo subido.</summary>
    public double PlanImageOpacity
    {
        get => _planImageOpacity;
        set
        {
            _planImageOpacity = Math.Clamp(value, 0, 1);
            _planImage.Opacity = _showPlanImage ? _planImageOpacity : 0;
        }
    }

    private bool _showPlanImage = true;

    /// <summary>ORC-252: muestra u oculta el plano de fondo (menú de capas); no altera la opacidad guardada.</summary>
    public bool PlanImageVisible
    {
        get => _showPlanImage;
        set
        {
            _showPlanImage = value;
            _planImage.Opacity = value ? _planImageOpacity : 0;
        }
    }

    /// <summary>Contraste (0..2, 1 = 100 %) del plano de fondo. Cambiarlo con <see cref="SetPlanImageContrastAsync"/>.</summary>
    public double PlanImageContrast => _planImageContrast;

    /// <summary>Fuente actual del plano de fondo (AutoVerify: BitmapImage con 100 % o WriteableBitmap con contraste).</summary>
    internal Microsoft.UI.Xaml.Media.ImageSource? PlanImageSource => _planImage.Source;

    /// <summary>Indica si hay un plano de fondo cargado y visible.</summary>
    public bool HasPlanImage => _planImage.Visibility == Visibility.Visible && _planImage.Source is not null;

    /// <summary>Se lanza tras intentar cargar el plano de fondo: verdadero si se cargó, falso si faltaba o estaba dañado.</summary>
    public event EventHandler<bool>? PlanImageLoaded;

    private SnapContext _snapContext;

    /// <summary>
    /// ORC-237 · Ajuste a la rejilla vigente; al cambiar se propaga a todas las capas (y a las que se añadan después).
    /// </summary>
    public SnapContext SnapContext
    {
        get => _snapContext;
        set
        {
            _snapContext = value;
            foreach (var layer in _layers)
            {
                layer.SnapContext = value;
            }
        }
    }

    /// <summary>ORC-237 · Las capas informan del punto acoplado; se reenvía a los <see cref="SnapIndicatorLayer"/>.</summary>
    /// <param name="snapped">Punto acoplado, o nulo para ocultar el indicador.</param>
    public void ReportSnapPoint(PlanPoint? snapped)
    {
        foreach (var indicator in _layers.OfType<SnapIndicatorLayer>())
        {
            if (snapped is { } p && _snapContext.EffectiveStep > 0)
            {
                indicator.Show(p);
            }
            else
            {
                indicator.Hide();
            }
        }
    }

    /// <summary>Capas en orden Z (la última está encima).</summary>
    public IReadOnlyList<FloorPlanLayer> Layers => _layers;

    /// <summary>Puntos de mundo adicionales que deben entrar en <see cref="ContentBounds"/> (p. ej. marcadores de puertos).</summary>
    public IReadOnlyList<PlanPoint>? ExtraBoundsPoints
    {
        get => _extraBoundsPoints;
        set
        {
            _extraBoundsPoints = value;
            RaiseContentChanged();
        }
    }

    /// <inheritdoc />
    public CanvasRect ContentBounds => PlanWorldBounds.Compute(CurrentPlan, ExtraBoundsPoints);

    /// <inheritdoc />
    public double GridBaseStepWorld => InfiniteGridMath.BaseStepFor(CurrentPlan?.PxPerMeter ?? 0);

    /// <inheritdoc />
    public Brush? SurfaceBrush => _surfaceBrush;

    /// <inheritdoc />
    public Brush? GridBrush => _gridBrush;

    /// <inheritdoc />
    public event EventHandler? ContentChanged;

    /// <summary>
    /// Fija el tamaño de layout al del plano (no es un límite de mundo: un Canvas no recorta a sus hijos) y notifica a
    /// todas las capas.
    /// </summary>
    public void Load(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        CurrentPlan = plan;
        Width = SafeSize(plan.PlanWidthPx);
        Height = SafeSize(plan.PlanHeightPx);

        // ORC-252: opacidad y contraste persistidos; al recargar la misma planta se conserva lo que se ve (ya guardado).
        if (_appearanceFloor != plan.FloorId)
        {
            _appearanceFloor = plan.FloorId;
            PlanImageOpacity = plan.PlanOpacity ?? DefaultPlanImageOpacity;
            _planImageContrast = Math.Clamp(plan.PlanContrast ?? 1.0, 0, 2);
        }

        ApplyTheme();
        _ = LoadPlanImageAsync(plan);

        // ORC-251: copia, una capa puede añadir/quitar capas desde su callback.
        foreach (var layer in _layers.ToArray())
        {
            SizeLayer(layer);
            layer.OnPlanLoaded(plan);
        }

        RaiseContentChanged();
    }

    /// <summary>
    /// Punto de entrada del puntero enrutado por el <see cref="InfiniteCanvasHost"/> (ORC-233). Las coordenadas se
    /// toman con <c>e.GetCurrentPoint(this)</c> y pueden ser negativas o exceder el plano. Se reparte a las capas de
    /// arriba abajo; la primera que lo consume marca <c>e.Handled</c>.
    /// </summary>
    /// <param name="e">Evento original del host.</param>
    /// <param name="kind">Fase del evento.</param>
    public void RouteHostPointer(PointerRoutedEventArgs e, HostPointerKind kind)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Handled)
        {
            return;
        }

        switch (kind)
        {
            case HostPointerKind.Pressed:
                Route(e, static (layer, p, args) => layer.HandlePointerPressed(p, args));
                break;
            case HostPointerKind.Moved:
                Route(e, static (layer, p, args) => layer.HandlePointerMoved(p, args));
                break;
            case HostPointerKind.Released:
                Route(e, static (layer, p, args) => layer.HandlePointerReleased(p, args));
                break;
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
        layer.SnapContext = _snapContext;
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
        var layers = _layers.ToArray();
        for (var i = layers.Length - 1; i >= 0; i--)
        {
            if (layers[i].HandleKeyDown(key))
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

        layer.Width = SafeSize(CurrentPlan.PlanWidthPx);
        layer.Height = SafeSize(CurrentPlan.PlanHeightPx);
    }

    /// <summary>
    /// Un ancho o alto negativo o no finito (plano importado con datos dañados) hace que WinUI lance E_INVALIDARG
    /// al asignarlo: se sustituye por 0, que para un Canvas no recorta nada.
    /// </summary>
    private static double SafeSize(double value) => double.IsFinite(value) && value > 0 ? value : 0;

    /// <summary>
    /// Carga la imagen de fondo sin bloquear el archivo (se lee a memoria) y sin lanzar si falta o está dañada.
    /// Se estira de forma uniforme sobre todo el plano, así comparte coordenadas, pan y zoom con las capas.
    /// </summary>
    private async Task LoadPlanImageAsync(FloorPlanDto plan)
    {
        var version = ++_planImageVersion;
        _planImage.Width = SafeSize(plan.PlanWidthPx);
        _planImage.Height = SafeSize(plan.PlanHeightPx);
        var path = plan.PlanImage?.ImagePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            ClearPlanImage();
            PlanImageLoaded?.Invoke(this, false);
            return;
        }

        if (string.Equals(path, _planImagePath, StringComparison.OrdinalIgnoreCase) && _planImage.Source is not null)
        {
            _planImage.Visibility = Visibility.Visible;
            if (_shownContrast != _planImageContrast && _planBytes is { } cachedBytes)
            {
                await ShowPlanImageAsync(path, cachedBytes, version).ConfigureAwait(true);
            }

            PlanImageLoaded?.Invoke(this, true);
            return;
        }

        var loaded = false;
        try
        {
            if (File.Exists(path))
            {
                var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
                if (version != _planImageVersion)
                {
                    return;
                }

                _planBytes = bytes;
                _contrastCache.Clear(); // el archivo se releyó: los procesados anteriores pueden ser de otra imagen.
                _contrastCacheOrder.Clear();
                loaded = await ShowPlanImageAsync(path, bytes, version).ConfigureAwait(true);
                if (version != _planImageVersion)
                {
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanCanvas: no se pudo cargar el plano de fondo «{path}»: {ex.Message}");
        }

        if (!loaded && version == _planImageVersion)
        {
            ClearPlanImage();
        }

        if (version == _planImageVersion)
        {
            PlanImageLoaded?.Invoke(this, loaded);
        }
    }

    private void ClearPlanImage()
    {
        _planImage.Source = null;
        _planImage.Visibility = Visibility.Collapsed;
        _planImagePath = null;
        _planBytes = null;
    }

    /// <summary>
    /// Resuelve los pinceles de fondo y rejilla con los tokens del tema real (sin hex). No pinta el rectángulo
    /// <c>[0, W] × [0, H]</c>: el host los aplica a todo el viewport al recibir <see cref="ContentChanged"/>.
    /// </summary>
    private void ApplyTheme()
    {
        var palette = PortBrushPalette.Resolve(this);
        Background = null;
        _surfaceBrush = palette.Surface;
        _gridBrush = palette.Border;
        RaiseContentChanged();
    }

    private void RaiseContentChanged() => ContentChanged?.Invoke(this, EventArgs.Empty);

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyTheme();
        foreach (var layer in _layers.ToArray())
        {
            layer.OnThemeChanged();
        }
    }

    private void Route(PointerRoutedEventArgs e, Func<FloorPlanLayer, PlanPoint, PointerRoutedEventArgs, bool> handler)
    {
        if (_layers.Count == 0)
        {
            return;
        }

        var p = ToPlan(e.GetCurrentPoint(this).Position);
        var layers = _layers.ToArray();
        for (var i = layers.Length - 1; i >= 0; i--)
        {
            if (handler(layers[i], p, e))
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
