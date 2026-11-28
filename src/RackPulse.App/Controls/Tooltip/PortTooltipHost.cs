using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.Tooltip;

/// <summary>
/// Gestiona el único <see cref="Popup"/> del rack con su única instancia de <see cref="PortTraceTooltip"/>
/// (ADR-002 §1 y §5, ORC-172). Apertura con 0 ms de retardo y cierre diferido de 80 ms con un solo
/// <see cref="DispatcherQueueTimer"/> para que el tooltip no parpadee al cruzar huecos entre puertos.
/// </summary>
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
    private Rect _lastAnchorBounds;
    private bool _disposed;

    /// <summary>Crea el host; <paramref name="owner"/> aporta el <c>XamlRoot</c> y el tema.</summary>
    public PortTooltipHost(FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;

        _tooltip = new PortTraceTooltip
        {
            IsHitTestVisible = false,
            MaxWidth = MaxTooltipWidth,
        };

        _popup = new Popup
        {
            Child = _tooltip,
            IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = true,
            IsHitTestVisible = false,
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
    }

    /// <summary>Se lanza cuando el tooltip se cierra (fin de los 80 ms o cierre inmediato).</summary>
    public event EventHandler? Closed;

    /// <summary>Indica si el <c>Popup</c> está abierto.</summary>
    public bool IsOpen => _popup.IsOpen;

    /// <summary>Muestra (o mueve) el tooltip junto a <paramref name="anchor"/>, el visual del puerto.</summary>
    public void Show(PortTraceDto trace, FrameworkElement anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (_disposed || anchor.XamlRoot is null)
        {
            return;
        }

        Rect bounds;
        try
        {
            // Incluye la escala del zoom del ScrollViewer: coordenadas de ventana.
            bounds = anchor.TransformToVisual(null).TransformBounds(new Rect(0, 0, anchor.ActualWidth, anchor.ActualHeight));
        }
        catch (ArgumentException)
        {
            // El ancla ya no está en el árbol visual.
            return;
        }

        Show(trace, bounds);
    }

    /// <summary>Muestra (o mueve) el tooltip junto a un rectángulo de puerto en coordenadas de ventana.</summary>
    public void Show(PortTraceDto trace, Rect portBoundsInWindow)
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

        if (!ReferenceEquals(_popup.XamlRoot, root))
        {
            _popup.XamlRoot = root;
        }

        SyncTheme();
        _tooltip.SetTrace(trace);
        _lastAnchorBounds = portBoundsInWindow;
        Reposition();

        if (!_popup.IsOpen)
        {
            _popup.IsOpen = true;
        }
    }

    /// <summary>Alias de <see cref="RequestClose"/>.</summary>
    public void RequestHide() => RequestClose();

    /// <summary>Arranca el cierre diferido de 80 ms (si ya estaba en marcha, se reinicia).</summary>
    public void RequestClose()
    {
        if (_disposed || !_popup.IsOpen)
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

    /// <summary>Cancela un cierre diferido pendiente.</summary>
    public void CancelClose() => _closeTimer?.Stop();

    /// <summary>Alias de <see cref="CloseNow"/>.</summary>
    public void HideNow() => CloseNow();

    /// <summary>Cierra el tooltip sin retardo y lanza <see cref="Closed"/> si estaba abierto.</summary>
    public void CloseNow()
    {
        CancelClose();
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
        _popup.IsOpen = false;
        _popup.Child = null;
        _disposed = true;
        Closed = null;
    }

    private void Reposition()
    {
        var root = _owner.XamlRoot;
        if (root is null)
        {
            return;
        }

        _tooltip.Measure(new Size(MaxTooltipWidth, double.PositiveInfinity));
        var offset = TooltipPlacement.ComputeOffset(_lastAnchorBounds, _tooltip.DesiredSize, root.Size);
        _popup.HorizontalOffset = offset.X;
        _popup.VerticalOffset = offset.Y;
    }

    private void SyncTheme()
    {
        var theme = _owner.ActualTheme;
        if (_tooltip.RequestedTheme != theme)
        {
            _tooltip.RequestedTheme = theme;
        }
    }

    private void OnCloseTimerTick(DispatcherQueueTimer sender, object args) => CloseNow();

    private void OnOwnerActualThemeChanged(FrameworkElement sender, object args) => SyncTheme();

    // La primera medida fuera del árbol puede salir a cero; al cambiar el tamaño real se recoloca.
    private void OnTooltipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_popup.IsOpen)
        {
            Reposition();
        }
    }
}
