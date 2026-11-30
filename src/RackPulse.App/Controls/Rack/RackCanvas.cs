using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Rack;

/// <summary>
/// Lienzo del detalle de rack (ADR-002 §4, §5, §6, §8): bastidor (<see cref="RackFrame"/>) y un
/// chasis por equipo, colocado por su U. Atiende el hover con un único par de manejadores por chasis,
/// mantiene el índice <c>PortId → ChassisBase</c> para resaltado O(1) y expone los eventos que
/// consumen <c>RackDetailPage</c> (ORC-171) y <c>PortTooltipHost</c> (ORC-172).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="Rack"/> es lo único que reconstruye el árbol (bastidor + chasis).</item>
/// <item><see cref="Traces"/> solo sustituye el diccionario de trazas: no toca el árbol.</item>
/// <item><see cref="SelectedDeviceId"/> solo mueve un borde de 1 px (<c>RpAccentBrush</c>).</item>
/// <item>El resaltado del hover (puerto + pareja) se mantiene tras <see cref="PortHoverEnded"/>
/// para que el tooltip pueda cerrarse con retardo; quien cierre el tooltip llama a
/// <see cref="ClearAllPortHighlights"/>. Si nadie escucha <see cref="PortHoverEnded"/>, se quita al momento.</item>
/// </list>
/// </remarks>
public sealed partial class RackCanvas : Canvas
{
    /// <summary>Rack representado. Al cambiar se reconstruyen bastidor y chasis.</summary>
    public static readonly DependencyProperty RackProperty = DependencyProperty.Register(
        nameof(Rack),
        typeof(object),
        typeof(RackCanvas),
        new PropertyMetadata(null, OnRackChanged));

    /// <summary>Trazas precalculadas del rack (ADR-002 §3). Cambiarlas no reconstruye nada.</summary>
    public static readonly DependencyProperty TracesProperty = DependencyProperty.Register(
        nameof(Traces),
        typeof(object),
        typeof(RackCanvas),
        new PropertyMetadata(null, OnTracesChanged));

    /// <summary>Equipo seleccionado. Cambiarlo solo mueve el borde de acento.</summary>
    public static readonly DependencyProperty SelectedDeviceIdProperty = DependencyProperty.Register(
        nameof(SelectedDeviceId),
        typeof(object),
        typeof(RackCanvas),
        new PropertyMetadata(null, OnSelectedDeviceIdChanged));

    private const int SelectionZIndex = 1000;
    private const int PinMarkerZIndex = 1001;
    private const double PinMarkerInflate = 2;

    private static readonly IReadOnlyDictionary<PortId, PortTraceDto> EmptyTraces = new Dictionary<PortId, PortTraceDto>();

    // OPT-B3 · ORC-240: chasis del último rack representado, aparcados al reconstruir o al salir de la página para que
    // la siguiente construcción reutilice los que dibujan el mismo frontal (ChassisBase.TryAdopt) en vez de recrear
    // sus ~50 puertos. Solo se conserva el último rack; lo que no se reutiliza se libera al terminar la construcción.
    [ThreadStatic]
    private static Dictionary<DeviceId, ChassisBase>? parkedChassis;

    private readonly Dictionary<PortId, ChassisBase> portIndex = new();
    private readonly Dictionary<DeviceId, ChassisSlot> deviceIndex = new();
    private readonly List<ChassisSlot> slots = new();
    private readonly HashSet<PortId> highlightedPorts = new();
    private readonly RackFrame frame = new();
    private readonly Rectangle selectionBorder;
    private readonly Rectangle pinMarker;

    private IReadOnlyDictionary<PortId, PortTraceDto> traces = EmptyTraces;
    private PortBrushPalette? palette;
    private PortId? hoverPort;
    private PortId? hoverPartner;
    private FrameworkElement? hoverAnchor;
    private Windows.Foundation.Rect? hoverAnchorBounds;
    private bool hoverActive;
    private int hoverSuspendCount;
    private long pendingLoadProbe;
    private PortId? pinnedPort;
    private ChassisBase? pinMarkerPendingChassis;

    /// <summary>Crea un lienzo vacío.</summary>
    public RackCanvas()
    {
        UseLayoutRounding = true;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;

        selectionBorder = new Rectangle
        {
            StrokeThickness = 1,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
            Visibility = Visibility.Collapsed,
        };
        SetZIndex(selectionBorder, SelectionZIndex);

        // ORC-206: marco persistente del puerto fijado (2 px de acento), visible aunque el puntero se retire.
        pinMarker = new Rectangle
        {
            StrokeThickness = 2,
            RadiusX = 2,
            RadiusY = 2,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
            Visibility = Visibility.Collapsed,
        };
        SetZIndex(pinMarker, PinMarkerZIndex);

        ApplyPalette(Palette);

        PointerExited += OnCanvasPointerExited;
        PointerCanceled += OnCanvasPointerExited;
        Tapped += OnCanvasTapped;
        RightTapped += OnCanvasRightTapped;
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnLoaded;
    }

    /// <summary>Se lanza al hacer clic en un chasis (también si el clic fue sobre uno de sus puertos).</summary>
    public event EventHandler<DeviceId>? DeviceInvoked;

    /// <summary>Se lanza al hacer clic en un puerto.</summary>
    public event EventHandler<PortId>? PortSelected;

    /// <summary>
    /// Clic izquierdo sobre un puerto (ORC-206): la página lo fija (o lo suelta si ya estaba fijado) y expone su
    /// traza en el marco lateral. Se lanza después de <see cref="DeviceInvoked"/>.
    /// </summary>
    public event EventHandler<PortId>? PortClicked;

    /// <summary>Clic izquierdo en una zona del bastidor sin equipo (U vacía, regla o cabecera): suelta el puerto fijado.</summary>
    public event EventHandler? EmptyAreaClicked;

    /// <summary>
    /// Clic secundario sobre un chasis (ORC-198): el equipo queda seleccionado y, si el clic cae en un puerto, se
    /// informa del puerto (hit-testing O(1) del Plan B) para abrir el menú contextual de cableado.
    /// </summary>
    public event EventHandler<RackContextRequestedEventArgs>? RackContextRequested;

    /// <summary>
    /// Se lanza cuando el puntero entra en un puerto (o con <see cref="ProbeHover"/>), con el resaltado
    /// ya aplicado. <see cref="PortHoverEventArgs.Anchor"/> es el visual del puerto para colocar el tooltip.
    /// </summary>
    public event EventHandler<PortHoverEventArgs>? PortHoverStarted;

    /// <summary>Se lanza cuando el puntero sale del puerto activo, del lienzo o se suspende el hover.</summary>
    public event EventHandler<PortHoverEventArgs>? PortHoverEnded;

    /// <summary>Rack representado; asignarlo reconstruye el bastidor y los chasis.</summary>
    public RackDetailDto? Rack
    {
        get => GetValue(RackProperty) as RackDetailDto;
        set => SetValue(RackProperty, value);
    }

    /// <summary>Trazas por puerto (ADR-002 §3); asignarlas no reconstruye los chasis.</summary>
    public IReadOnlyDictionary<PortId, PortTraceDto>? Traces
    {
        get => GetValue(TracesProperty) as IReadOnlyDictionary<PortId, PortTraceDto>;
        set => SetValue(TracesProperty, value);
    }

    /// <summary>Equipo seleccionado (borde de acento de 1 px), o nulo.</summary>
    public DeviceId? SelectedDeviceId
    {
        get => GetValue(SelectedDeviceIdProperty) is DeviceId id ? id : null;
        set => SetValue(SelectedDeviceIdProperty, value);
    }

    /// <summary>Indica si el hover está suspendido (zoom o desplazamiento en curso).</summary>
    public bool IsHoverSuspended => hoverSuspendCount > 0;

    /// <summary>Puerto con hover activo, o nulo.</summary>
    public PortId? HoveredPortId => hoverActive ? hoverPort : null;

    /// <summary>Puerto fijado (seleccionado con clic o desde <c>Ctrl+K</c>), o nulo.</summary>
    public PortId? PinnedPortId => pinnedPort;

    /// <summary>
    /// Fija (o suelta con nulo) un puerto: queda resaltado con su pareja y con un marco de acento de 2 px que no
    /// desaparece al retirar el puntero ni con <see cref="ClearAllPortHighlights"/>. O(1) por el índice de chasis.
    /// </summary>
    public void SetPinnedPort(PortId? id)
    {
        if (id is PortId requested && !portIndex.ContainsKey(requested))
        {
            id = null;
        }

        var previous = pinnedPort;
        var previousPartner = previous is PortId p ? GetPartner(p) : null;
        pinnedPort = id;
        if (previous is PortId old && old != id)
        {
            if (old != hoverPort && old != hoverPartner)
            {
                SetPortHighlight(old, false);
            }

            if (previousPartner is PortId oldPartner && oldPartner != hoverPort && oldPartner != hoverPartner && oldPartner != id)
            {
                SetPortHighlight(oldPartner, false);
            }
        }

        if (id is PortId current)
        {
            SetPortHighlight(current, true);
            if (GetPartner(current) is PortId partner)
            {
                SetPortHighlight(partner, true);
            }
        }

        UpdatePinMarker();
    }

    /// <summary>Recoloca el marco del puerto fijado (tras reconstruir el lienzo o cargar su chasis).</summary>
    public void UpdatePinMarker()
    {
        if (pinMarkerPendingChassis is not null)
        {
            pinMarkerPendingChassis.Loaded -= OnPinnedChassisLoaded;
            pinMarkerPendingChassis = null;
        }

        if (pinnedPort is not PortId id || !portIndex.TryGetValue(id, out var chassis))
        {
            pinMarker.Visibility = Visibility.Collapsed;
            return;
        }

        if (!TryGetPortBoundsInCanvas(id, out var bounds))
        {
            // Celdas aún sin construir: se recoloca cuando el chasis se cargue.
            pinMarker.Visibility = Visibility.Collapsed;
            pinMarkerPendingChassis = chassis;
            chassis.Loaded += OnPinnedChassisLoaded;
            return;
        }

        SetLeft(pinMarker, bounds.X - PinMarkerInflate);
        SetTop(pinMarker, bounds.Y - PinMarkerInflate);
        pinMarker.Width = bounds.Width + (PinMarkerInflate * 2);
        pinMarker.Height = bounds.Height + (PinMarkerInflate * 2);
        pinMarker.Visibility = Visibility.Visible;
    }

    // El chasis construye sus celdas en su propio Loaded (suscrito antes): ahora sí se puede resaltar y medir.
    private void OnPinnedChassisLoaded(object sender, RoutedEventArgs e) => SetPinnedPort(pinnedPort);

    private PortId? GetPartner(PortId id) =>
        traces.TryGetValue(id, out var trace)
        && (trace.PatchPanelPortId ?? trace.PatchedDevicePortId) is PortId partner
        && portIndex.ContainsKey(partner)
            ? partner
            : null;

    private bool IsPinnedOrPartner(PortId id) =>
        pinnedPort is PortId pinned && (pinned == id || GetPartner(pinned) == id);

    private PortBrushPalette Palette => palette ??= PortBrushPalette.Resolve(this);

    /// <summary>Carga un rack con sus trazas: asigna <see cref="Traces"/> y después <see cref="Rack"/>.</summary>
    public void Load(RackDetailDto rack, IReadOnlyDictionary<PortId, PortTraceDto> traces)
    {
        ArgumentNullException.ThrowIfNull(rack);
        ArgumentNullException.ThrowIfNull(traces);
        Traces = traces;
        Rack = rack;
    }

    /// <summary>Busca la traza precalculada de un puerto (O(1), sin llamadas a servicios).</summary>
    public bool TryGetTrace(PortId id, [NotNullWhen(true)] out PortTraceDto? trace) => traces.TryGetValue(id, out trace);

    /// <summary>Chasis que contiene <paramref name="id"/>, o nulo.</summary>
    public ChassisBase? GetChassisForPort(PortId id) => portIndex.TryGetValue(id, out var chassis) ? chassis : null;

    /// <summary>Chasis de un equipo, o nulo.</summary>
    public ChassisBase? GetChassis(DeviceId id) => deviceIndex.TryGetValue(id, out var slot) ? slot.Chassis : null;

    /// <summary>
    /// Ancla del tooltip de un puerto, o nulo si no está en este rack. En el Plan B (ADR-002 §7) es el chasis
    /// que lo contiene; el rectángulo del puerto lo da <see cref="TryGetPortBounds"/>.
    /// </summary>
    public FrameworkElement? GetPortVisual(PortId id) => portIndex.TryGetValue(id, out var chassis) ? chassis.GetPortVisual(id) : null;

    /// <summary>Rectángulo del puerto en coordenadas de su chasis (<see cref="GetPortVisual"/>).</summary>
    public bool TryGetPortBounds(PortId id, out Windows.Foundation.Rect bounds)
    {
        if (portIndex.TryGetValue(id, out var chassis))
        {
            return chassis.TryGetPortBounds(id, out bounds);
        }

        bounds = Windows.Foundation.Rect.Empty;
        return false;
    }

    /// <summary>
    /// Rectángulo de un puerto en coordenadas del lienzo (sin zoom). Falso si el puerto no está en este rack o su
    /// chasis aún no ha construido las celdas (se construyen al cargar el chasis). Lo usa el salto de <c>Ctrl+K</c>
    /// (ORC-201) para centrar el puerto en el <c>ScrollViewer</c>.
    /// </summary>
    public bool TryGetPortBoundsInCanvas(PortId id, out Windows.Foundation.Rect bounds)
    {
        if (portIndex.TryGetValue(id, out var chassis) && chassis.IsLoaded && chassis.TryGetPortBounds(id, out var local))
        {
            bounds = new Windows.Foundation.Rect(GetLeft(chassis) + local.X, GetTop(chassis) + local.Y, local.Width, local.Height);
            return true;
        }

        bounds = Windows.Foundation.Rect.Empty;
        return false;
    }

    /// <summary>Rectángulo de un equipo en coordenadas del lienzo (sin zoom), o falso si no está en este rack.</summary>
    public bool TryGetDeviceBoundsInCanvas(DeviceId id, out Windows.Foundation.Rect bounds)
    {
        if (deviceIndex.TryGetValue(id, out var slot))
        {
            var width = slot.Chassis.ActualWidth > 0 ? slot.Chassis.ActualWidth : (double.IsNaN(slot.Chassis.Width) ? 0 : slot.Chassis.Width);
            bounds = new Windows.Foundation.Rect(GetLeft(slot.Chassis), slot.Top, Math.Max(0, width), slot.Bottom - slot.Top);
            return true;
        }

        bounds = Windows.Foundation.Rect.Empty;
        return false;
    }

    /// <summary>Activa o desactiva el resaltado de un puerto (O(1) por el índice de chasis).</summary>
    public void SetPortHighlight(PortId id, bool on)
    {
        if (!portIndex.TryGetValue(id, out var chassis))
        {
            return;
        }

        chassis.SetPortHighlight(id, on);
        if (on)
        {
            highlightedPorts.Add(id);
        }
        else
        {
            highlightedPorts.Remove(id);
        }
    }

    /// <summary>
    /// Quita todos los resaltados (puerto de hover, pareja y los puestos con <see cref="SetPortHighlight"/>)
    /// y olvida el puerto de hover. Lo llama quien cierra el tooltip (p. ej. al vencer los 80 ms).
    /// </summary>
    public void ClearAllPortHighlights()
    {
        foreach (var id in highlightedPorts)
        {
            if (portIndex.TryGetValue(id, out var chassis))
            {
                chassis.SetPortHighlight(id, false);
            }
        }

        highlightedPorts.Clear();
        hoverPort = null;
        hoverPartner = null;

        // ORC-206: el puerto fijado (y su pareja) conservan el resaltado.
        if (pinnedPort is PortId pinned && portIndex.ContainsKey(pinned))
        {
            SetPortHighlight(pinned, true);
            if (GetPartner(pinned) is PortId pinnedPartner)
            {
                SetPortHighlight(pinnedPartner, true);
            }
        }
        if (!hoverActive)
        {
            hoverAnchor = null;
            hoverAnchorBounds = null;
        }
    }

    /// <summary>
    /// Suspende el hover (zoom o desplazamiento en curso): termina el hover activo, quita los
    /// resaltados y no abre ninguno nuevo hasta <see cref="ResumeHover"/>. Admite anidamiento.
    /// </summary>
    public void SuspendHover()
    {
        hoverSuspendCount++;
        if (hoverSuspendCount == 1)
        {
            EndActiveHover();
            ClearAllPortHighlights();
        }
    }

    /// <summary>Reanuda el hover suspendido con <see cref="SuspendHover"/>.</summary>
    public void ResumeHover()
    {
        if (hoverSuspendCount > 0)
        {
            hoverSuspendCount--;
        }
    }

    /// <summary>
    /// Cierra la métrica <c>rack.load</c> (iniciada por la página con <see cref="PerfProbe.Begin"/>) en el
    /// primer fotograma con el lienzo cargado y todos los chasis creados (ADR-002 §9).
    /// </summary>
    public void CompleteLoadProbe(long startTimestamp)
    {
        if (!PerfProbe.IsEnabled || startTimestamp == 0)
        {
            return;
        }

        if (IsLoaded && Rack is not null)
        {
            PerfProbe.EndOnNextFrame("rack.load", startTimestamp);
        }
        else
        {
            pendingLoadProbe = startTimestamp;
        }
    }

    /// <summary>
    /// Ejecuta el mismo camino que el hover real sobre <paramref name="id"/> (barrido de M2-11, ORC-173).
    /// Mide <c>hover.handler</c> y <c>hover.frame</c>.
    /// </summary>
    internal void ProbeHover(PortId id)
    {
        if (!portIndex.TryGetValue(id, out var chassis) || !chassis.TryGetPortBounds(id, out var bounds))
        {
            Debug.WriteLine($"RackCanvas.ProbeHover: el puerto {id} no está en el rack.");
            return;
        }

        // Mismo camino que el hit-testing de ChassisBase: ancla = chasis, AnchorBounds = celda del puerto.
        HandleHoverStarted(new PortHoverEventArgs(id, chassis, bounds));
    }

    /// <summary>Indica si el puerto está resaltado (verificación funcional de M2-11, ORC-173).</summary>
    internal bool IsPortHighlighted(PortId id) => highlightedPorts.Contains(id);

    private static void OnRackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((RackCanvas)d).Rebuild();

    private static void OnTracesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var canvas = (RackCanvas)d;
        canvas.traces = e.NewValue as IReadOnlyDictionary<PortId, PortTraceDto> ?? EmptyTraces;
    }

    private static void OnSelectedDeviceIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((RackCanvas)d).UpdateSelectionBorder();

    private static double GetDeviceTop(RackDetailDto rack, RackDeviceDto device) =>
        RackFrame.HeaderPx + ((rack.HeightU - (device.PositionU + device.HeightU - 1)) * ChassisBase.RackUnitHeight);

    private void Rebuild()
    {
        ResetForRebuild();

        var rack = Rack;
        if (rack is null)
        {
            Width = 0;
            Height = 0;
            return;
        }

        var buildStart = PerfProbe.Begin("rack.load.build");

        // Una sola resolución de tokens para todos los chasis (cada uno la comprueba al cargarse).
        var chassisPalette = PortBrushPalette.ResolveShared(this);

        var heightU = Math.Max(0, rack.HeightU);
        Width = RackFrame.GetTotalWidth();
        Height = RackFrame.GetTotalHeight(heightU);

        var placed = SelectPlaceableDevices(rack.Devices, heightU, out var occupied);
        AddFrame(heightU, occupied);
        foreach (var device in placed)
        {
            AddChassis(rack, device, chassisPalette);
        }

        ReleaseUnusedParkedChassis();
        AddOverlays();

        // ORC-206: el puerto fijado sobrevive a la reconstrucción si sigue en el rack (refresco en vivo).
        SetPinnedPort(pinnedPort);

        PerfProbe.End("rack.load.build", buildStart);
        TryCompletePendingLoadProbe();
    }

    /// <summary>
    /// Saca los chasis del lienzo y los aparca para reutilizarlos (OPT-B3 · ORC-240). La página lo llama al salir
    /// (<c>OnNavigatedFrom</c>), de modo que volver a abrir el mismo rack no recrea los frontales que no han cambiado.
    /// El lienzo queda vacío hasta la siguiente asignación de <see cref="Rack"/>.
    /// </summary>
    public void ParkChassisForReuse() => ResetForRebuild();

    /// <summary>
    /// Cierra el hover activo, limpia resaltados, aparca los chasis (para reutilizarlos en la siguiente construcción),
    /// vacía el lienzo y suelta la espera pendiente del marcador fijado.
    /// </summary>
    private void ResetForRebuild()
    {
        EndActiveHover();
        ClearAllPortHighlights();
        ParkChassis();
        DetachChassis();
        Children.Clear();
        if (pinMarkerPendingChassis is not null)
        {
            pinMarkerPendingChassis.Loaded -= OnPinnedChassisLoaded;
            pinMarkerPendingChassis = null;
        }
    }

    /// <summary>Aparca los chasis actuales, sustituyendo a los aparcados de un rack anterior (que se liberan).</summary>
    private void ParkChassis()
    {
        if (slots.Count == 0)
        {
            return;
        }

        ReleaseUnusedParkedChassis();
        var pool = parkedChassis ??= new Dictionary<DeviceId, ChassisBase>();
        foreach (var slot in slots)
        {
            slot.Chassis.ParkForReuse();
            pool[slot.Device.Id] = slot.Chassis;
        }
    }

    /// <summary>Chasis aparcado que dibuja exactamente el frontal de <paramref name="device"/>, o nulo.</summary>
    private static ChassisBase? TakeParkedChassis(RackDeviceDto device)
    {
        if (parkedChassis is not { Count: > 0 } pool || !pool.Remove(device.Id, out var chassis))
        {
            return null;
        }

        // Debe estar fuera de cualquier árbol (otro lienzo vivo no puede compartirlo) y con el mismo frontal.
        if (VisualTreeHelper.GetParent(chassis) is null && chassis.TryAdopt(device))
        {
            return chassis;
        }

        chassis.ReleaseParked();
        return null;
    }

    /// <summary>Libera los chasis aparcados que no se han reutilizado.</summary>
    private static void ReleaseUnusedParkedChassis()
    {
        if (parkedChassis is not { Count: > 0 } pool)
        {
            return;
        }

        foreach (var chassis in pool.Values)
        {
            chassis.ReleaseParked();
        }

        pool.Clear();
    }

    /// <summary>
    /// Filtra los equipos que caben en el rack y no se solapan (el primero en llegar gana),
    /// devolviendo también las U ocupadas.
    /// </summary>
    private static List<RackDeviceDto> SelectPlaceableDevices(
        IReadOnlyList<RackDeviceDto> devices,
        int heightU,
        out HashSet<int> occupied)
    {
        occupied = new HashSet<int>();
        var placed = new List<RackDeviceDto>(devices.Count);
        foreach (var device in devices)
        {
            var bottom = device.PositionU;
            var top = device.PositionU + device.HeightU - 1;
            if (device.HeightU < 1 || bottom < 1 || top > heightU)
            {
                Debug.WriteLine($"RackCanvas: '{device.Name}' (U{bottom}, {device.HeightU}U) no cabe en un rack de {heightU}U; se omite.");
                continue;
            }

            if (OverlapsAny(occupied, bottom, top))
            {
                Debug.WriteLine($"RackCanvas: '{device.Name}' se solapa con otro equipo en U{bottom}–U{top}; se omite.");
                continue;
            }

            for (var u = bottom; u <= top; u++)
            {
                occupied.Add(u);
            }

            placed.Add(device);
        }

        return placed;
    }

    private static bool OverlapsAny(HashSet<int> occupied, int bottom, int top)
    {
        for (var u = bottom; u <= top; u++)
        {
            if (occupied.Contains(u))
            {
                return true;
            }
        }

        return false;
    }

    private void AddFrame(int heightU, HashSet<int> occupied)
    {
        frame.Build(heightU, occupied);
        SetLeft(frame, 0);
        SetTop(frame, 0);
        Children.Add(frame);
    }

    /// <summary>Crea el chasis de un equipo, lo posiciona, engancha el hover y lo registra en los índices.</summary>
    private void AddChassis(RackDetailDto rack, RackDeviceDto device, PortBrushPalette chassisPalette)
    {
        var reused = TakeParkedChassis(device);
        var chassis = reused ?? ChassisFactory.Create(device, chassisPalette);
        var top = GetDeviceTop(rack, device);
        var height = ChassisBase.GetHeightForUnits(device.HeightU);
        SetLeft(chassis, RackFrame.RulerWidth);
        SetTop(chassis, top);

        chassis.PortHoverStarted += OnChassisPortHoverStarted;
        chassis.PortHoverEnded += OnChassisPortHoverEnded;
        Children.Add(chassis);
        if (reused is not null && IsLoaded)
        {
            // Pudo aparcarse con otro tema: se alinea ya con el del lienzo (no-op si coincide).
            reused.SyncThemeWithParent();
        }

        var slot = new ChassisSlot(device, chassis, top, top + height);
        slots.Add(slot);
        deviceIndex[device.Id] = slot;
        foreach (var port in device.Ports)
        {
            portIndex[port.Id] = chassis;
        }
    }

    /// <summary>Añade el borde de selección y el marcador de puerto fijado por encima de los chasis.</summary>
    private void AddOverlays()
    {
        Children.Add(selectionBorder);
        Children.Add(pinMarker);
        UpdateSelectionBorder();
    }

    private void DetachChassis()
    {
        foreach (var slot in slots)
        {
            slot.Chassis.PortHoverStarted -= OnChassisPortHoverStarted;
            slot.Chassis.PortHoverEnded -= OnChassisPortHoverEnded;
        }

        slots.Clear();
        deviceIndex.Clear();
        portIndex.Clear();
    }

    private void OnChassisPortHoverStarted(object? sender, PortHoverEventArgs e) => HandleHoverStarted(e);

    private void HandleHoverStarted(PortHoverEventArgs e)
    {
        if (hoverSuspendCount > 0)
        {
            return;
        }

        var id = e.PortId;
        if (hoverActive && hoverPort == id)
        {
            return;
        }

        if (hoverPort == id)
        {
            // Vuelve al mismo puerto antes de que se cierre el tooltip: el resaltado sigue puesto.
            hoverActive = true;
            hoverAnchor = e.Anchor;
            hoverAnchorBounds = e.AnchorBounds;
            PortHoverStarted?.Invoke(this, e);
            return;
        }

        var start = PerfProbe.Begin("hover.handler");

        // 1. Quita el resaltado del puerto anterior y de su pareja.
        if (hoverPort is PortId previous && !IsPinnedOrPartner(previous))
        {
            SetPortHighlight(previous, false);
        }

        if (hoverPartner is PortId previousPartner && !IsPinnedOrPartner(previousPartner))
        {
            SetPortHighlight(previousPartner, false);
        }

        // 2. Resalta el puerto nuevo.
        SetPortHighlight(id, true);

        // 3. Resalta la pareja si está en este rack.
        PortId? partner = null;
        if (traces.TryGetValue(id, out var trace))
        {
            partner = trace.PatchPanelPortId ?? trace.PatchedDevicePortId;
            if (partner is PortId partnerId && portIndex.ContainsKey(partnerId))
            {
                SetPortHighlight(partnerId, true);
            }
            else
            {
                partner = null;
            }
        }
        else
        {
            Debug.WriteLine($"RackCanvas: falta la traza del puerto {id} en el diccionario.");
        }

        hoverPort = id;
        hoverPartner = partner;
        hoverAnchor = e.Anchor;
        hoverAnchorBounds = e.AnchorBounds;
        hoverActive = true;

        PortHoverStarted?.Invoke(this, e);

        PerfProbe.End("hover.handler", start);
        PerfProbe.EndOnNextFrame("hover.frame", start);
    }

    private void OnChassisPortHoverEnded(object? sender, PortHoverEventArgs e)
    {
        if (!hoverActive || hoverPort != e.PortId)
        {
            return;
        }

        hoverActive = false;
        RaiseHoverEnded(e);
    }

    private void OnCanvasPointerExited(object sender, PointerRoutedEventArgs e) => EndActiveHover();

    private void EndActiveHover()
    {
        if (!hoverActive || hoverPort is not PortId id || hoverAnchor is null)
        {
            hoverActive = false;
            return;
        }

        hoverActive = false;
        RaiseHoverEnded(new PortHoverEventArgs(id, hoverAnchor, hoverAnchorBounds));
    }

    private void RaiseHoverEnded(PortHoverEventArgs e)
    {
        var handler = PortHoverEnded;
        if (handler is null)
        {
            // Sin tooltip que cierre con retardo: se quita el resaltado al momento.
            ClearAllPortHighlights();
            return;
        }

        handler(this, e);
    }

    private void OnCanvasTapped(object sender, TappedRoutedEventArgs e)
    {
        // Plan B: no hay un elemento por puerto; el chasis bajo el clic resuelve el puerto por hit-testing.
        var slot = FindSlotAt(e.GetPosition(this).Y);
        if (slot is null)
        {
            EmptyAreaClicked?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        var portId = slot.Chassis.HitTestPort(e.GetPosition(slot.Chassis));

        SelectedDeviceId = slot.Device.Id;
        DeviceInvoked?.Invoke(this, slot.Device.Id);

        if (portId is PortId selectedPort)
        {
            PortSelected?.Invoke(this, selectedPort);
            PortClicked?.Invoke(this, selectedPort);
        }

        e.Handled = true;
    }

    private void OnCanvasRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var position = e.GetPosition(this);
        var slot = FindSlotAt(position.Y);
        if (slot is null)
        {
            return;
        }

        var portId = slot.Chassis.HitTestPort(e.GetPosition(slot.Chassis));
        SelectedDeviceId = slot.Device.Id;
        DeviceInvoked?.Invoke(this, slot.Device.Id);
        RackContextRequested?.Invoke(this, new RackContextRequestedEventArgs(slot.Device.Id, portId, position));
        e.Handled = true;
    }

    private ChassisSlot? FindSlotAt(double y)
    {
        foreach (var slot in slots)
        {
            if (y >= slot.Top && y < slot.Bottom)
            {
                return slot;
            }
        }

        return null;
    }

    private void UpdateSelectionBorder()
    {
        if (SelectedDeviceId is DeviceId id && deviceIndex.TryGetValue(id, out var slot))
        {
            SetLeft(selectionBorder, RackFrame.RulerWidth);
            SetTop(selectionBorder, slot.Top);
            selectionBorder.Width = ChassisBase.ChassisWidth;
            selectionBorder.Height = slot.Bottom - slot.Top;
            selectionBorder.Visibility = Visibility.Visible;
        }
        else
        {
            selectionBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyPalette(PortBrushPalette p)
    {
        // Fondo transparente: el lienzo recibe los clics fuera de los puertos (fondo de chasis, U vacías).
        Background = p.Transparent;
        selectionBorder.Stroke = p.Accent;
        pinMarker.Stroke = p.Accent;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        palette = PortBrushPalette.Resolve(this);
        ApplyPalette(palette);

        // OPT-B3 · ORC-240: los chasis reutilizados toman el tema del lienzo (cada uno solo se repinta si su paleta difiere).
        foreach (var slot in slots)
        {
            slot.Chassis.SyncThemeWithParent();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (palette is null || palette.Theme != ActualTheme)
        {
            palette = PortBrushPalette.Resolve(this);
            ApplyPalette(palette);
        }

        TryCompletePendingLoadProbe();
    }

    private void TryCompletePendingLoadProbe()
    {
        if (pendingLoadProbe != 0 && IsLoaded && Rack is not null)
        {
            PerfProbe.EndOnNextFrame("rack.load", pendingLoadProbe);
            pendingLoadProbe = 0;
        }
    }

    private sealed class ChassisSlot
    {
        public ChassisSlot(RackDeviceDto device, ChassisBase chassis, double top, double bottom)
        {
            Device = device;
            Chassis = chassis;
            Top = top;
            Bottom = bottom;
        }

        public RackDeviceDto Device { get; }

        public ChassisBase Chassis { get; }

        public double Top { get; }

        public double Bottom { get; }
    }
}
