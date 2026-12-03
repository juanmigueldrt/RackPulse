using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Diagnostics;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using VirtualKey = Windows.System.VirtualKey;
using RackPulse.Core.Canvas;

namespace RackPulse.App.Views;

/// <summary>
/// Detalle de un rack (ADR-002 §6, §8; ORC-206): cabecera con zoom y, debajo, tres columnas en marcos distintos —
/// (1) bastidor con su leyenda, (2) <b>Traza física</b> lateral con <c>PortTraceTooltip</c> incrustado y
/// (3) resumen del rack + equipo seleccionado (<c>DeviceInfoPanel</c>).
/// </summary>
/// <remarks>
/// <para>ORC-206: ya no se abre ningún <c>Popup</c> flotante sobre el lienzo; la traza vive en la columna 2 y nunca
/// sale de cuadro ni tapa el rack, la leyenda o el puntero.</para>
/// <list type="bullet">
/// <item>Hover sin puerto fijado: la traza del puerto aparece al instante (O(1), diccionario precalculado); al salir
/// vuelve el estado vacío tras 80 ms (sin parpadeo al cruzar huecos entre puertos).</item>
/// <item>Hover con un puerto fijado: «Vista previa» del puerto bajo el cursor; al salir se restaura el fijado.</item>
/// <item>Clic en un puerto: lo fija (marco de acento persistente en el bastidor) con acciones rápidas. Clic de nuevo,
/// <c>×</c>, <c>Escape</c> o clic en zona vacía del bastidor: lo suelta.</item>
/// <item><c>Ctrl+K</c> (<see cref="RackNavigationRequest"/>): centra el puerto y lo deja fijado en la columna 2.</item>
/// </list>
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

    // ORC-206: proporciones de las columnas 2 y 3 (normal / compacta por debajo del umbral de ancho de la rejilla).
    private const double TraceColumnWidth = 320;
    private const double InfoColumnWidth = 288;
    private const double TraceColumnCompactWidth = 300;
    private const double InfoColumnCompactWidth = 264;
    private const double CompactColumnsThreshold = 1080;

    /// <summary>Retardo con el que la columna de traza vuelve al estado vacío (o al puerto fijado) al salir de un puerto.</summary>
    private static readonly TimeSpan TraceRestoreDelay = TimeSpan.FromMilliseconds(80);

    private readonly INavigationService _navigation;
    private CancellationTokenSource? _loadCts;
    private bool _canvasAttached;
    private bool _hoverSuspendedByView;
    private bool _fitPending;

    // ORC-198: comandos reales (SQLite) y diálogos.
    private readonly IInfrastructureCommandService _commands;
    private readonly IRackQueryService _rackQuery;
    private readonly IDeviceLibraryService? _library;
    private readonly IInfrastructureJsonPortService? _jsonPort;
    private readonly NativeJsonFilePickerService _jsonPicker = new();
    private bool _dialogOpen;

    // ORC-206: estado del marco lateral de Traza física.
    private readonly KeyEventHandler _rootKeyDownHandler;
    private UIElement? _keyRoot;
    private DispatcherQueueTimer? _traceRestoreTimer;
    private PortId? _shownPortId;
    private TracePanelMode _traceMode;

    // Estado del salto con foco (ORC-201).
    private enum FocusStage { None, WaitingLayout, WaitingView }

    private FocusStage _focusStage;
    private RackNavigationRequest? _focusRequest;
    private DeviceId? _focusDeviceId;
    private PortId? _focusPortToOpen;
    private int _focusTicks;
    private bool _viewChangeInFlight;
    private DispatcherQueueTimer? _focusTimer;

    /// <summary>Qué muestra el marco lateral de Traza física.</summary>
    internal enum TracePanelMode
    {
        /// <summary>Estado vacío (ningún puerto en hover ni fijado).</summary>
        Empty,

        /// <summary>Hover sin puerto fijado.</summary>
        Hover,

        /// <summary>Puerto fijado (clic o Ctrl+K), con acciones rápidas.</summary>
        Pinned,

        /// <summary>Hover sobre otro puerto mientras hay uno fijado.</summary>
        Preview,
    }

    public RackDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<RackDetailViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        _commands = App.Services.GetRequiredService<IInfrastructureCommandService>();
        _rackQuery = App.Services.GetRequiredService<IRackQueryService>();
        _library = App.Services.GetService<IDeviceLibraryService>();
        _jsonPort = App.Services.GetService<IInfrastructureJsonPortService>();
        _rootKeyDownHandler = OnRootKeyDown;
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

    /// <summary>Puerto cuya traza muestra ahora el marco lateral, o nulo (estado vacío). Lo usa AutoVerify (ORC-206).</summary>
    internal PortId? TracePanelPortId => _shownPortId;

    /// <summary>Modo actual del marco lateral de Traza física (AutoVerify, ORC-206).</summary>
    internal TracePanelMode TraceMode => _traceMode;

    /// <summary>El <c>PortTraceTooltip</c> incrustado está visible dentro de su marco (AutoVerify, ORC-206).</summary>
    internal bool IsTracePanelVisible => TracePanel.Visibility == Visibility.Visible && TracePanel.ActualHeight > 0;

    /// <summary>Marco de la columna 2 (AutoVerify comprueba que la traza no sale de él).</summary>
    internal FrameworkElement TraceFrame => TraceFrameCard;

    /// <summary>Panel incrustado de traza (AutoVerify).</summary>
    internal FrameworkElement TracePanelElement => TracePanel;

    /// <summary>Fija un puerto como si se hubiera hecho clic en él (AutoVerify, ORC-206).</summary>
    internal void PinPortForVerification(PortId portId) => PinPort(portId);

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // rack.load (ADR-002 §9): de OnNavigatedTo al primer fotograma con todos los chasis creados.
        var loadProbe = PerfProbe.Begin("rack.load");

        AttachCanvas();

        // M3-06 / ORC-198: refresco inmediato del lienzo y de la traza al invalidarse las trazas.
        if (DispatcherQueue is { } queue)
        {
            ViewModel.StartListening(queue);
        }

        if (!TryReadNavigationParameter(e.Parameter, out var rackId, out var focusRequest))
        {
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

        ShowLoadedRack(rack, loadProbe);

        if (focusRequest is not null)
        {
            BeginFocus(focusRequest);
        }
    }

    /// <summary>RackId suelto (botones existentes) o <see cref="RackNavigationRequest"/> (Ctrl+K, ORC-201).</summary>
    private static bool TryReadNavigationParameter(object? parameter, out RackId rackId, out RackNavigationRequest? focusRequest)
    {
        switch (parameter)
        {
            case RackId id:
                rackId = id;
                focusRequest = null;
                return true;
            case RackNavigationRequest request:
                rackId = request.RackId;
                focusRequest = request;
                return true;
            default:
                rackId = default;
                focusRequest = null;
                return false;
        }
    }

    /// <summary>Pinta el rack cargado en el lienzo, cierra la sonda <c>rack.load</c>, ajusta a alto y aplica permisos.</summary>
    private void ShowLoadedRack(RackDetailDto rack, long loadProbe)
    {
        RackCanvasControl.Load(rack, ViewModel.Traces ?? new Dictionary<PortId, PortTraceDto>());
        RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        RackCanvasControl.CompleteLoadProbe(loadProbe);

        FitToHeight(animate: false);
        _ = ApplyPermissionsAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        DisposePermissions();
        CancelFocus();
        if (_focusTimer is not null)
        {
            _focusTimer.Tick -= FocusTimer_Tick;
            _focusTimer = null;
        }

        // Sin fugas: el origen de invalidación es un singleton.
        ViewModel.StopListening();

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        DetachCanvas();

        // OPT-B3 · ORC-240: los chasis quedan aparcados para que reabrir el rack no recree los frontales sin cambios.
        RackCanvasControl.ParkChassisForReuse();

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }
    }

    // ===================== Lienzo y selección =====================

    /// <summary>Suscribe los eventos del lienzo, del ViewModel, del marco de traza y de la ficha del equipo.</summary>
    private void AttachCanvas()
    {
        if (_canvasAttached)
        {
            return;
        }

        _canvasAttached = true;
        RackCanvasControl.DeviceInvoked += RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;

        // ORC-206: la traza vive en el marco lateral (sin Popup). Acciones rápidas «Cablear / Editar» y «Liberar».
        TracePanel.WirePortRequested += TracePanel_WirePortRequested;
        TracePanel.FreePortRequested += TracePanel_FreePortRequested;
        RackCanvasControl.PortHoverStarted += RackCanvasControl_PortHoverStarted;
        RackCanvasControl.PortHoverEnded += RackCanvasControl_PortHoverEnded;
        RackCanvasControl.PortClicked += RackCanvasControl_PortClicked;
        RackCanvasControl.EmptyAreaClicked += RackCanvasControl_EmptyAreaClicked;
        RackCanvasControl.RackContextRequested += RackCanvasControl_ContextRequested;
        ViewModel.Refreshed += ViewModel_Refreshed;
        DeviceInfo.EditDeviceRequested += DeviceInfo_EditDeviceRequested;
        DeviceInfo.DeleteDeviceRequested += DeviceInfo_DeleteDeviceRequested;
        DeviceInfo.MoveDeviceRequested += DeviceInfo_MoveDeviceRequested;
        DeviceInfo.ExportDeviceRequested += DeviceInfo_ExportDeviceRequested;
        Loaded += RackDetailPage_Loaded;
        Unloaded += RackDetailPage_Unloaded;
        AttachKeyRoot();

        if (_traceRestoreTimer is null && (DispatcherQueue ?? DispatcherQueue.GetForCurrentThread()) is { } queue)
        {
            _traceRestoreTimer = queue.CreateTimer();
            _traceRestoreTimer.Interval = TraceRestoreDelay;
            _traceRestoreTimer.IsRepeating = false;
            _traceRestoreTimer.Tick += TraceRestoreTimer_Tick;
        }

        ShowTraceEmpty();
    }

    /// <summary>Desuscribe todo lo enganchado en <see cref="AttachCanvas"/> y suelta el puerto fijado.</summary>
    private void DetachCanvas()
    {
        if (!_canvasAttached)
        {
            return;
        }

        _canvasAttached = false;
        RackCanvasControl.DeviceInvoked -= RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        TracePanel.WirePortRequested -= TracePanel_WirePortRequested;
        TracePanel.FreePortRequested -= TracePanel_FreePortRequested;
        RackCanvasControl.PortHoverStarted -= RackCanvasControl_PortHoverStarted;
        RackCanvasControl.PortHoverEnded -= RackCanvasControl_PortHoverEnded;
        RackCanvasControl.PortClicked -= RackCanvasControl_PortClicked;
        RackCanvasControl.EmptyAreaClicked -= RackCanvasControl_EmptyAreaClicked;
        RackCanvasControl.RackContextRequested -= RackCanvasControl_ContextRequested;
        ViewModel.Refreshed -= ViewModel_Refreshed;
        DeviceInfo.EditDeviceRequested -= DeviceInfo_EditDeviceRequested;
        DeviceInfo.DeleteDeviceRequested -= DeviceInfo_DeleteDeviceRequested;
        DeviceInfo.MoveDeviceRequested -= DeviceInfo_MoveDeviceRequested;
        DeviceInfo.ExportDeviceRequested -= DeviceInfo_ExportDeviceRequested;
        Loaded -= RackDetailPage_Loaded;
        Unloaded -= RackDetailPage_Unloaded;
        DetachKeyRoot();

        // Sin fugas: el temporizador nativo retiene su manejador (y con él la página y su lienzo) si no se suelta.
        if (_traceRestoreTimer is not null)
        {
            _traceRestoreTimer.Stop();
            _traceRestoreTimer.Tick -= TraceRestoreTimer_Tick;
            _traceRestoreTimer = null;
        }

        RackCanvasControl.SetPinnedPort(null);
        RackCanvasControl.ClearAllPortHighlights();
        ShowTraceEmpty();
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

    private void RackDetailPage_Loaded(object sender, RoutedEventArgs e) => AttachKeyRoot();

    private void RackDetailPage_Unloaded(object sender, RoutedEventArgs e) => DetachKeyRoot();

    // ===================== Marco lateral de Traza física (ORC-206) =====================

    // Hover en O(1): diccionario precalculado; si falta la traza, se muestra como puerto libre (ADR-002 §3).
    private void RackCanvasControl_PortHoverStarted(object? sender, PortHoverEventArgs e)
    {
        _traceRestoreTimer?.Stop();
        var pinned = RackCanvasControl.PinnedPortId;
        ShowTrace(e.PortId, pinned is PortId p && p != e.PortId ? TracePanelMode.Preview : (pinned is null ? TracePanelMode.Hover : TracePanelMode.Pinned));
    }

    // Retardo de 80 ms: al cruzar huecos entre puertos la columna no parpadea al estado vacío / fijado.
    private void RackCanvasControl_PortHoverEnded(object? sender, PortHoverEventArgs e)
    {
        if (_traceRestoreTimer is null)
        {
            RestoreTraceAfterHover();
            return;
        }

        _traceRestoreTimer.Stop();
        _traceRestoreTimer.Start();
    }

    private void TraceRestoreTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (RackCanvasControl.HoveredPortId is null)
        {
            RestoreTraceAfterHover();
        }
    }

    /// <summary>Sin hover: muestra el puerto fijado (si lo hay) o el estado vacío, y quita el resaltado del hover.</summary>
    private void RestoreTraceAfterHover()
    {
        RackCanvasControl.ClearAllPortHighlights();
        if (RackCanvasControl.PinnedPortId is PortId pinned)
        {
            ShowTrace(pinned, TracePanelMode.Pinned);
        }
        else
        {
            ShowTraceEmpty();
        }
    }

    private void RackCanvasControl_PortClicked(object? sender, PortId portId)
    {
        if (RackCanvasControl.PinnedPortId == portId)
        {
            UnpinPort();
        }
        else
        {
            PinPort(portId);
        }
    }

    private void RackCanvasControl_EmptyAreaClicked(object? sender, EventArgs e) => UnpinPort();

    private void ClearPinButton_Click(object sender, RoutedEventArgs e) => UnpinPort();

    /// <summary>Fija un puerto: resaltado persistente en el bastidor, equipo seleccionado y traza con acciones rápidas.</summary>
    private void PinPort(PortId portId)
    {
        _traceRestoreTimer?.Stop();
        RackCanvasControl.SetPinnedPort(portId);
        if (RackCanvasControl.PinnedPortId != portId)
        {
            return; // El puerto no está en este rack.
        }

        if (ViewModel.FindDeviceForPort(portId) is DeviceId owner && ViewModel.SelectedDeviceId != owner)
        {
            ViewModel.SelectDevice(owner);
        }

        ShowTrace(portId, TracePanelMode.Pinned);
    }

    /// <summary>Suelta el puerto fijado; si el puntero sigue sobre un puerto, se muestra su traza en modo hover.</summary>
    private void UnpinPort()
    {
        if (RackCanvasControl.PinnedPortId is null)
        {
            return;
        }

        RackCanvasControl.SetPinnedPort(null);
        if (RackCanvasControl.HoveredPortId is PortId hovered)
        {
            ShowTrace(hovered, TracePanelMode.Hover);
        }
        else
        {
            RackCanvasControl.ClearAllPortHighlights();
            ShowTraceEmpty();
        }
    }

    /// <summary>
    /// Vuelca la traza de <paramref name="portId"/> en el <c>PortTraceTooltip</c> incrustado. Solo cambia textos y
    /// visibilidades de elementos ya creados (mismo coste que el tooltip flotante, sin medir ni colocar un Popup).
    /// </summary>
    private void ShowTrace(PortId portId, TracePanelMode mode)
    {
        if (!RackCanvasControl.TryGetTrace(portId, out var trace))
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: falta la traza del puerto '{portId}'; se muestra como libre.");
            trace = new PortTraceDto(portId, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null);
        }

        if (_shownPortId != portId || !ReferenceEquals(TracePanel.Trace, trace))
        {
            TracePanel.SetTrace(trace);
        }

        _shownPortId = portId;
        SetTraceMode(mode);
        if (TracePanel.Visibility != Visibility.Visible)
        {
            TracePanel.Visibility = Visibility.Visible;
            TraceEmptyState.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowTraceEmpty()
    {
        _shownPortId = null;
        SetTraceMode(TracePanelMode.Empty);
        if (TracePanel.Visibility != Visibility.Collapsed)
        {
            TracePanel.Visibility = Visibility.Collapsed;
            TracePanel.SetTrace(null);
        }

        TraceEmptyState.Visibility = Visibility.Visible;
    }

    private void SetTraceMode(TracePanelMode mode)
    {
        _traceMode = mode;
        SetVisibility(PinnedBadge, mode == TracePanelMode.Pinned);
        SetVisibility(PreviewBadge, mode == TracePanelMode.Preview);
        SetVisibility(ClearPinButton, RackCanvasControl.PinnedPortId is not null);
    }

    // Solo escribe Visibility si cambia (el hover no invalida el layout de la cabecera sin necesidad).
    private static void SetVisibility(UIElement element, bool visible)
    {
        var value = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != value)
        {
            element.Visibility = value;
        }
    }

    // Escape suelta el puerto fijado (solo con la página en pantalla y sin diálogos abiertos).
    private void AttachKeyRoot()
    {
        if (_keyRoot is not null || XamlRoot?.Content is not { } content)
        {
            return;
        }

        _keyRoot = content;
        content.AddHandler(UIElement.KeyDownEvent, _rootKeyDownHandler, true);
    }

    private void DetachKeyRoot()
    {
        if (_keyRoot is null)
        {
            return;
        }

        _keyRoot.RemoveHandler(UIElement.KeyDownEvent, _rootKeyDownHandler);
        _keyRoot = null;
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !_dialogOpen && RackCanvasControl.PinnedPortId is not null)
        {
            UnpinPort();
        }
    }

    /// <summary>
    /// Sin hover ni diálogo: la columna vuelve al puerto fijado (o al vacío). Lo usan menú contextual y diálogos.
    /// </summary>
    private void EndTracePreview()
    {
        _traceRestoreTimer?.Stop();
        RestoreTraceAfterHover();
    }

    // ===================== Proporciones de columnas (ORC-206) =====================

    // 1280×800 (≈ 1010 px útiles en la rejilla) compacta las columnas 2 y 3 para que el bastidor conserve ≥ 400 px.
    private void ColumnsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < CompactColumnsThreshold;
        var trace = compact ? TraceColumnCompactWidth : TraceColumnWidth;
        var info = compact ? InfoColumnCompactWidth : InfoColumnWidth;
        if (Math.Abs(TraceColumn.Width.Value - trace) > 0.5)
        {
            TraceColumn.Width = new GridLength(trace);
        }

        if (Math.Abs(InfoColumn.Width.Value - info) > 0.5)
        {
            InfoColumn.Width = new GridLength(info);
        }
    }

    // ===================== Salto con foco desde Ctrl+K (ORC-201 / ORC-206) =====================

    /// <summary>
    /// Selecciona el equipo, espera a que el lienzo esté maquetado y el «Ajustar» inicial asentado, centra el puerto
    /// (o el equipo) con <c>ChangeView</c> y, al terminar el desplazamiento, fija el puerto y expone su traza.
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
                // Si ChangeView no produjo ViewChanged (la vista ya estaba en su sitio), se fija igualmente.
                if (_focusTicks > FocusMaxViewTicks && !_viewChangeInFlight)
                {
                    PinFocusedPort();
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

        if (!IsReadyToScrollToFocus())
        {
            return;
        }

        switch (ResolveFocusTarget(request, out var target, out var portToPin))
        {
            case FocusTargetOutcome.RetryNextTick:
                return;
            case FocusTargetOutcome.Cancel:
                CancelFocus();
                return;
        }

        // Puerto o equipo legibles: al menos al 100 % (el «Ajustar» de un 42U deja los puertos a ~25 %).
        var zoom = Math.Max(RackScrollViewer.ZoomFactor, FocusPortZoom);
        var (h, v) = ComputeFocusOffsets(target, targetIsPort: portToPin is not null, zoom);
        ApplyFocusView(h, v, zoom, portToPin);
    }

    private enum FocusTargetOutcome { Found, RetryNextTick, Cancel }

    /// <summary>Esperar al primer «Ajustar a alto» y a que no haya desplazamiento en curso (≥ 2 ticks tras la carga).</summary>
    private bool IsReadyToScrollToFocus() =>
        _focusTicks >= 2 && !_fitPending && !_viewChangeInFlight
        && RackScrollViewer.ViewportWidth > 0 && RackScrollViewer.ViewportHeight > 0;

    /// <summary>
    /// Rectángulo (en coordenadas del lienzo) que hay que centrar: el puerto buscado o, si no se pinta, su equipo.
    /// <paramref name="portToPin"/> solo tiene valor cuando el objetivo es el propio puerto (ORC-206: queda fijado).
    /// </summary>
    private FocusTargetOutcome ResolveFocusTarget(RackNavigationRequest request, out Windows.Foundation.Rect target, out PortId? portToPin)
    {
        portToPin = null;
        if (request.HighlightPortId is not PortId portId)
        {
            return TryGetFocusDeviceBounds(out target) ? FocusTargetOutcome.Found : FocusTargetOutcome.Cancel;
        }

        if (RackCanvasControl.TryGetPortBoundsInCanvas(portId, out target))
        {
            // ORC-206: el puerto buscado siempre queda fijado con su traza expuesta en la columna lateral.
            portToPin = portId;
            return FocusTargetOutcome.Found;
        }

        if (ViewModel.FindDeviceForPort(portId) is not null)
        {
            return FocusTargetOutcome.RetryNextTick; // El chasis aún no ha construido sus celdas: siguiente tick.
        }

        // El puerto no se pinta en este rack (p. ej. cara trasera): se centra su equipo, si lo hay.
        return TryGetFocusDeviceBounds(out target) ? FocusTargetOutcome.Found : FocusTargetOutcome.Cancel;
    }

    private bool TryGetFocusDeviceBounds(out Windows.Foundation.Rect bounds)
    {
        if (_focusDeviceId is DeviceId deviceId)
        {
            return RackCanvasControl.TryGetDeviceBoundsInCanvas(deviceId, out bounds);
        }

        bounds = default;
        return false;
    }

    /// <summary>
    /// Vertical: centrado. Horizontal: se queda a la izquierda (nombres de equipo visibles) salvo que un
    /// puerto no quepa; entonces se centra en él. Un equipo siempre se muestra desde su borde izquierdo.
    /// </summary>
    private (double Horizontal, double Vertical) ComputeFocusOffsets(Windows.Foundation.Rect target, bool targetIsPort, float zoom)
    {
        var margin = RackCanvasControl.Margin;
        var centerY = (target.Y + (target.Height / 2) + margin.Top) * zoom;
        var v = Math.Max(0, centerY - (RackScrollViewer.ViewportHeight / 2));
        var right = (target.X + target.Width + margin.Left + FocusHorizontalPadding) * zoom;
        var h = !targetIsPort || right <= RackScrollViewer.ViewportWidth
            ? 0
            : Math.Max(0, ((target.X + (target.Width / 2) + margin.Left) * zoom) - (RackScrollViewer.ViewportWidth / 2));
        return (h, v);
    }

    /// <summary>Pasa a esperar la vista y desplaza/ajusta el zoom; si no hace falta (o no se puede), fija ya el puerto.</summary>
    private void ApplyFocusView(double h, double v, float zoom, PortId? portToPin)
    {
        _focusPortToOpen = portToPin;
        _focusRequest = null;
        _focusStage = FocusStage.WaitingView;
        _focusTicks = 0;

        var needsChange = Math.Abs(RackScrollViewer.ZoomFactor - zoom) > 0.001
            || Math.Abs(RackScrollViewer.HorizontalOffset - h) > 1
            || Math.Abs(RackScrollViewer.VerticalOffset - v) > 1;
        if (!needsChange || !RackScrollViewer.ChangeView(h, v, zoom, disableAnimation: true))
        {
            PinFocusedPort();
        }
    }

    /// <summary>Fija el puerto buscado (marco de acento persistente) y deja su traza real expuesta en la columna 2.</summary>
    private void PinFocusedPort()
    {
        var portId = _focusPortToOpen;
        CancelFocus();
        if (portId is PortId id && _canvasAttached)
        {
            PinPort(id);
        }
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

    private void ZoomBy(double factor) => ZoomCentered(RackScrollViewer.ZoomFactor * factor);

    /// <summary>ORC-230B: zoom por botones anclado al centro del viewport (no a la esquina superior izquierda),
    /// conservando el <c>ScrollViewer</c> + <c>ChangeView</c>.</summary>
    private void ZoomCentered(double targetZoom)
    {
        var sv = RackScrollViewer;
        var current = new CanvasViewport(sv.ZoomFactor, -sv.HorizontalOffset, -sv.VerticalOffset);
        var next = InfiniteCanvasMath.ZoomAtPoint(current, targetZoom, sv.ViewportWidth / 2, sv.ViewportHeight / 2, MinZoom, MaxZoom);
        var (h, v) = InfiniteCanvasMath.ToScrollOffsets(next);
        sv.ChangeView(h, v, (float)next.Zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => ZoomCentered(1.0);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToHeight(animate: true);

    private void RackScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToHeight(animate: false);
        }
    }

    // Hover suspendido durante zoom/desplazamiento (una sola suspensión por manipulación: RackCanvas la cuenta).
    // La traza fijada sigue en su columna: el marco del puerto vive en coordenadas del lienzo y escala con el zoom.
    private void RackScrollViewer_ViewChanging(object? sender, ScrollViewerViewChangingEventArgs e)
    {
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

        // ORC-201 / ORC-206: el salto de Ctrl+K fija el puerto cuando la vista ya está en su sitio.
        if (_focusStage == FocusStage.WaitingView)
        {
            PinFocusedPort();
        }
    }

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();
}
