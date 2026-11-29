using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Controls.Rack;
using RackPulse.App.Controls.Tooltip;
using RackPulse.App.Diagnostics;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Views;

/// <summary>
/// Detalle de un rack (ADR-002 §6, §8): cabecera con zoom, <c>RackCanvas</c> dentro de un
/// <c>ScrollViewer</c> con zoom nativo, leyenda y <c>DeviceInfoPanel</c> a la derecha.
/// </summary>
/// <remarks>
/// Puntos de enganche para <c>ORC-172</c> (<c>PortTooltipHost</c>): <see cref="AttachCanvas"/> y
/// <see cref="DetachCanvas"/> son el único sitio donde se suscriben/desuscriben eventos de
/// <c>RackCanvasControl</c>; el tooltip se crea allí y se cierra en <see cref="OnNavigatedFrom"/> y al
/// suspender el hover (zoom/desplazamiento). <c>PerfToolbarSlot</c> queda reservado para <c>ORC-173</c>.
/// </remarks>
public sealed partial class RackDetailPage : Page
{
    private const double ZoomStep = 1.25;
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4f;
    private const float MaxFitZoom = 1f;

    // Salto desde Ctrl+K (ORC-201): zoom mínimo para que el puerto se lea y límites de espera (ticks de ~16 ms).
    private const float FocusPortZoom = 1f;
    private const int FocusMaxLayoutTicks = 120;
    private const int FocusMaxViewTicks = 30;
    private const double FocusHorizontalPadding = 48;

    private readonly INavigationService _navigation;
    private CancellationTokenSource? _loadCts;
    private bool _canvasAttached;
    private bool _hoverSuspendedByView;
    private bool _fitPending;
    private PortTooltipHost? _tooltipHost;
    private Window? _hostWindow;

    // ORC-198: comandos reales (SQLite), diálogos y tooltip interactivo.
    private readonly IInfrastructureCommandService _commands;
    private readonly IRackQueryService _rackQuery;
    private readonly IDeviceLibraryService? _library;
    private readonly IInfrastructureJsonPortService? _jsonPort;
    private readonly NativeJsonFilePickerService _jsonPicker = new();
    private PortId? _tooltipPortId;
    private bool _dialogOpen;

    // Estado del salto con foco (ORC-201).
    private enum FocusStage { None, WaitingLayout, WaitingView }

    private FocusStage _focusStage;
    private RackNavigationRequest? _focusRequest;
    private DeviceId? _focusDeviceId;
    private PortId? _focusPortToOpen;
    private int _focusTicks;
    private bool _viewChangeInFlight;
    private DispatcherQueueTimer? _focusTimer;

    public RackDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<RackDetailViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        _commands = App.Services.GetRequiredService<IInfrastructureCommandService>();
        _rackQuery = App.Services.GetRequiredService<IRackQueryService>();
        _library = App.Services.GetService<IDeviceLibraryService>();
        _jsonPort = App.Services.GetService<IInfrastructureJsonPortService>();
        InitializeComponent();

        // ORC-173: botón «Barrido de hover», solo con RACKPULSE_PERF=1 (ADR-002 §9).
        if (PerfProbe.IsEnabled)
        {
            PerfToolbarSlot.Content = new PerfSweepButton(RackCanvasControl, () => ViewModel.Rack);
        }
    }

    /// <summary>Estado de la página (rack, trazas, selección y estadísticas).</summary>
    public RackDetailViewModel ViewModel { get; }

    /// <summary>Lienzo del rack (lo usa la verificación automática de M2-11, ORC-173).</summary>
    internal Controls.Rack.RackCanvas Canvas => RackCanvasControl;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // rack.load (ADR-002 §9): de OnNavigatedTo al primer fotograma con todos los chasis creados.
        var loadProbe = PerfProbe.Begin("rack.load");

        AttachCanvas();

        // M3-06 / ORC-198: refresco inmediato del lienzo y del tooltip al invalidarse las trazas.
        if (DispatcherQueue is { } queue)
        {
            ViewModel.StartListening(queue);
        }

        // RackId suelto (botones existentes) o RackNavigationRequest (Ctrl+K, ORC-201).
        RackId rackId;
        RackNavigationRequest? focusRequest = null;
        switch (e.Parameter)
        {
            case RackId id:
                rackId = id;
                break;
            case RackNavigationRequest request:
                rackId = request.RackId;
                focusRequest = request;
                break;
            default:
                System.Diagnostics.Debug.WriteLine($"RackDetailPage: parámetro de navegación inesperado '{e.Parameter}'.");
                return;
        }

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        await ViewModel.LoadAsync(rackId, ct);
        if (ct.IsCancellationRequested || ViewModel.Rack is not { } rack)
        {
            return;
        }

        RackCanvasControl.Load(rack, ViewModel.Traces ?? new Dictionary<PortId, PortTraceDto>());
        RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        RackCanvasControl.CompleteLoadProbe(loadProbe);

        FitToHeight(animate: false);

        if (focusRequest is not null)
        {
            BeginFocus(focusRequest);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        CancelFocus();

        // Sin fugas: el origen de invalidación es un singleton.
        ViewModel.StopListening();

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        // ORC-172: DetachCanvas cierra el tooltip (CloseNow) y lo suelta antes de soltar el lienzo.
        DetachCanvas();

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }
    }

    // ===================== Lienzo y selección =====================

    /// <summary>Suscribe los eventos del lienzo y del ViewModel. ORC-172 engancha aquí <c>PortTooltipHost</c>.</summary>
    private void AttachCanvas()
    {
        if (_canvasAttached)
        {
            return;
        }

        _canvasAttached = true;
        RackCanvasControl.DeviceInvoked += RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;

        // ORC-172: un único PortTooltipHost por lienzo (ADR-002 §1).
        // ORC-203 / ORC-198: acciones rápidas «Cablear / Editar» y «Liberar» activas en el detalle de rack
        // (TooltipGalleryPage las mantiene en false).
        _tooltipHost = new PortTooltipHost(RackCanvasControl) { ShowQuickActions = true };
        _tooltipHost.Closed += TooltipHost_Closed;
        _tooltipHost.WirePortRequested += TooltipHost_WirePortRequested;
        _tooltipHost.FreePortRequested += TooltipHost_FreePortRequested;
        RackCanvasControl.RackContextRequested += RackCanvasControl_ContextRequested;
        ViewModel.Refreshed += ViewModel_Refreshed;
        DeviceInfo.EditDeviceRequested += DeviceInfo_EditDeviceRequested;
        DeviceInfo.DeleteDeviceRequested += DeviceInfo_DeleteDeviceRequested;
        RackCanvasControl.PortHoverStarted += RackCanvasControl_PortHoverStarted;
        RackCanvasControl.PortHoverEnded += RackCanvasControl_PortHoverEnded;
        Unloaded += RackDetailPage_Unloaded;

        _hostWindow = App.MainWindow;
        if (_hostWindow is not null)
        {
            _hostWindow.Activated += HostWindow_Activated;
        }
    }

    /// <summary>Desuscribe todo lo enganchado en <see cref="AttachCanvas"/>.</summary>
    private void DetachCanvas()
    {
        if (!_canvasAttached)
        {
            return;
        }

        _canvasAttached = false;
        RackCanvasControl.DeviceInvoked -= RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;

        // ORC-172: cerrar el tooltip, desuscribir todo y soltar PortTooltipHost.
        RackCanvasControl.PortHoverStarted -= RackCanvasControl_PortHoverStarted;
        RackCanvasControl.PortHoverEnded -= RackCanvasControl_PortHoverEnded;
        Unloaded -= RackDetailPage_Unloaded;

        if (_hostWindow is not null)
        {
            _hostWindow.Activated -= HostWindow_Activated;
            _hostWindow = null;
        }

        RackCanvasControl.RackContextRequested -= RackCanvasControl_ContextRequested;
        ViewModel.Refreshed -= ViewModel_Refreshed;
        DeviceInfo.EditDeviceRequested -= DeviceInfo_EditDeviceRequested;
        DeviceInfo.DeleteDeviceRequested -= DeviceInfo_DeleteDeviceRequested;

        if (_tooltipHost is not null)
        {
            _tooltipHost.Closed -= TooltipHost_Closed;
            _tooltipHost.WirePortRequested -= TooltipHost_WirePortRequested;
            _tooltipHost.FreePortRequested -= TooltipHost_FreePortRequested;
            _tooltipHost.CloseNow();
            _tooltipHost.Dispose();
            _tooltipHost = null;
        }

        RackCanvasControl.ClearAllPortHighlights();
    }

    // ===================== Tooltip de traza (ORC-172) =====================

    // Hover en O(1): diccionario precalculado; si falta la traza, se muestra como puerto libre (ADR-002 §3).
    private void RackCanvasControl_PortHoverStarted(object? sender, PortHoverEventArgs e)
    {
        if (_tooltipHost is null)
        {
            return;
        }

        if (!RackCanvasControl.TryGetTrace(e.PortId, out var trace))
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: falta la traza del puerto '{e.PortId}'; se muestra como libre.");
            trace = new PortTraceDto(e.PortId, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null);
        }

        _tooltipPortId = e.PortId;
        _tooltipHost.Show(trace, e.Anchor, e.AnchorBounds);
    }

    // Cierre diferido de 80 ms: el resaltado se mantiene hasta Closed para no parpadear.
    private void RackCanvasControl_PortHoverEnded(object? sender, PortHoverEventArgs e) => _tooltipHost?.RequestHide();

    private void TooltipHost_Closed(object? sender, EventArgs e)
    {
        _tooltipPortId = null;
        RackCanvasControl.ClearAllPortHighlights();
    }

    private void HostWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            CloseTooltipNow();
        }
    }

    private void RackDetailPage_Unloaded(object sender, RoutedEventArgs e) => CloseTooltipNow();

    private void CloseTooltipNow()
    {
        _tooltipHost?.HideNow();
        RackCanvasControl.ClearAllPortHighlights();
    }

    private void RackCanvasControl_DeviceInvoked(object? sender, DeviceId deviceId) => ViewModel.SelectDevice(deviceId);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RackDetailViewModel.SelectedDeviceId)
            && RackCanvasControl.SelectedDeviceId != ViewModel.SelectedDeviceId)
        {
            RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        }
    }

    // ===================== Salto con foco desde Ctrl+K (ORC-201) =====================

    /// <summary>
    /// Selecciona el equipo, espera a que el lienzo esté maquetado y el «Ajustar» inicial asentado, centra el puerto
    /// (o el equipo) con <c>ChangeView</c> y, al terminar el desplazamiento, resalta el puerto y abre su tooltip.
    /// </summary>
    private void BeginFocus(RackNavigationRequest request)
    {
        CancelFocus();

        var deviceId = request.SelectDeviceId;
        if (request.HighlightPortId is PortId portId && ViewModel.FindDeviceForPort(portId) is DeviceId owner)
        {
            deviceId = owner;
        }

        if (deviceId is DeviceId selected)
        {
            ViewModel.SelectDevice(selected);
        }

        if (request.HighlightPortId is null && deviceId is null)
        {
            return;
        }

        _focusRequest = request;
        _focusDeviceId = deviceId;
        _focusStage = FocusStage.WaitingLayout;
        _focusTicks = 0;

        if (_focusTimer is null)
        {
            var queue = DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
            if (queue is null)
            {
                return;
            }

            _focusTimer = queue.CreateTimer();
            _focusTimer.Interval = TimeSpan.FromMilliseconds(16);
            _focusTimer.IsRepeating = true;
            _focusTimer.Tick += FocusTimer_Tick;
        }

        _focusTimer.Start();
    }

    private void CancelFocus()
    {
        _focusTimer?.Stop();
        _focusStage = FocusStage.None;
        _focusRequest = null;
        _focusDeviceId = null;
        _focusPortToOpen = null;
    }

    private void FocusTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _focusTicks++;
        switch (_focusStage)
        {
            case FocusStage.WaitingLayout:
                if (_focusTicks > FocusMaxLayoutTicks)
                {
                    System.Diagnostics.Debug.WriteLine("RackDetailPage: el puerto buscado no llegó a maquetarse; se omite el foco.");
                    CancelFocus();
                }
                else
                {
                    TryScrollToFocus();
                }

                break;

            case FocusStage.WaitingView:
                // Si ChangeView no produjo ViewChanged (la vista ya estaba en su sitio), se abre igualmente.
                if (_focusTicks > FocusMaxViewTicks && !_viewChangeInFlight)
                {
                    OpenFocusedTooltip();
                }

                break;

            default:
                sender.Stop();
                break;
        }
    }

    private void TryScrollToFocus()
    {
        if (_focusRequest is not { } request || !_canvasAttached)
        {
            CancelFocus();
            return;
        }

        // Esperar al primer «Ajustar a alto» y a que no haya desplazamiento en curso (≥ 2 ticks tras la carga).
        if (_focusTicks < 2 || _fitPending || _viewChangeInFlight
            || RackScrollViewer.ViewportWidth <= 0 || RackScrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        Windows.Foundation.Rect target;
        var zoom = RackScrollViewer.ZoomFactor;
        PortId? portToOpen = null;
        var targetIsPort = false;
        if (request.HighlightPortId is PortId portId)
        {
            if (RackCanvasControl.TryGetPortBoundsInCanvas(portId, out target))
            {
                targetIsPort = true;
                if (request.OpenTooltip)
                {
                    portToOpen = portId;
                }
                else
                {
                    RackCanvasControl.SetPortHighlight(portId, true);
                }
            }
            else if (ViewModel.FindDeviceForPort(portId) is not null)
            {
                return; // El chasis aún no ha construido sus celdas: siguiente tick.
            }
            else if (_focusDeviceId is not DeviceId fallback || !RackCanvasControl.TryGetDeviceBoundsInCanvas(fallback, out target))
            {
                // El puerto no se pinta en este rack (p. ej. cara trasera) y no hay equipo que centrar.
                CancelFocus();
                return;
            }
        }
        else if (_focusDeviceId is not DeviceId deviceId || !RackCanvasControl.TryGetDeviceBoundsInCanvas(deviceId, out target))
        {
            CancelFocus();
            return;
        }

        // Puerto o equipo legibles: al menos al 100 % (el «Ajustar» de un 42U deja los puertos a ~25 %).
        zoom = Math.Max(zoom, FocusPortZoom);

        // Vertical: centrado. Horizontal: se queda a la izquierda (nombres de equipo visibles) salvo que un
        // puerto no quepa; entonces se centra en él. Un equipo siempre se muestra desde su borde izquierdo.
        var margin = RackCanvasControl.Margin;
        var centerY = (target.Y + (target.Height / 2) + margin.Top) * zoom;
        var v = Math.Max(0, centerY - (RackScrollViewer.ViewportHeight / 2));
        var right = (target.X + target.Width + margin.Left + FocusHorizontalPadding) * zoom;
        var h = !targetIsPort || right <= RackScrollViewer.ViewportWidth
            ? 0
            : Math.Max(0, ((target.X + (target.Width / 2) + margin.Left) * zoom) - (RackScrollViewer.ViewportWidth / 2));

        _focusPortToOpen = portToOpen;
        _focusRequest = null;
        _focusStage = FocusStage.WaitingView;
        _focusTicks = 0;

        var needsChange = Math.Abs(RackScrollViewer.ZoomFactor - zoom) > 0.001
            || Math.Abs(RackScrollViewer.HorizontalOffset - h) > 1
            || Math.Abs(RackScrollViewer.VerticalOffset - v) > 1;
        if (!needsChange || !RackScrollViewer.ChangeView(h, v, zoom, disableAnimation: true))
        {
            OpenFocusedTooltip();
        }
    }

    /// <summary>Resalta el puerto buscado (marco de acento del chasis, Plan B) y abre su tooltip con la traza real.</summary>
    private void OpenFocusedTooltip()
    {
        var portId = _focusPortToOpen;
        CancelFocus();
        if (portId is not PortId id || _tooltipHost is null)
        {
            return;
        }

        var anchor = RackCanvasControl.GetPortVisual(id);
        if (anchor is null || !RackCanvasControl.TryGetPortBounds(id, out var bounds))
        {
            return;
        }

        if (!RackCanvasControl.TryGetTrace(id, out var trace))
        {
            trace = new PortTraceDto(id, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null);
        }

        RackCanvasControl.SetPortHighlight(id, true);

        // ORC-203: anclado (no se cierra por tiempo) para que el usuario llegue a las acciones rápidas.
        _tooltipPortId = id;
        _tooltipHost.ShowPinned(trace, anchor, bounds);
    }


    // ===================== Zoom (ADR-002 §6) =====================

    /// <summary>
    /// «Ajustar a alto»: <c>zoom = clamp(viewportHeight / canvasHeight, 0.25, 1)</c>. Si el visor aún no
    /// tiene tamaño, se aplica en el siguiente <c>SizeChanged</c>.
    /// </summary>
    private void FitToHeight(bool animate)
    {
        var contentHeight = GetCanvasOuterHeight();
        var viewportHeight = RackScrollViewer.ViewportHeight > 0 ? RackScrollViewer.ViewportHeight : RackScrollViewer.ActualHeight;
        if (contentHeight <= 0 || viewportHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var zoom = (float)Math.Clamp(viewportHeight / contentHeight, MinZoom, MaxFitZoom);
        RackScrollViewer.ChangeView(null, 0, zoom, !animate);
        UpdateZoomLabel(zoom);
    }

    private double GetCanvasOuterHeight()
    {
        var height = RackCanvasControl.Height;
        if (double.IsNaN(height) || height <= 0)
        {
            return 0;
        }

        var margin = RackCanvasControl.Margin;
        return height + margin.Top + margin.Bottom;
    }

    private void ZoomBy(double factor)
    {
        var zoom = (float)Math.Clamp(RackScrollViewer.ZoomFactor * factor, MinZoom, MaxZoom);
        RackScrollViewer.ChangeView(null, null, zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => RackScrollViewer.ChangeView(null, null, 1f, false);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToHeight(animate: true);

    private void RackScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToHeight(animate: false);
        }
    }

    // Hover suspendido durante zoom/desplazamiento (una sola suspensión por manipulación: RackCanvas la cuenta).
    private void RackScrollViewer_ViewChanging(object? sender, ScrollViewerViewChangingEventArgs e)
    {
        // ORC-172: el tooltip se ancla en coordenadas de ventana; al desplazar o hacer zoom se cierra ya.
        _tooltipHost?.HideNow();
        _viewChangeInFlight = true;

        if (!_hoverSuspendedByView)
        {
            _hoverSuspendedByView = true;
            RackCanvasControl.SuspendHover();
        }
    }

    private void RackScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate)
        {
            return;
        }

        UpdateZoomLabel(RackScrollViewer.ZoomFactor);
        _viewChangeInFlight = false;

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }

        // ORC-201: el salto de Ctrl+K abre el tooltip cuando la vista ya está en su sitio.
        if (_focusStage == FocusStage.WaitingView)
        {
            OpenFocusedTooltip();
        }
    }

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();
}
