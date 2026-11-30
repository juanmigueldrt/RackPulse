using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Tipo de cambio de geometría hecho en el editor de vértices.</summary>
public enum RoomGeometryEditKind
{
    /// <summary>Se arrastró un vértice.</summary>
    MoveVertex,

    /// <summary>Se insertó un vértice en una arista.</summary>
    InsertVertex,

    /// <summary>Se eliminó un vértice.</summary>
    RemoveVertex,

    /// <summary>Se trasladó la sala completa.</summary>
    Translate,
}

/// <summary>Edición de contorno lista para guardar (o revertir).</summary>
/// <param name="Room">Sala editada (con su contorno original).</param>
/// <param name="Outline">Nuevo contorno.</param>
/// <param name="Kind">Tipo de cambio.</param>
/// <param name="Overlaps">Salas con las que solapa el nuevo contorno.</param>
public sealed record RoomGeometryEditedEventArgs(RoomDto Room, IReadOnlyList<PlanPoint> Outline, RoomGeometryEditKind Kind, IReadOnlyList<RoomDto> Overlaps)
{
    /// <summary>Forma del nuevo contorno.</summary>
    public RoomShapeKind ShapeKind => RoomGeometryHelper.ShapeOf(Outline);
}

/// <summary>
/// Modo «Editar salas / vértices» (P1 · ORC-212), capa del <see cref="FloorPlanCanvas"/>. Con una sala (no DEFAULT)
/// seleccionada muestra asas en cada vértice y puntos medios tenues (+) en cada arista:
/// arrastrar un vértice lo mueve, clic en un punto medio inserta un vértice, clic derecho o Supr sobre un vértice lo
/// elimina (si quedan ≥ 3) y arrastrar el interior traslada la sala. Durante el cambio resalta en rojo los solapes
/// (<see cref="RoomGeometryHelper.FindOverlaps"/>) y muestra el área en m². Al soltar lanza <see cref="GeometryEdited"/>
/// y espera a que la página confirme (<see cref="AcceptPending"/>) o revierta (<see cref="RevertPending"/>).
/// Inactiva no consume ningún evento.
/// </summary>
public sealed partial class RoomVertexEditLayer : FloorPlanLayer
{
    private const double HandleSize = 10;
    private const double MidpointRadius = 6;
    private const double HitRadius = 9;
    private const double DragThresholdPx = 2;

    private readonly Polygon _outline = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Miter, IsHitTestVisible = false };
    private readonly Canvas _handles = new() { IsHitTestVisible = false };
    private readonly Border _badge = new() { Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private readonly TextBlock _badgeText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private RoomDto? _room;
    private List<PlanPoint> _working = new();
    private IReadOnlyList<RoomDto> _overlaps = Array.Empty<RoomDto>();
    private int _selectedVertex = -1;
    private DragKind _drag;
    private int _dragIndex = -1;
    private PlanPoint _dragStart;
    private IReadOnlyList<PlanPoint> _dragOrigin = Array.Empty<PlanPoint>();
    private bool _dragMoved;
    private RoomGeometryEditKind _dragEditKind;
    private RoomId? _restoreSelection;

    // OPT-B1 (ORC-240): asas reutilizables (puntos medios bajo las asas de vértice, como antes), índice de solapes de las
    // demás salas creado una vez por plano y sala, y medida de la insignia cacheada por texto.
    private readonly Canvas _midpointHost = new() { IsHitTestVisible = false };
    private readonly Canvas _vertexHost = new() { IsHitTestVisible = false };
    private readonly FloorPlanVisualPool<Grid> _midpointPool;
    private readonly FloorPlanVisualPool<Rectangle> _vertexPool;
    private RoomOverlapIndex? _overlapIndex;
    private FloorPlanDto? _overlapIndexPlan;
    private RoomId _overlapIndexRoom;
    private string? _badgeMeasuredText;
    private Size _badgeDesired;

    public RoomVertexEditLayer()
    {
        IsHitTestVisible = false;
        _badge.Child = _badgeText;
        Children.Add(_outline);
        Children.Add(_handles);
        Children.Add(_badge);
        _handles.Children.Add(_midpointHost);
        _handles.Children.Add(_vertexHost);
        _midpointPool = new FloorPlanVisualPool<Grid>(_midpointHost, CreateMidpointHandle);
        _vertexPool = new FloorPlanVisualPool<Rectangle>(_vertexHost, () => new Rectangle
        {
            Width = HandleSize,
            Height = HandleSize,
            StrokeThickness = 2,
            IsHitTestVisible = false,
        });
        Loaded += (_, _) => ApplyTheme();
        Clear();
    }

    private enum DragKind
    {
        None,
        Vertex,
        Body,
    }

    /// <summary>Indica si el modo está activo.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Indica si permite editar (falso con permisos de solo lectura: solo selecciona).</summary>
    public bool IsEditable { get; set; } = true;

    /// <summary>Hay un cambio lanzado esperando a que la página lo guarde o revierta.</summary>
    public bool IsPending { get; private set; }

    /// <summary>ORC-237 · Hay un arrastre de vértice o de sala en curso (Alt no debe abrir el menú de acceso).</summary>
    public bool IsDragging => _drag != DragKind.None;

    /// <summary>Sala seleccionada, o nula.</summary>
    public RoomDto? SelectedRoom => _room;

    /// <summary>Texto de ayuda (para el banner de la página).</summary>
    public string HintText => !IsActive
        ? string.Empty
        : _room is null
            ? "Editar salas: clic en una sala para seleccionarla (Esc para salir)"
            : !IsEditable
                ? $"«{_room.Name}» · solo lectura"
                : $"«{_room.Name}» · arrastra vértices o el interior · clic en (+) inserta vértice · clic derecho / Supr borra vértice · Esc deselecciona";

    /// <summary>Cambió la selección o el estado.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Se terminó un cambio de geometría (al soltar).</summary>
    public event EventHandler<RoomGeometryEditedEventArgs>? GeometryEdited;

    /// <summary>Un cambio no era válido y se revirtió solo (polígono cruzado, &lt; 3 vértices…).</summary>
    public event EventHandler<string>? Rejected;

    /// <summary>Activa el modo (sin selección).</summary>
    public void Start()
    {
        IsActive = true;
        IsHitTestVisible = true;
        Select(null);
    }

    /// <summary>Apaga el modo y quita la selección.</summary>
    public void Stop()
    {
        IsActive = false;
        IsHitTestVisible = false;
        IsPending = false;
        _drag = DragKind.None;
        ReportSnap(null);
        Select(null);
    }

    /// <summary>Selecciona una sala (no DEFAULT) del plano, o ninguna.</summary>
    /// <param name="roomId">Sala, o nulo.</param>
    public void SelectRoom(RoomId? roomId)
    {
        if (!IsActive)
        {
            return;
        }

        Select(roomId is { } id ? _plan?.Rooms.FirstOrDefault(r => r.Id == id && !r.IsDefault) : null);
    }

    /// <summary>La página guardó el cambio: el contorno de trabajo pasa a ser el de la sala (hasta la recarga del plano).</summary>
    public void AcceptPending()
    {
        if (_room is not null && IsPending)
        {
            _room = _room with { Outline = _working.ToArray(), ShapeKind = RoomGeometryHelper.ShapeOf(_working) };
        }

        IsPending = false;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>La página descartó el cambio: vuelve al contorno original.</summary>
    public void RevertPending()
    {
        if (_room is not null)
        {
            _working = _room.Outline.ToList();
        }

        IsPending = false;
        _selectedVertex = -1;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        _plan = plan;
        IsPending = false;
        _drag = DragKind.None;
        var keep = _room?.Id ?? _restoreSelection;
        _restoreSelection = null;
        if (IsActive && keep is { } id && plan.Rooms.FirstOrDefault(r => r.Id == id && !r.IsDefault) is { } room)
        {
            Select(room);
        }
        else
        {
            Select(null);
        }
    }

    /// <summary>Recuerda la sala a seleccionar tras la próxima recarga del plano (p. ej. una sala recién creada).</summary>
    /// <param name="roomId">Sala.</param>
    public void SelectAfterReload(RoomId roomId) => _restoreSelection = roomId;

    public override void OnThemeChanged() => ApplyTheme();

    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        if (IsPending)
        {
            return true;
        }

        var props = e.GetCurrentPoint(this).Properties;
        var vertex = _room is null ? -1 : HitVertex(p);
        if (props.IsRightButtonPressed)
        {
            if (vertex >= 0 && IsEditable)
            {
                RemoveVertexAt(vertex);
            }

            return true;
        }

        if (!props.IsLeftButtonPressed)
        {
            return true;
        }

        if (_room is not null && IsEditable)
        {
            if (vertex >= 0)
            {
                BeginDrag(DragKind.Vertex, vertex, p, RoomGeometryEditKind.MoveVertex, e);
                _selectedVertex = vertex;
                Redraw();
                return true;
            }

            var mid = HitMidpoint(p);
            if (mid >= 0)
            {
                // Inserta el vértice en la arista y lo deja arrastrable en el mismo gesto.
                var midpoint = RoomGeometryHelper.EdgeMidpoints(_working)[mid];
                _working = RoomGeometryHelper.InsertVertex(_working, mid, midpoint).ToList();
                _selectedVertex = mid + 1;
                BeginDrag(DragKind.Vertex, mid + 1, p, RoomGeometryEditKind.InsertVertex, e);
                _dragOrigin = _room.Outline.ToArray();
                _dragMoved = true; // insertar ya es un cambio aunque no se mueva
                Redraw();
                return true;
            }

            if (RoomGeometryHelper.PointInPolygon(_working, p))
            {
                _selectedVertex = -1;
                BeginDrag(DragKind.Body, -1, p, RoomGeometryEditKind.Translate, e);
                Redraw();
                return true;
            }
        }

        // Selección por clic (otra sala o vacío).
        var hit = HitRoom(p);
        Select(hit);
        return true;
    }

    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        if (_drag == DragKind.None || _room is null)
        {
            return true;
        }

        var dx = p.X - _dragStart.X;
        var dy = p.Y - _dragStart.Y;
        if (!_dragMoved && Math.Abs(dx) < DragThresholdPx && Math.Abs(dy) < DragThresholdPx)
        {
            return true;
        }

        _dragMoved = true;
        // OPT-B0 (ORC-240): duración del manejador (solo RACKPULSE_PERF=1). «e» puede ser nulo en el barrido sintético.
        var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin(PerfPointerMoveMetric);
        var step = EffectiveSnapStep(e); // ORC-237: rejilla por defecto; Alt = libre.
        if (_drag == DragKind.Vertex && _dragIndex >= 0 && _dragIndex < _working.Count)
        {
            var target = Clamp(p);
            if (step > 0)
            {
                target = Clamp(RackPulse.Core.Canvas.GridSnap.Snap(target, step));
            }

            _working[_dragIndex] = target;
            ReportSnap(step > 0 ? target : null);
        }
        else if (_drag == DragKind.Body)
        {
            // ORC-233: sin límite al marco del plano; la sala puede desplazarse a coordenadas negativas.
            // ORC-237: el desplazamiento lleva el vértice 0 a la rejilla (GridSnap.SnapTranslation).
            var delta = step > 0
                ? RackPulse.Core.Canvas.GridSnap.SnapTranslation(_dragOrigin, new PlanPoint(dx, dy), step)
                : new PlanPoint(dx, dy);
            _working = RoomGeometryHelper.Translate(_dragOrigin, delta.X, delta.Y).ToList();
            ReportSnap(step > 0 && _working.Count > 0 ? _working[0] : null);
        }

        Redraw();
        RackPulse.App.Diagnostics.PerfProbe.End(PerfPointerMoveMetric, perfStart);
        return true;
    }

    /// <summary>OPT-B0 (ORC-240): métrica de <see cref="HandlePointerMoved"/> en <c>PerfProbe</c>.</summary>
    internal const string PerfPointerMoveMetric = "editor.pointermove.vertex";

    /// <summary>
    /// OPT-B0 (ORC-240) · AutoVerify: con el modo activo y una sala seleccionada, inicia el arrastre del vértice
    /// <paramref name="index"/> sin puntero real ni captura. Se termina con <see cref="EndPerfDrag"/>, que descarta el
    /// contorno de trabajo sin confirmar la edición (no persiste nada).
    /// </summary>
    /// <param name="index">Vértice.</param>
    /// <returns>Falso si no hay sala seleccionada o el índice no es válido.</returns>
    internal bool BeginPerfDrag(int index)
    {
        if (!IsActive || _room is null || index < 0 || index >= _working.Count)
        {
            return false;
        }

        _drag = DragKind.Vertex;
        _dragIndex = index;
        _dragStart = _working[index];
        _dragOrigin = _working.ToArray();
        _dragMoved = false;
        _dragEditKind = RoomGeometryEditKind.MoveVertex;
        _selectedVertex = index;
        return true;
    }

    /// <summary>OPT-B0 (ORC-240) · AutoVerify: termina el arrastre simulado y vuelve al contorno original de la sala.</summary>
    internal void EndPerfDrag()
    {
        _drag = DragKind.None;
        ReportSnap(null);
        RevertPending();
    }

    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        if (_drag != DragKind.None)
        {
            ReleasePointerCaptures();
            ReportSnap(null);
            var kind = _dragEditKind;
            var moved = _dragMoved;
            _drag = DragKind.None;
            if (moved)
            {
                Commit(kind);
            }
        }

        return true;
    }

    public override bool HandleKeyDown(VirtualKey key)
    {
        if (!IsActive)
        {
            return false;
        }

        switch (key)
        {
            case VirtualKey.Escape:
                if (_drag != DragKind.None && _room is not null)
                {
                    _drag = DragKind.None;
                    ReleasePointerCaptures();
                    ReportSnap(null);
                    _working = _room.Outline.ToList();
                    Redraw();
                }
                else if (_room is not null && !IsPending)
                {
                    Select(null);
                }
                else
                {
                    return false; // deja que la página salga del modo
                }

                return true;

            case VirtualKey.Delete:
                if (_selectedVertex >= 0 && IsEditable && !IsPending)
                {
                    RemoveVertexAt(_selectedVertex);
                    return true;
                }

                return _room is not null; // con una sala seleccionada, Supr no borra cables ni racks

            case VirtualKey.Back:
            case VirtualKey.Space:
            case VirtualKey.R:
                return true; // atajos del trazado UTP / racks desactivados en este modo
        }

        return false;
    }

    private void BeginDrag(DragKind kind, int index, PlanPoint p, RoomGeometryEditKind editKind, PointerRoutedEventArgs e)
    {
        _drag = kind;
        _dragIndex = index;
        _dragStart = p;
        _dragOrigin = _working.ToArray();
        _dragMoved = false;
        _dragEditKind = editKind;
        CapturePointer(e.Pointer);
    }

    private void RemoveVertexAt(int index)
    {
        if (_room is null)
        {
            return;
        }

        if (_working.Count <= 3)
        {
            Rejected?.Invoke(this, "Una sala necesita al menos 3 vértices.");
            return;
        }

        _working = RoomGeometryHelper.RemoveVertex(_working, index).ToList();
        _selectedVertex = -1;
        Redraw();
        Commit(RoomGeometryEditKind.RemoveVertex);
    }

    private void Commit(RoomGeometryEditKind kind)
    {
        if (_room is null)
        {
            return;
        }

        if (SameOutline(_working, _room.Outline))
        {
            Redraw();
            return;
        }

        if (!RoomGeometryHelper.IsSimplePolygon(_working) || RoomGeometryHelper.Area(_working) <= RoomGeometryHelper.Epsilon)
        {
            _working = _room.Outline.ToList();
            _selectedVertex = -1;
            Redraw();
            Rejected?.Invoke(this, "El contorno resultante se cruza consigo mismo o no tiene superficie: se ha revertido.");
            return;
        }

        IsPending = true;
        Redraw();
        GeometryEdited?.Invoke(this, new RoomGeometryEditedEventArgs(_room, _working.ToArray(), kind, _overlaps));
    }

    private void Select(RoomDto? room)
    {
        _room = room;
        _working = room?.Outline.ToList() ?? new List<PlanPoint>();
        _selectedVertex = -1;
        _drag = DragKind.None;
        Redraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private RoomDto? HitRoom(PlanPoint p)
    {
        if (_plan is null)
        {
            return null;
        }

        for (var i = _plan.Rooms.Count - 1; i >= 0; i--)
        {
            var r = _plan.Rooms[i];
            if (!r.IsDefault && RoomGeometryHelper.PointInPolygon(r.Outline, p))
            {
                return r;
            }
        }

        return null;
    }

    private int HitVertex(PlanPoint p)
    {
        for (var i = 0; i < _working.Count; i++)
        {
            if (RoomGeometryHelper.Distance(_working[i], p) <= HitRadius)
            {
                return i;
            }
        }

        return -1;
    }

    private int HitMidpoint(PlanPoint p)
    {
        var mids = RoomGeometryHelper.EdgeMidpoints(_working);
        for (var i = 0; i < mids.Count; i++)
        {
            if (RoomGeometryHelper.Distance(mids[i], p) <= HitRadius)
            {
                return i;
            }
        }

        return -1;
    }

    private void Redraw()
    {
        if (_room is null || _working.Count < 3)
        {
            Clear();
            return;
        }

        var palette = Palette;
        _overlaps = _plan is null ? Array.Empty<RoomDto>() : OverlapIndexFor(_plan, _room.Id).FindOverlaps(_working);
        var overlap = _overlaps.Count > 0;
        var stroke = overlap ? palette.LinkDown : palette.Accent;
        DrawWorkingOutline(stroke, overlap);
        _midpointPool.Begin();
        _vertexPool.Begin();
        if (IsEditable)
        {
            DrawMidpointHandles(palette, stroke);
            DrawVertexHandles(palette, stroke);
        }

        _midpointPool.End();
        _vertexPool.End();
        UpdateBadge(_room, stroke, overlap);
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Índice de solapes de las demás salas (cajas precalculadas una vez por plano y sala, no en cada
    /// PointerMoved). Mismo resultado que <c>FindOverlaps(_working, rooms sin la editada)</c>.
    /// </summary>
    private RoomOverlapIndex OverlapIndexFor(FloorPlanDto plan, RoomId roomId)
    {
        if (_overlapIndex is null || !ReferenceEquals(_overlapIndexPlan, plan) || _overlapIndexRoom != roomId)
        {
            _overlapIndex = new RoomOverlapIndex(plan.Rooms, roomId);
            _overlapIndexPlan = plan;
            _overlapIndexRoom = roomId;
        }

        return _overlapIndex;
    }

    private static Grid CreateMidpointHandle()
    {
        var dot = new Grid { Width = MidpointRadius * 2, Height = MidpointRadius * 2, Opacity = 0.55, IsHitTestVisible = false };
        dot.Children.Add(new Ellipse { StrokeThickness = 1 });
        dot.Children.Add(new TextBlock
        {
            Text = "+",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -2, 0, 0),
        });
        return dot;
    }

    private void DrawWorkingOutline(Brush stroke, bool overlap)
    {
        FloorPlanShapes.SetPoints(_outline, _working); // OPT-B1: solo si cambia.
        _outline.Stroke = stroke;
        _outline.Fill = RoomDrawingLayer.Translucent(stroke, overlap ? 0.2 : 0.12);
        _outline.Visibility = Visibility.Visible;
    }

    /// <summary>Puntos «+» en el centro de cada arista (insertar vértice).</summary>
    private void DrawMidpointHandles(PortBrushPalette palette, Brush stroke)
    {
        var n = _working.Count;
        for (var i = 0; i < n; i++)
        {
            var a = _working[i];
            var b = _working[(i + 1) % n];
            var dot = _midpointPool.Next();
            var ring = (Ellipse)dot.Children[0];
            ring.Fill = palette.Elevated;
            ring.Stroke = stroke;
            ((TextBlock)dot.Children[1]).Foreground = stroke;
            FloorPlanShapes.Place(dot, ((a.X + b.X) / 2) - MidpointRadius, ((a.Y + b.Y) / 2) - MidpointRadius);
        }
    }

    /// <summary>Asas cuadradas de los vértices (la seleccionada, rellena).</summary>
    private void DrawVertexHandles(PortBrushPalette palette, Brush stroke)
    {
        for (var i = 0; i < _working.Count; i++)
        {
            var v = _working[i];
            var selected = i == _selectedVertex;
            var handle = _vertexPool.Next();
            handle.Fill = selected ? stroke : palette.Surface;
            handle.Stroke = stroke;
            FloorPlanShapes.Place(handle, v.X - (HandleSize / 2), v.Y - (HandleSize / 2));
        }
    }

    /// <summary>Área y aviso de solape, sobre el contorno.</summary>
    private void UpdateBadge(RoomDto room, Brush stroke, bool overlap)
    {
        var pxPerM = _plan?.PxPerMeter ?? 0;
        var area = RoomGeometryHelper.Area(_working);
        var text = pxPerM > 0
            ? string.Create(CultureInfo.CurrentCulture, $"{room.Name} · {area / (pxPerM * pxPerM):0.#} m²")
            : string.Create(CultureInfo.CurrentCulture, $"{room.Name} · {area:0} px²");
        if (overlap)
        {
            text += _overlaps.Count == 1 ? $" · ⚠ solapa con «{_overlaps[0].Name}»" : $" · ⚠ solapa con {_overlaps.Count} salas";
        }
        else if (IsPending)
        {
            text += " · guardando…";
        }

        _badge.BorderBrush = stroke;
        _badge.Visibility = Visibility.Visible;

        // OPT-B1 (ORC-240): solo se vuelve a medir si cambia el texto.
        if (!string.Equals(_badgeMeasuredText, text, StringComparison.Ordinal))
        {
            _badgeText.Text = text;
            _badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _badgeDesired = _badge.DesiredSize;
            _badgeMeasuredText = text;
        }

        var box = RoomGeometryHelper.ComputeBoundingBox(_working);
        FloorPlanShapes.Place(_badge, box.X + (box.Width / 2) - (_badgeDesired.Width / 2), box.Y - _badgeDesired.Height - 8);
    }

    private void Clear()
    {
        _midpointPool.HideAll();
        _vertexPool.HideAll();
        _outline.Visibility = Visibility.Collapsed;
        _badge.Visibility = Visibility.Collapsed;
        _overlaps = Array.Empty<RoomDto>();
    }

    // ORC-233 (lienzo infinito): ya no se acota a [0, PlanWidthPx] × [0, PlanHeightPx]; solo se sanea
    // (no finitos → 0, |v| ≤ PlanCoordinates.MaxAbs), así se puede dibujar/editar en coordenadas negativas.
    private static PlanPoint Clamp(PlanPoint p) => PlanCoordinates.Sanitize(new PlanPoint(p.X, p.Y));

    private static bool SameOutline(IReadOnlyList<PlanPoint> a, IReadOnlyList<PlanPoint> b) =>
        a.Count == b.Count && a.Zip(b).All(t => Math.Abs(t.First.X - t.Second.X) < 0.01 && Math.Abs(t.First.Y - t.Second.Y) < 0.01);

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void ApplyTheme()
    {
        _palette = PortBrushPalette.Resolve(this);
        _badge.Background = _palette.Elevated;
        _badgeText.Foreground = _palette.TextPrimary;
        _badgeText.FontFamily = _palette.MonoFont;
        _badgeMeasuredText = null; // OPT-B1: la fuente pudo cambiar; se vuelve a medir.
        Redraw();
    }
}
