using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.Map;

/// <summary>
/// Tarjeta del tooltip de localización (ORC-186 · D01/L01): nombre, dirección, coordenadas en
/// <c>RpMonoFontFamily</c>, estado, contadores y «Abrir plano». Una sola instancia, sin bindings.
/// </summary>
public sealed partial class SiteLocationTooltip : UserControl
{
    public SiteLocationTooltip()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => ApplyStatusBrush();
    }

    /// <summary>Clic en «Abrir plano».</summary>
    public event EventHandler<SiteId>? OpenFloorPlanRequested;

    /// <summary>Clic en «Centrar en el mapa».</summary>
    public event EventHandler<SiteId>? CenterRequested;

    /// <summary>Local mostrado, o nulo.</summary>
    public SiteDto? Site { get; private set; }

    /// <summary>Asigna el local (asignación directa de textos, sin bindings).</summary>
    public void SetSite(SiteDto site, bool pinned)
    {
        ArgumentNullException.ThrowIfNull(site);
        Site = site;
        NameText.Text = site.Name;
        AddressText.Text = string.IsNullOrWhiteSpace(site.City) ? site.Address : $"{site.Address} · {site.City}";
        CoordinatesText.Text = FormatCoordinates(site.Location);
        StatusText.Text = string.IsNullOrWhiteSpace(site.Status) ? "Sin estado" : site.Status;
        FloorsText.Text = site.FloorCount.ToString(CultureInfo.CurrentCulture);
        RacksText.Text = site.RackCount.ToString(CultureInfo.CurrentCulture);
        OutletsText.Text = site.OutletCount.ToString(CultureInfo.CurrentCulture);
        OpenPlanButton.IsEnabled = site.FloorCount > 0;
        HintText.Text = pinned
            ? (site.FloorCount > 0 ? "Local seleccionado · «Abrir plano» muestra la planta P0" : "Este local aún no tiene plantas")
            : "Clic en el marcador para fijar la tarjeta";
        ApplyStatusBrush();
    }

    /// <summary>Formatea una coordenada WGS84 como «40.4237° N, 3.6745° W».</summary>
    public static string FormatCoordinates(GeoPoint p) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{Math.Abs(p.Lat):0.0000}° {(p.Lat >= 0 ? 'N' : 'S')}, {Math.Abs(p.Lon):0.0000}° {(p.Lon >= 0 ? 'E' : 'W')}");

    /// <summary>Estado «Operativo»/«Activo» en verde (<c>RpLinkUpBrush</c>); el resto en ámbar (<c>RpPoeBrush</c>).</summary>
    public static bool IsOperational(string? status) =>
        status is not null
        && (status.Contains("operativ", StringComparison.OrdinalIgnoreCase)
            || status.Contains("activ", StringComparison.OrdinalIgnoreCase));

    private void ApplyStatusBrush()
    {
        var palette = PortBrushPalette.Resolve(this);
        var brush = IsOperational(Site?.Status) ? palette.LinkUp : palette.Poe;
        StatusBadgeBack.Background = brush;
        StatusText.Foreground = brush;
    }

    private void OpenPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (Site is { } site)
        {
            OpenFloorPlanRequested?.Invoke(this, site.Id);
        }
    }

    private void CenterButton_Click(object sender, RoutedEventArgs e)
    {
        if (Site is { } site)
        {
            CenterRequested?.Invoke(this, site.Id);
        }
    }
}

/// <summary>
/// Único <see cref="Popup"/> del mapa con su única <see cref="SiteLocationTooltip"/> (mismo patrón que
/// <c>PortTooltipHost</c>, ADR-002 §1): apertura inmediata, cierre diferido de 120 ms con un solo
/// <see cref="DispatcherQueueTimer"/>, tema sincronizado con la página. Al pasar del marcador a la
/// tarjeta el cierre se cancela, así que «Abrir plano» se puede pulsar también desde el hover.
/// </summary>
public sealed class SiteLocationTooltipHost : IDisposable
{
    /// <summary>Retardo del cierre diferido (cruce marcador → tarjeta).</summary>
    public static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(120);

    private const double Gap = 10;
    private const double Margin = 8;

    private readonly FrameworkElement _owner;
    private readonly Popup _popup;
    private readonly SiteLocationTooltip _tooltip;
    private readonly DispatcherQueueTimer? _closeTimer;
    private Rect _anchor;
    private bool _pointerInside;
    private bool _disposed;

    public SiteLocationTooltipHost(FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
        _tooltip = new SiteLocationTooltip();
        _popup = new Popup
        {
            Child = _tooltip,
            IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = true,
        };

        var queue = owner.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        if (queue is not null)
        {
            _closeTimer = queue.CreateTimer();
            _closeTimer.Interval = CloseDelay;
            _closeTimer.IsRepeating = false;
            _closeTimer.Tick += OnCloseTimerTick;
        }

        _tooltip.PointerEntered += OnTooltipPointerEntered;
        _tooltip.PointerExited += OnTooltipPointerExited;
        _tooltip.SizeChanged += OnTooltipSizeChanged;
        _tooltip.OpenFloorPlanRequested += OnOpenFloorPlanRequested;
        _tooltip.CenterRequested += OnCenterRequested;
        _owner.ActualThemeChanged += OnOwnerActualThemeChanged;
    }

    /// <summary>«Abrir plano» pulsado en la tarjeta.</summary>
    public event EventHandler<SiteId>? OpenFloorPlanRequested;

    /// <summary>«Centrar» pulsado en la tarjeta.</summary>
    public event EventHandler<SiteId>? CenterRequested;

    /// <summary>Indica si la tarjeta está abierta.</summary>
    public bool IsOpen => _popup.IsOpen;

    /// <summary>Indica si la tarjeta está fijada (local seleccionado): no se cierra al salir del marcador.</summary>
    public bool IsPinned { get; private set; }

    /// <summary>Local mostrado, o nulo.</summary>
    public SiteId? CurrentSiteId => _popup.IsOpen ? _tooltip.Site?.Id : null;

    /// <summary>Muestra (o mueve) la tarjeta sobre el marcador, en coordenadas de ventana.</summary>
    public void Show(SiteDto site, Rect markerBoundsInWindow, bool pinned)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (_disposed || _owner.XamlRoot is not { } root)
        {
            return;
        }

        CancelClose();
        if (!ReferenceEquals(_popup.XamlRoot, root))
        {
            _popup.XamlRoot = root;
        }

        // Una tarjeta fijada solo la sustituye otro local fijado.
        if (IsPinned && !pinned && _popup.IsOpen && _tooltip.Site?.Id != site.Id)
        {
            return;
        }

        IsPinned = pinned || (IsPinned && _tooltip.Site?.Id == site.Id);
        SyncTheme();
        _tooltip.SetSite(site, IsPinned);
        _anchor = markerBoundsInWindow;
        Reposition();
        _popup.IsOpen = true;
    }

    /// <summary>Cierre diferido (fin del hover). No cierra una tarjeta fijada salvo <paramref name="force"/>.</summary>
    public void RequestClose(bool force = false)
    {
        if (_disposed || !_popup.IsOpen || (IsPinned && !force) || _pointerInside)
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

    /// <summary>Cierra sin retardo y quita la fijación.</summary>
    public void CloseNow()
    {
        CancelClose();
        IsPinned = false;
        _pointerInside = false;
        _popup.IsOpen = false;
    }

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

        _tooltip.PointerEntered -= OnTooltipPointerEntered;
        _tooltip.PointerExited -= OnTooltipPointerExited;
        _tooltip.SizeChanged -= OnTooltipSizeChanged;
        _tooltip.OpenFloorPlanRequested -= OnOpenFloorPlanRequested;
        _tooltip.CenterRequested -= OnCenterRequested;
        _owner.ActualThemeChanged -= OnOwnerActualThemeChanged;
        _popup.IsOpen = false;
        _popup.Child = null;
        OpenFloorPlanRequested = null;
        CenterRequested = null;
        _disposed = true;
    }

    /// <summary>Encima del marcador y centrada; si no cabe, debajo. Siempre dentro de la ventana.</summary>
    private void Reposition()
    {
        if (_owner.XamlRoot is not { } root)
        {
            return;
        }

        _tooltip.Measure(new Size(_tooltip.Width, double.PositiveInfinity));
        var size = _tooltip.DesiredSize;
        var view = root.Size;

        var x = _anchor.Left + (_anchor.Width - size.Width) / 2;
        var y = _anchor.Top - Gap - size.Height;
        if (y < Margin)
        {
            y = _anchor.Bottom + Gap;
        }

        x = Math.Max(Margin, Math.Min(x, view.Width - size.Width - Margin));
        y = Math.Max(Margin, Math.Min(y, view.Height - size.Height - Margin));
        _popup.HorizontalOffset = x;
        _popup.VerticalOffset = y;
    }

    private void SyncTheme()
    {
        var theme = _owner.ActualTheme;
        if (_tooltip.RequestedTheme != theme)
        {
            _tooltip.RequestedTheme = theme;
        }
    }

    private void OnCloseTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (!_pointerInside && !IsPinned)
        {
            CloseNow();
        }
    }

    private void OnTooltipPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerInside = true;
        CancelClose();
    }

    private void OnTooltipPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerInside = false;
        RequestClose();
    }

    private bool _repositionQueued;

    // Reposition() mide el tooltip: llamarlo aquí mismo, dentro del pase de layout, acababa en un ciclo de layout
    // que cerraba la aplicación al pasar rápido de un local a otro (mismo fallo que ORC-173 en PortTooltipHost).
    // La recolocación se difiere fuera del pase y se agrupa: una sola por tanda de cambios de tamaño.
    private void OnTooltipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_popup.IsOpen || _repositionQueued || _owner.DispatcherQueue is not { } queue)
        {
            return;
        }

        _repositionQueued = true;
        if (!queue.TryEnqueue(() =>
            {
                _repositionQueued = false;
                if (!_disposed && _popup.IsOpen)
                {
                    Reposition();
                }
            }))
        {
            _repositionQueued = false;
        }
    }

    private void OnOwnerActualThemeChanged(FrameworkElement sender, object args) => SyncTheme();

    private void OnOpenFloorPlanRequested(object? sender, SiteId id)
    {
        CloseNow();
        OpenFloorPlanRequested?.Invoke(this, id);
    }

    private void OnCenterRequested(object? sender, SiteId id) => CenterRequested?.Invoke(this, id);
}
