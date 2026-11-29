using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace RackPulse.App.Controls.Tooltip;

/// <summary>
/// Gestiona el único <see cref="Popup"/> del rack con su única instancia de <see cref="PortTraceTooltip"/>
/// (ADR-002 §1 y §5, ORC-172). Apertura con 0 ms de retardo y cierre diferido de 80 ms con un solo
/// <see cref="DispatcherQueueTimer"/> para que el tooltip no parpadee al cruzar huecos entre puertos.
/// </summary>
/// <remarks>
/// Tooltip interactivo (GATE-01, M3-06b / ORC-203). El puntero puede entrar en la tarjeta: el cierre
/// diferido solo corre cuando el puntero no está ni sobre el puerto ni sobre el tooltip y este no está
/// anclado.
/// <list type="bullet">
/// <item><see cref="Show(PortTraceDto, Rect)"/>: puntero sobre el puerto; cancela el cierre y quita el anclaje.</item>
/// <item><see cref="RequestHide"/>: el puntero sale del puerto; arranca los 80 ms salvo que esté sobre el tooltip.</item>
/// <item><c>PointerEntered</c> del tooltip: cancela el cierre. <c>PointerExited</c>: arranca los 80 ms salvo
/// que el puntero siga sobre el puerto.</item>
/// <item><see cref="ShowPinned"/> (búsqueda <c>Ctrl+K</c>): no se cierra por tiempo; se cierra con
/// <c>Escape</c>, con un clic fuera, al pasar por otro puerto o tras entrar y salir de la tarjeta.</item>
/// <item><see cref="ForceHide"/>: cierra ya y limpia todo el estado.</item>
/// </list>
/// </remarks>
public sealed class PortTooltipHost : IDisposable
{
    /// <summary>Ancho máximo con el que se mide el tooltip.</summary>
    public const double MaxTooltipWidth = 320;

    /// <summary>Retardo del cierre diferido.</summary>
    public static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(80);

    private readonly FrameworkElement _owner;
    private readonly Popup _popup;
    private readonly PortTraceTooltip _tooltip;
    private readonly DispatcherQueueTimer? _closeTimer;
    private readonly KeyEventHandler _rootKeyDownHandler;
    private readonly PointerEventHandler _rootPointerPressedHandler;
    private Rect _lastAnchorBounds;
    private Rect? _lastBandBounds;
    private bool _disposed;
    private bool _repositionQueued;
    private Size _lastPlacedSize;

    // Estado del puntero (ORC-203).
    private bool _isPointerOverPort;
    private bool _isPointerOverTooltip;
    private bool _isPinned;

    // Raíz de la ventana mientras el tooltip está abierto: Escape y clic fuera.
    private UIElement? _inputRoot;

    /// <summary>Crea el host; <paramref name="owner"/> aporta el <c>XamlRoot</c> y el tema.</summary>
    public PortTooltipHost(FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
        _rootKeyDownHandler = OnRootKeyDown;
        _rootPointerPressedHandler = OnRootPointerPressed;

        // Interactivo: la tarjeta recibe el puntero. Queda fuera de la banda de puertos del equipo, a 12 px del
        // chasis (TooltipPlacement, M3-06c / ORC-204), así que no intercepta el hit-testing de ningún puerto del
        // rack al recorrerlos; la sombra no es hit-testable.
        _tooltip = new PortTraceTooltip
        {
            IsHitTestVisible = true,
            MaxWidth = MaxTooltipWidth,
        };

        _popup = new Popup
        {
            Child = _tooltip,
            IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = true,
            IsHitTestVisible = true,
        };

        var queue = owner.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (queue is not null)
        {
            _closeTimer = queue.CreateTimer();
            _closeTimer.Interval = CloseDelay;
            _closeTimer.IsRepeating = false;
            _closeTimer.Tick += OnCloseTimerTick;
        }

        _owner.ActualThemeChanged += OnOwnerActualThemeChanged;
        _tooltip.SizeChanged += OnTooltipSizeChanged;
        _tooltip.PointerEntered += OnTooltipPointerEntered;
        _tooltip.PointerExited += OnTooltipPointerExited;
        _tooltip.PointerCanceled += OnTooltipPointerExited;
        _tooltip.PointerCaptureLost += OnTooltipPointerCaptureLost;
        _tooltip.WirePortRequested += OnTooltipWirePortRequested;
        _tooltip.FreePortRequested += OnTooltipFreePortRequested;
    }

    /// <summary>
    /// El usuario pulsa <c>Cablear</c>/<c>Editar</c> en el tooltip; el argumento es el <c>Guid</c> del puerto.
    /// El host no cierra el tooltip: lo decide quien atiende el evento.
    /// </summary>
    public event EventHandler<Guid>? WirePortRequested;

    /// <summary>El usuario pulsa <c>Liberar</c> en el tooltip; el argumento es el <c>Guid</c> del puerto.</summary>
    public event EventHandler<Guid>? FreePortRequested;

    /// <summary>Se lanza cuando el tooltip se cierra (fin de los 80 ms o cierre inmediato).</summary>
    public event EventHandler? Closed;

    /// <summary>Indica si el <c>Popup</c> está abierto.</summary>
    public bool IsOpen => _popup.IsOpen;

    /// <summary>El tooltip está anclado (abierto con <see cref="ShowPinned"/>): no se cierra por tiempo.</summary>
    public bool IsPinned => _isPinned;

    /// <summary>Muestra la fila de acciones rápidas de cableado en el tooltip. Por defecto <c>false</c>.</summary>
    public bool ShowQuickActions
    {
        get => _tooltip.ShowQuickActions;
        set => _tooltip.ShowQuickActions = value;
    }

    /// <summary>Muestra (o mueve) el tooltip junto a <paramref name="anchor"/>, el visual del puerto.</summary>
    public void Show(PortTraceDto trace, FrameworkElement anchor) => Show(trace, anchor, null);

    /// <summary>
    /// Muestra (o mueve) el tooltip junto a un puerto. Si <paramref name="localBounds"/> está presente es el
    /// rectángulo del puerto en coordenadas de <paramref name="anchor"/> (Plan B: el ancla es el chasis y el
    /// puerto es una celda de composición) y el ancla completa es la banda del equipo: el tooltip se coloca fuera
    /// de ella, a <see cref="TooltipPlacement.DefaultBandClearance"/> px del chasis, para no tapar puertos vecinos
    /// (M3-06c / ORC-204). Si no, se usa el ancla completa como puerto y el tooltip queda a 8 px de él.
    /// </summary>
    public void Show(PortTraceDto trace, FrameworkElement anchor, Rect? localBounds)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (_disposed || anchor.XamlRoot is null)
        {
            return;
        }

        Rect bounds;
        Rect? band = null;
        try
        {
            // Incluye la escala del zoom del ScrollViewer: coordenadas de ventana.
            var transform = anchor.TransformToVisual(null);
            var full = new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight);
            bounds = transform.TransformBounds(localBounds ?? full);
            if (localBounds is not null)
            {
                band = transform.TransformBounds(full);
            }
        }
        catch (ArgumentException)
        {
            // El ancla ya no está en el árbol visual.
            return;
        }

        Show(trace, bounds, band);
    }

    /// <summary>Muestra (o mueve) el tooltip junto a un rectángulo de puerto en coordenadas de ventana.</summary>
    public void Show(PortTraceDto trace, Rect portBoundsInWindow) => Show(trace, portBoundsInWindow, null);

    /// <summary>
    /// Muestra (o mueve) el tooltip junto a un puerto en coordenadas de ventana. Con
    /// <paramref name="bandBoundsInWindow"/> (el chasis del equipo) el tooltip se coloca fuera de esa banda.
    /// Apertura y recolocación inmediatas (0 ms), también al pasar de un puerto a otro con el tooltip abierto.
    /// </summary>
    public void Show(PortTraceDto trace, Rect portBoundsInWindow, Rect? bandBoundsInWindow)
    {
        ArgumentNullException.ThrowIfNull(trace);
        if (_disposed)
        {
            return;
        }

        CancelClose();

        var root = _owner.XamlRoot;
        if (root is null)
        {
            return;
        }

        // El puntero está sobre el puerto (o sobre otro distinto: mismo Popup, sin cerrar ni parpadear).
        _isPointerOverPort = true;
        _isPinned = false;

        if (!ReferenceEquals(_popup.XamlRoot, root))
        {
            _popup.XamlRoot = root;
        }

        SyncTheme();
        _tooltip.SetTrace(trace);
        _lastAnchorBounds = portBoundsInWindow;
        _lastBandBounds = bandBoundsInWindow;
        Reposition();

        if (!_popup.IsOpen)
        {
            // Un tooltip recién abierto no tiene el puntero encima.
            _isPointerOverTooltip = false;
            _popup.IsOpen = true;
            AttachRootInput(root);
        }
    }

    /// <summary>
    /// Muestra el tooltip anclado junto a un puerto (salto desde la búsqueda <c>Ctrl+K</c>): no hay puntero
    /// sobre el puerto y no se cierra por tiempo. Se desancla al pasar el puntero por un puerto, al entrar y
    /// salir de la tarjeta, con <c>Escape</c>, con un clic fuera o con <see cref="ForceHide"/>.
    /// </summary>
    public void ShowPinned(PortTraceDto trace, FrameworkElement anchor, Rect? localBounds = null)
    {
        Show(trace, anchor, localBounds);
        if (_popup.IsOpen)
        {
            _isPinned = true;
            _isPointerOverPort = false;
        }
    }

    /// <summary>Alias de <see cref="RequestClose"/>.</summary>
    public void RequestHide() => RequestClose();

    /// <summary>
    /// El puntero sale del puerto: arranca el cierre diferido de 80 ms salvo que el puntero ya esté sobre el
    /// tooltip o este esté anclado. Si entra en el tooltip durante esos 80 ms, el cierre se cancela.
    /// </summary>
    public void RequestClose()
    {
        if (_disposed)
        {
            return;
        }

        _isPointerOverPort = false;
        ScheduleCloseIfIdle();
    }

    /// <summary>Cancela un cierre diferido pendiente.</summary>
    public void CancelClose() => _closeTimer?.Stop();

    /// <summary>Alias de <see cref="CloseNow"/>.</summary>
    public void HideNow() => CloseNow();

    /// <summary>Alias de <see cref="CloseNow"/>: cierre inmediato (cambio de rack, desplazamiento, <c>Escape</c>).</summary>
    public void ForceHide() => CloseNow();

    /// <summary>
    /// Cierra el tooltip sin retardo, limpia el estado del puntero y el anclaje, y lanza
    /// <see cref="Closed"/> si estaba abierto.
    /// </summary>
    public void CloseNow()
    {
        CancelClose();
        _isPointerOverPort = false;
        _isPointerOverTooltip = false;
        _isPinned = false;
        DetachRootInput();
        if (!_popup.IsOpen)
        {
            return;
        }

        _popup.IsOpen = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_closeTimer is not null)
        {
            _closeTimer.Stop();
            _closeTimer.Tick -= OnCloseTimerTick;
        }

        _owner.ActualThemeChanged -= OnOwnerActualThemeChanged;
        _tooltip.SizeChanged -= OnTooltipSizeChanged;
        _tooltip.PointerEntered -= OnTooltipPointerEntered;
        _tooltip.PointerExited -= OnTooltipPointerExited;
        _tooltip.PointerCanceled -= OnTooltipPointerExited;
        _tooltip.PointerCaptureLost -= OnTooltipPointerCaptureLost;
        _tooltip.WirePortRequested -= OnTooltipWirePortRequested;
        _tooltip.FreePortRequested -= OnTooltipFreePortRequested;
        DetachRootInput();
        _isPointerOverPort = false;
        _isPointerOverTooltip = false;
        _isPinned = false;
        _popup.IsOpen = false;
        _popup.Child = null;
        _disposed = true;
        Closed = null;
        WirePortRequested = null;
        FreePortRequested = null;
    }

    /// <summary>
    /// Coloca el <c>Popup</c> junto al último ancla. Sin <paramref name="knownSize"/> mide el tooltip (solo
    /// fuera del pase de layout, desde <see cref="Show(PortTraceDto, Rect)"/>); con él, usa ese tamaño.
    /// Solo escribe los offsets si cambian, para no invalidar el layout sin necesidad.
    /// </summary>
    private void Reposition(Size? knownSize = null)
    {
        var root = _owner.XamlRoot;
        if (root is null)
        {
            return;
        }

        Size size;
        if (knownSize is { } known)
        {
            size = known;
        }
        else
        {
            _tooltip.Measure(new Size(MaxTooltipWidth, double.PositiveInfinity));
            size = _tooltip.DesiredSize;
        }

        var offset = _lastBandBounds is { } band
            ? TooltipPlacement.ComputeOffset(_lastAnchorBounds, band, size, root.Size)
            : TooltipPlacement.ComputeOffset(_lastAnchorBounds, size, root.Size);
        if (Math.Abs(_popup.HorizontalOffset - offset.X) > 0.5)
        {
            _popup.HorizontalOffset = offset.X;
        }

        if (Math.Abs(_popup.VerticalOffset - offset.Y) > 0.5)
        {
            _popup.VerticalOffset = offset.Y;
        }

        _lastPlacedSize = size;
    }

    private void SyncTheme()
    {
        var theme = _owner.ActualTheme;
        if (_tooltip.RequestedTheme != theme)
        {
            _tooltip.RequestedTheme = theme;
        }
    }

    // Arranca (o reinicia) los 80 ms solo si nada retiene el tooltip.
    private void ScheduleCloseIfIdle()
    {
        if (_disposed || !_popup.IsOpen || _isPointerOverPort || _isPointerOverTooltip || _isPinned)
        {
            return;
        }

        if (_closeTimer is null)
        {
            CloseNow();
            return;
        }

        _closeTimer.Stop();
        _closeTimer.Start();
    }

    private void OnCloseTimerTick(DispatcherQueueTimer sender, object args)
    {
        // El puntero pudo volver al puerto o entrar en el tooltip justo antes del tick.
        if (_isPointerOverPort || _isPointerOverTooltip || _isPinned)
        {
            return;
        }

        CloseNow();
    }

    private void OnTooltipPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverTooltip = true;
        CancelClose();

        // Al entrar en la tarjeta el anclaje de búsqueda deja de hacer falta: se cerrará al salir.
        _isPinned = false;
    }

    private void OnTooltipPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverTooltip = false;
        ScheduleCloseIfIdle();
    }

    // Red de seguridad: al soltar un botón se pierde la captura con el puntero normalmente aún dentro de la
    // tarjeta; solo cuenta como salida si de verdad está fuera (si no, PointerExited llegará después).
    private void OnTooltipPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        Point position;
        try
        {
            position = e.GetCurrentPoint(_tooltip).Position;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            OnTooltipPointerExited(sender, e);
            return;
        }

        var inside = position.X >= 0 && position.Y >= 0
            && position.X <= _tooltip.ActualWidth && position.Y <= _tooltip.ActualHeight;
        if (!inside)
        {
            OnTooltipPointerExited(sender, e);
        }
    }

    private void OnTooltipWirePortRequested(object? sender, Guid portId) => WirePortRequested?.Invoke(this, portId);

    private void OnTooltipFreePortRequested(object? sender, Guid portId) => FreePortRequested?.Invoke(this, portId);

    // Mientras el tooltip está abierto: Escape lo cierra siempre; un clic fuera, solo si está anclado
    // (los clics dentro del Popup no pasan por la raíz de la ventana).
    private void AttachRootInput(XamlRoot root)
    {
        DetachRootInput();
        if (root.Content is not { } content)
        {
            return;
        }

        _inputRoot = content;
        content.AddHandler(UIElement.KeyDownEvent, _rootKeyDownHandler, true);
        content.AddHandler(UIElement.PointerPressedEvent, _rootPointerPressedHandler, true);
    }

    private void DetachRootInput()
    {
        if (_inputRoot is null)
        {
            return;
        }

        _inputRoot.RemoveHandler(UIElement.KeyDownEvent, _rootKeyDownHandler);
        _inputRoot.RemoveHandler(UIElement.PointerPressedEvent, _rootPointerPressedHandler);
        _inputRoot = null;
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            ForceHide();
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isPinned)
        {
            ForceHide();
        }
    }

    private void OnOwnerActualThemeChanged(FrameworkElement sender, object args) => SyncTheme();

    // La primera medida fuera del árbol puede salir a cero; al cambiar el tamaño real se recoloca.
    // M2-11 (ORC-173): antes se llamaba a Reposition() → Measure() aquí mismo, dentro del pase de layout;
    // tras ~35 cambios de contenido seguidos WinUI lanzaba LayoutCycleException y el compositor se quedaba
    // congelado. Ahora se usa el tamaño ya calculado (e.NewSize) y la recolocación se difiere fuera del pase.
    private void OnTooltipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_popup.IsOpen || _repositionQueued)
        {
            return;
        }

        if (Math.Abs(e.NewSize.Width - _lastPlacedSize.Width) < 0.5
            && Math.Abs(e.NewSize.Height - _lastPlacedSize.Height) < 0.5)
        {
            return;
        }

        var queue = _owner.DispatcherQueue;
        if (queue is null)
        {
            return;
        }

        _repositionQueued = true;
        if (!queue.TryEnqueue(RepositionToActualSize))
        {
            _repositionQueued = false;
        }
    }

    private void RepositionToActualSize()
    {
        _repositionQueued = false;
        if (_disposed || !_popup.IsOpen)
        {
            return;
        }

        Reposition(new Size(_tooltip.ActualWidth, _tooltip.ActualHeight));
    }
}
