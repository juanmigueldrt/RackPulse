using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Petición de girar un grupo de salas (al soltar el asa de giro).</summary>
public sealed class RoomRotationRequestedEventArgs : EventArgs
{
    public RoomRotationRequestedEventArgs(IReadOnlyList<RoomId> roomIds, double angleDeg, PlanPoint pivot)
    {
        RoomIds = roomIds ?? Array.Empty<RoomId>();
        AngleDeg = angleDeg;
        Pivot = pivot;
    }

    /// <summary>Salas a girar.</summary>
    public IReadOnlyList<RoomId> RoomIds { get; }

    /// <summary>Ángulo en grados (positivo = horario en pantalla).</summary>
    public double AngleDeg { get; }

    /// <summary>Pivote del giro.</summary>
    public PlanPoint Pivot { get; }
}

/// <summary>Cambió la vista previa del giro (la página atenúa las salas originales con <see cref="DimmedRoomIds"/>).</summary>
public sealed class RoomRotationPreviewChangedEventArgs : EventArgs
{
    public RoomRotationPreviewChangedEventArgs(bool isActive, double angleDeg, IReadOnlyCollection<RoomId> dimmedRoomIds)
    {
        IsActive = isActive;
        AngleDeg = angleDeg;
        DimmedRoomIds = dimmedRoomIds ?? Array.Empty<RoomId>();
    }

    /// <summary>Hay vista previa activa.</summary>
    public bool IsActive { get; }

    /// <summary>Ángulo de la vista previa (0 si no está activa).</summary>
    public double AngleDeg { get; }

    /// <summary>Salas originales a atenuar.</summary>
    public IReadOnlyCollection<RoomId> DimmedRoomIds { get; }
}

/// <summary>
/// Giro interactivo de salas (ORC-234), capa del <see cref="FloorPlanCanvas"/>. Sobre la caja envolvente de
/// <see cref="RoomSelectionModel"/> muestra un asa de giro; al arrastrarla gira el grupo alrededor del pivote común
/// (Shift ajusta a 15°) con una vista previa en tiempo real calculada con <see cref="RoomRotationPlanner.Preview"/>
/// (salas fantasma, racks, rosetas y cables recalculados) y un HUD de grados de tamaño constante en pantalla. Al soltar
/// lanza <see cref="RotationRequested"/>; <c>Esc</c> cancela.
/// </summary>
public sealed partial class RoomRotationLayer : FloorPlanLayer
{
    /// <summary>Longitud del tallo del asa (px de pantalla) desde el centro del frente.</summary>
    internal const double StemPx = 28.0;
    private const double HandleRadiusPx = 7.0;
    private const double HandleHitRadiusPx = 12.0;
    private const double MinAngleDeg = 0.05;

    private static readonly IReadOnlyList<IReadOnlyList<PlanPoint>> NoOutlines = Array.Empty<IReadOnlyList<PlanPoint>>();

    private readonly RoomSelectionModel _selection;
    private readonly Canvas _ghosts = new() { IsHitTestVisible = false };
    private readonly Canvas _guides = new() { IsHitTestVisible = false };
    private readonly Canvas _handle = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border _hud = new()
    {
        Padding = new Thickness(8, 3, 8, 3),
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1.5),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _hudAngle = new() { FontSize = 14, FontWeight = FontWeights.Bold };
    private readonly TextBlock _hudHint = new() { FontSize = 10, Visibility = Visibility.Collapsed };
    private readonly ScaleTransform _hudScale = new() { ScaleX = 1, ScaleY = 1 };
    private PortBrushPalette? _palette;
    private double _zoom = 1.0;
    private bool _isRotationEnabled = true;
    private bool _isDragging;
    private bool _snapping;
    private PlanPoint _dragPivot;
    private PlanPoint _dragStart;
    private PlanPoint? _cursor;

    // OPT-B1 (ORC-240): formas reutilizables por índice (una sub-capa por tipo para conservar el orden Z original:
    // salas, cables, racks, rosetas y nombres), guías y asas creadas una sola vez, sesión de giro y HUD cacheados.
    private const double OutletGhostRadius = 7;
    private readonly Canvas _ghostRooms = new() { IsHitTestVisible = false };
    private readonly Canvas _ghostCables = new() { IsHitTestVisible = false };
    private readonly Canvas _ghostRacks = new() { IsHitTestVisible = false };
    private readonly Canvas _ghostOutlets = new() { IsHitTestVisible = false };
    private readonly Canvas _ghostLabels = new() { IsHitTestVisible = false };
    private readonly FloorPlanVisualPool<Polygon> _roomPool;
    private readonly FloorPlanVisualPool<Polyline> _cablePool;
    private readonly FloorPlanVisualPool<Rectangle> _rackPool;
    private readonly FloorPlanVisualPool<Ellipse> _outletPool;
    private readonly FloorPlanVisualPool<Border> _labelPool;
    private readonly Line _referenceRadius = new() { Opacity = 0.6, IsHitTestVisible = false, StrokeDashArray = FloorPlanBrushCache.Dash(2, 3) };
    private readonly Line _currentRadius = new() { IsHitTestVisible = false, StrokeDashArray = FloorPlanBrushCache.Dash(3, 3) };
    private readonly RotationHandleVisual _rotatedHandle;
    private readonly Line _pivotCrossH = new() { IsHitTestVisible = false };
    private readonly Line _pivotCrossV = new() { IsHitTestVisible = false };
    private readonly Ellipse _pivotDot = new() { IsHitTestVisible = false };
    private readonly RotationHandleVisual _restHandle;
    private RoomRotationSession? _session;
    private IReadOnlyList<RoomId>? _sessionIds;
    private HashSet<RoomId>? _sessionIdSet;
    private string? _hudText;
    private double _hudRounded = double.NaN;
    private string? _snapHint;
    private double _hudMeasuredZoom = double.NaN;
    private Size _hudDesired;

    public RoomRotationLayer(RoomSelectionModel selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        _selection = selection;
        IsHitTestVisible = false;

        var stack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 0 };
        stack.Children.Add(_hudAngle);
        stack.Children.Add(_hudHint);
        _hud.Child = stack;
        _hud.RenderTransform = _hudScale;
        AutomationProperties.SetName(_handle, UiText.Get("FloorPlanEditor_RotateHandleName", "Asa de rotación"));

        Children.Add(_ghosts);
        Children.Add(_guides);
        Children.Add(_handle);
        Children.Add(_hud);

        // OPT-B1 (ORC-240): sub-capas y formas persistentes.
        _ghosts.Children.Add(_ghostRooms);
        _ghosts.Children.Add(_ghostCables);
        _ghosts.Children.Add(_ghostRacks);
        _ghosts.Children.Add(_ghostOutlets);
        _ghosts.Children.Add(_ghostLabels);
        _roomPool = new FloorPlanVisualPool<Polygon>(_ghostRooms, () => new Polygon { StrokeLineJoin = PenLineJoin.Miter, IsHitTestVisible = false });
        _cablePool = new FloorPlanVisualPool<Polyline>(_ghostCables, () => new Polyline
        {
            StrokeDashArray = FloorPlanBrushCache.Dash(4, 3),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        });
        _rackPool = new FloorPlanVisualPool<Rectangle>(_ghostRacks, () => new Rectangle
        {
            RadiusX = 3,
            RadiusY = 3,
            IsHitTestVisible = false,
            RenderTransform = new RotateTransform(),
        });
        _outletPool = new FloorPlanVisualPool<Ellipse>(_ghostOutlets, () => new Ellipse
        {
            Width = OutletGhostRadius * 2,
            Height = OutletGhostRadius * 2,
            IsHitTestVisible = false,
        });
        _labelPool = new FloorPlanVisualPool<Border>(_ghostLabels, () =>
        {
            var text = new TextBlock { FontWeight = FontWeights.SemiBold, IsHitTestVisible = false };
            return new Border { IsHitTestVisible = false, Child = text, Tag = new GhostLabelState(text) };
        });
        _guides.Children.Add(_referenceRadius);
        _guides.Children.Add(_currentRadius);
        _rotatedHandle = new RotationHandleVisual(_guides);
        _guides.Children.Add(_pivotCrossH);
        _guides.Children.Add(_pivotCrossV);
        _guides.Children.Add(_pivotDot);
        _restHandle = new RotationHandleVisual(_handle);
        _ghosts.Visibility = Visibility.Collapsed;
        _guides.Visibility = Visibility.Collapsed;

        _selection.Changed += OnSelectionChanged;
        Loaded += (_, _) => ApplyTheme();
    }

    /// <summary>Muestra el asa y permite girar (falso con permisos de solo lectura u otra herramienta activa).</summary>
    public bool IsRotationEnabled
    {
        get => _isRotationEnabled;
        set
        {
            if (_isRotationEnabled == value)
            {
                return;
            }

            _isRotationEnabled = value;
            if (!value)
            {
                CancelDrag();
                ClearPreview();
            }

            RenderHandle();
        }
    }

    /// <summary>Zoom actual del visor: trazos, asa y HUD se escalan para mantener tamaño constante en pantalla.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1.0;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                Rerender();
            }
        }
    }

    /// <summary>El asa de giro está visible (hay selección con caja no degenerada y el giro está habilitado).</summary>
    public bool IsHandleVisible =>
        _isRotationEnabled && _selection.HasSelection && _selection.Bounds.Width > 0 && _selection.Bounds.Height > 0;

    /// <summary>Hay una vista previa de giro en pantalla.</summary>
    public bool IsPreviewActive { get; private set; }

    /// <summary>Ángulo de la vista previa (grados, positivo = horario).</summary>
    public double PreviewAngle { get; private set; }

    /// <summary>Pivote de la vista previa.</summary>
    public PlanPoint PreviewPivot { get; private set; }

    /// <summary>
    /// ORC-237 · Posición actual del asa (px de mundo): en reposo, el centro del frente + tallo hacia fuera
    /// (<see cref="RoomRotationMath.FrontAnchor"/>); durante la vista previa, esa posición girada alrededor del pivote.
    /// </summary>
    public PlanPoint CurrentHandlePosition =>
        IsPreviewActive ? RoomRotationMath.RotatePoint(HandleCenter(), PreviewPivot, PreviewAngle) : HandleCenter();

    /// <summary>ORC-237 · Centro del frente (inicio del tallo) en reposo.</summary>
    public PlanPoint FrontEdgeMid => RoomRotationMath.FrontAnchor(_selection.SelectedRooms).EdgeMid;

    /// <summary>Contornos girados de las salas de la vista previa.</summary>
    public IReadOnlyList<IReadOnlyList<PlanPoint>> PreviewOutlines { get; private set; } = NoOutlines;

    /// <summary>Se soltó el asa con un giro no trivial.</summary>
    public event EventHandler<RoomRotationRequestedEventArgs>? RotationRequested;

    /// <summary>Se activó, actualizó o quitó la vista previa.</summary>
    public event EventHandler<RoomRotationPreviewChangedEventArgs>? PreviewChanged;

    /// <summary>Muestra la vista previa del giro de la selección actual (p. ej. desde el diálogo de giro numérico).</summary>
    /// <param name="angleDeg">Ángulo en grados.</param>
    public void BeginPreview(double angleDeg)
    {
        if (_selection.Plan is null || !_selection.HasSelection)
        {
            ClearPreview();
            return;
        }

        if (!_isDragging)
        {
            _cursor = null;
            _snapping = false;
            PreviewPivot = _selection.Pivot;
        }

        UpdatePreview(angleDeg, _cursor);
    }

    /// <summary>Quita la vista previa.</summary>
    public void ClearPreview()
    {
        var wasActive = IsPreviewActive;
        IsPreviewActive = false;
        PreviewAngle = 0;
        PreviewOutlines = NoOutlines;
        _cursor = null;
        _ghosts.Visibility = Visibility.Collapsed; // OPT-B1: se ocultan (las formas se reutilizan en la siguiente vista previa).
        _guides.Visibility = Visibility.Collapsed;
        _session = null;
        _sessionIds = null;
        _sessionIdSet = null;
        _hud.Visibility = Visibility.Collapsed;
        RenderHandle();
        if (wasActive)
        {
            PreviewChanged?.Invoke(this, new RoomRotationPreviewChangedEventArgs(false, 0, Array.Empty<RoomId>()));
        }
    }

    /// <summary>Esc: cancela el arrastre y/o la vista previa.</summary>
    /// <returns>Verdadero si consumió la tecla.</returns>
    public bool HandleEscape()
    {
        if (!_isDragging && !IsPreviewActive)
        {
            return false;
        }

        CancelDrag();
        ClearPreview();
        return true;
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        CancelDrag();
        _selection.SetPlan(plan);
        ClearPreview();
        RenderHandle();
    }

    /// <inheritdoc />
    public override void OnThemeChanged() => ApplyTheme();

    // ===================================================================== Entrada

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsHandleVisible || _selection.Plan is null || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            return false;
        }

        if (RoomGeometryHelper.Distance(p, CurrentHandlePosition) > HandleHitRadiusPx / _zoom)
        {
            return false;
        }

        _isDragging = true;
        _dragPivot = _selection.Pivot;
        _dragStart = p;
        _snapping = false;
        PreviewPivot = _dragPivot;
        CapturePointer(e.Pointer);
        UpdatePreview(0, p);
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return false;
        }

        // OPT-B0 (ORC-240): duración del manejador (solo RACKPULSE_PERF=1). «e» puede ser nulo en el barrido sintético.
        var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin(PerfPointerMoveMetric);
        var deg = RoomRotationMath.DragDelta(_dragPivot, _dragStart, p);
        _snapping = e?.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) == true;
        if (_snapping)
        {
            deg = RoomRotationMath.Snap(deg, RoomRotationMath.SnapStepDeg);
        }

        UpdatePreview(deg, p);
        RackPulse.App.Diagnostics.PerfProbe.End(PerfPointerMoveMetric, perfStart);
        return true;
    }

    /// <summary>OPT-B0 (ORC-240): métrica de <see cref="HandlePointerMoved"/> en <c>PerfProbe</c>.</summary>
    internal const string PerfPointerMoveMetric = "editor.pointermove.rotation";

    /// <summary>
    /// OPT-B0 (ORC-240) · AutoVerify: inicia un arrastre del asa sin puntero real ni captura (vista previa, no persiste).
    /// Los movimientos se simulan con <see cref="HandlePointerMoved"/> y un evento nulo; se termina con
    /// <see cref="EndPerfDrag"/>, que nunca pide el giro.
    /// </summary>
    /// <param name="start">Punto de inicio del arrastre (px de mundo).</param>
    /// <returns>Falso si no hay selección.</returns>
    internal bool BeginPerfDrag(PlanPoint start)
    {
        if (_selection.Plan is null || !_selection.HasSelection)
        {
            return false;
        }

        _isDragging = true;
        _dragPivot = _selection.Pivot;
        _dragStart = start;
        _snapping = false;
        PreviewPivot = _dragPivot;
        UpdatePreview(0, start);
        return true;
    }

    /// <summary>OPT-B0 (ORC-240) · AutoVerify: cancela el arrastre simulado y quita la vista previa.</summary>
    internal void EndPerfDrag()
    {
        CancelDrag();
        ClearPreview();
    }

    /// <inheritdoc />
    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_isDragging)
        {
            return false;
        }

        _isDragging = false;
        ReleasePointerCaptures();
        var finalDeg = PreviewAngle;
        var ids = _selection.Selected.ToArray();
        var pivot = _dragPivot;
        _snapping = false;
        ClearPreview();
        if (Math.Abs(finalDeg) >= MinAngleDeg && ids.Length > 0)
        {
            RotationRequested?.Invoke(this, new RoomRotationRequestedEventArgs(ids, finalDeg, pivot));
        }

        return true;
    }

    // ===================================================================== Estado

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_isDragging || IsPreviewActive)
        {
            // La selección cambió bajo la vista previa: deja de ser válida.
            CancelDrag();
            ClearPreview();
            return;
        }

        RenderHandle();
    }

    private void CancelDrag()
    {
        if (_isDragging)
        {
            _isDragging = false;
            ReleasePointerCaptures();
        }

        _snapping = false;
    }

    /// <summary>
    /// ORC-237 · Asa en el centro del frente: <c>EdgeMid + OutwardUnit · (StemPx / zoom)</c> (sustituye al centro superior
    /// de la AABB de ORC-234; con grupos de ángulos mixtos <c>FrontAnchor</c> vuelve a la AABB).
    /// </summary>
    private PlanPoint HandleCenter()
    {
        var anchor = RoomRotationMath.FrontAnchor(_selection.SelectedRooms);
        var stem = StemPx / _zoom;
        return new PlanPoint(anchor.EdgeMid.X + (anchor.OutwardUnit.X * stem), anchor.EdgeMid.Y + (anchor.OutwardUnit.Y * stem));
    }

    private void Rerender()
    {
        if (IsPreviewActive)
        {
            UpdatePreview(PreviewAngle, _cursor);
        }
        else
        {
            RenderHandle();
        }
    }

    // ===================================================================== Pintado

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void ApplyTheme()
    {
        _palette = PortBrushPalette.Resolve(this);
        _hud.Background = _palette.Elevated;
        _hud.BorderBrush = _palette.Accent;
        _hudAngle.Foreground = _palette.TextPrimary;
        _hudAngle.FontFamily = _palette.MonoFont;
        _hudHint.Foreground = _palette.TextSecondary;
        _hudHint.FontFamily = _palette.UiFont;
        _hudMeasuredZoom = double.NaN; // OPT-B1: la fuente pudo cambiar; se vuelve a medir.
        Rerender();
    }

    private void RenderHandle()
    {
        if (!IsHandleVisible || IsPreviewActive)
        {
            _handle.Visibility = Visibility.Collapsed;
            return;
        }

        _restHandle.Update(FrontEdgeMid, HandleCenter(), Palette, _zoom);
        _handle.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Sesión de giro (pertenencia de racks/rosetas/cables precalculada) para el plano y la selección
    /// actuales; se reutiliza en todos los fotogramas del arrastre.
    /// </summary>
    private RoomRotationSession SessionFor(FloorPlanDto plan, IReadOnlyList<RoomId> selectedIds)
    {
        if (_session is null || !ReferenceEquals(_session.Plan, plan) || !ReferenceEquals(_sessionIds, selectedIds))
        {
            _session = new RoomRotationSession(plan, selectedIds);
            _sessionIds = selectedIds;
            _sessionIdSet = new HashSet<RoomId>(selectedIds);
        }

        return _session;
    }

    private void UpdatePreview(double deg, PlanPoint? cursor)
    {
        var plan = _selection.Plan;
        if (plan is null || !_selection.HasSelection || !double.IsFinite(deg))
        {
            ClearPreview();
            return;
        }

        var pivot = PreviewPivot;
        var selectedIds = _selection.Selected;
        var session = SessionFor(plan, selectedIds);
        var preview = session.Preview(deg, pivot);
        var palette = Palette;
        var ids = _sessionIdSet!;

        // OPT-B1 (ORC-240): las formas se reutilizan por índice (sin Children.Clear ni new por PointerMoved).
        _ghosts.Visibility = Visibility.Visible;
        _guides.Visibility = Visibility.Visible;

        // 1) Salas fantasma.
        var (outlines, labels) = DrawGhostRooms(preview, ids, palette);

        // 3) Cables recalculados (solo los que cambian), racks y rosetas que giran con el grupo.
        DrawGhostCables(plan, preview, palette);
        DrawGhostRacks(plan, preview, session, palette);
        DrawGhostOutlets(plan, preview, session, palette);

        // 2) Nombres en el nuevo centroide (encima de racks y cables).
        DrawLabels(labels, pivot, palette);

        // 4) Pivote, asa girada y radio punteado hasta el asa (o el cursor al arrastrar).
        var rotatedHandle = DrawPivotAndRadius(pivot, deg, cursor, palette);

        // 5) HUD de grados, tamaño constante en pantalla.
        UpdateHud(deg, cursor, rotatedHandle);

        _cursor = cursor;
        PreviewOutlines = outlines;
        var changed = !IsPreviewActive || Math.Abs(PreviewAngle - deg) > 1e-9;
        IsPreviewActive = true;
        PreviewAngle = deg;
        if (changed)
        {
            PreviewChanged?.Invoke(this, new RoomRotationPreviewChangedEventArgs(true, deg, selectedIds.ToArray()));
        }
    }

    /// <summary>Salas fantasma (contorno girado); devuelve sus contornos y la posición de sus nombres (centroide).</summary>
    private (List<IReadOnlyList<PlanPoint>> Outlines, List<(string Name, PlanPoint At)> Labels) DrawGhostRooms(
        FloorPlanDto preview, HashSet<RoomId> ids, PortBrushPalette palette)
    {
        var z = _zoom;
        var outlines = new List<IReadOnlyList<PlanPoint>>(ids.Count);
        var labels = new List<(string Name, PlanPoint At)>(ids.Count);
        var ghostFill = RoomDrawingLayer.Translucent(palette.Accent, 0.22);
        _roomPool.Begin();
        foreach (var room in preview.Rooms)
        {
            if (!ids.Contains(room.Id) || !RoomSelectionModel.IsSelectable(room))
            {
                continue;
            }

            outlines.Add(room.Outline);
            var polygon = _roomPool.Next();
            polygon.Fill = ghostFill;
            polygon.Stroke = palette.Accent;
            polygon.StrokeThickness = 2.5 / z;
            FloorPlanShapes.SetPoints(polygon, room.Outline);
            labels.Add((room.Name, RoomRotationMath.Centroid(room.Outline)));
        }

        _roomPool.End();
        return (outlines, labels);
    }

    /// <summary>Cables recalculados por el giro (solo los que cambian), punteados.</summary>
    private void DrawGhostCables(FloorPlanDto plan, FloorPlanDto preview, PortBrushPalette palette)
    {
        var z = _zoom;
        var cableBrush = palette.LinkUp;
        _cablePool.Begin();
        for (var i = 0; i < preview.CableRuns.Count && i < plan.CableRuns.Count; i++)
        {
            var run = preview.CableRuns[i];
            if (ReferenceEquals(run, plan.CableRuns[i]) || run.Vertices is not { Count: >= 2 })
            {
                continue;
            }

            var line = _cablePool.Next();
            line.Stroke = cableBrush;
            line.StrokeThickness = 1.5 / z;
            FloorPlanShapes.SetPoints(line, run.Vertices);
        }

        _cablePool.End();
    }

    /// <summary>Racks que giran con el grupo (misma regla de pertenencia que el backend, precalculada en la sesión).</summary>
    private void DrawGhostRacks(FloorPlanDto plan, FloorPlanDto preview, RoomRotationSession session, PortBrushPalette palette)
    {
        var z = _zoom;
        var fill = RoomDrawingLayer.Translucent(palette.Elevated, 0.85);
        _rackPool.Begin();
        for (var i = 0; i < preview.Racks.Count && i < plan.Racks.Count; i++)
        {
            if (!session.RackMoves(i))
            {
                continue;
            }

            var rack = preview.Racks[i];
            var w = Math.Max(8, rack.WidthPx);
            var d = Math.Max(8, rack.DepthPx);
            var body = _rackPool.Next();
            body.Width = w;
            body.Height = d;
            body.Fill = fill;
            body.Stroke = palette.Accent;
            body.StrokeThickness = 1.5 / z;
            var rotate = (RotateTransform)body.RenderTransform;
            rotate.Angle = rack.RotationDeg;
            rotate.CenterX = w / 2;
            rotate.CenterY = d / 2;
            FloorPlanShapes.Place(body, rack.Position.X - (w / 2), rack.Position.Y - (d / 2));
        }

        _rackPool.End();
    }

    /// <summary>Rosetas que giran con el grupo (misma regla de pertenencia que el backend, precalculada en la sesión).</summary>
    private void DrawGhostOutlets(FloorPlanDto plan, FloorPlanDto preview, RoomRotationSession session, PortBrushPalette palette)
    {
        var z = _zoom;
        _outletPool.Begin();
        for (var i = 0; i < preview.Outlets.Count && i < plan.Outlets.Count; i++)
        {
            if (!session.OutletMoves(i))
            {
                continue;
            }

            var outlet = preview.Outlets[i];
            var dot = _outletPool.Next();
            dot.Fill = palette.Elevated;
            dot.Stroke = palette.Accent;
            dot.StrokeThickness = 1.5 / z;
            FloorPlanShapes.Place(dot, outlet.Position.X - OutletGhostRadius, outlet.Position.Y - OutletGhostRadius);
        }

        _outletPool.End();
    }

    /// <summary>
    /// Nombres en el nuevo centroide (encima de racks y cables), sobre una pastilla semiopaca para que se lean aunque
    /// caigan sobre rosetas o cables. OPT-B1: la pastilla se reutiliza y solo se vuelve a medir si cambia el texto o el zoom.
    /// </summary>
    private void DrawLabels(List<(string Name, PlanPoint At)> labels, PlanPoint pivot, PortBrushPalette palette)
    {
        var z = _zoom;
        var background = RoomDrawingLayer.Translucent(palette.Surface, 0.85);
        _labelPool.Begin();
        foreach (var (name, at) in labels)
        {
            var label = _labelPool.Next();
            var state = (GhostLabelState)label.Tag;
            label.Background = background;
            if (!ReferenceEquals(state.Palette, palette) || state.Zoom != z || !string.Equals(state.Text, name, StringComparison.Ordinal))
            {
                label.CornerRadius = new CornerRadius(3 / z);
                label.Padding = new Thickness(4 / z, 1 / z, 4 / z, 1 / z);
                state.TextBlock.Text = name;
                state.TextBlock.FontFamily = palette.UiFont;
                state.TextBlock.FontSize = 11 / z;
                state.TextBlock.Foreground = palette.TextPrimary;
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                state.Size = label.DesiredSize;
                state.Text = name;
                state.Zoom = z;
                state.Palette = palette;
            }

            var labelW = state.Size.Width;
            var labelH = state.Size.Height;
            var labelLeft = at.X - (labelW / 2);
            var labelTop = at.Y - (labelH / 2);

            // Con una sola sala el pivote coincide con el centroide (y a menudo con un rack): el nombre sube por encima
            // de la cruz del pivote y del icono del rack para que ningún marcador tape el texto.
            var pivotClear = 24 / z;
            if (labelLeft < pivot.X + pivotClear && labelLeft + labelW > pivot.X - pivotClear
                && labelTop < pivot.Y + pivotClear && labelTop + labelH > pivot.Y - pivotClear)
            {
                labelTop = pivot.Y - pivotClear - labelH;
            }

            FloorPlanShapes.Place(label, labelLeft, labelTop);
        }

        _labelPool.End();
    }

    /// <summary>Pivote, asa girada y radio punteado hasta el asa (o el cursor al arrastrar); devuelve el centro del asa girada.</summary>
    private PlanPoint DrawPivotAndRadius(PlanPoint pivot, double deg, PlanPoint? cursor, PortBrushPalette palette)
    {
        var z = _zoom;
        var handle = HandleCenter();
        var stemFrom = FrontEdgeMid;
        var rotatedHandle = RoomRotationMath.RotatePoint(handle, pivot, deg);
        var rotatedStem = RoomRotationMath.RotatePoint(stemFrom, pivot, deg);
        var radialEnd = cursor ?? rotatedHandle;

        // Radio de referencia (posición original del asa) tenue y radio actual punteado.
        SetLine(_referenceRadius, pivot.X, pivot.Y, handle.X, handle.Y, palette.TextSecondary, 1 / z);
        SetLine(_currentRadius, pivot.X, pivot.Y, radialEnd.X, radialEnd.Y, palette.Accent, 1.5 / z);

        _rotatedHandle.Update(rotatedStem, rotatedHandle, palette, z);

        var pr = 5 / z;
        var cross = 9 / z;
        SetLine(_pivotCrossH, pivot.X - cross, pivot.Y, pivot.X + cross, pivot.Y, palette.Accent, 1.5 / z);
        SetLine(_pivotCrossV, pivot.X, pivot.Y - cross, pivot.X, pivot.Y + cross, palette.Accent, 1.5 / z);
        _pivotDot.Width = pr * 2;
        _pivotDot.Height = pr * 2;
        _pivotDot.Fill = palette.Surface;
        _pivotDot.Stroke = palette.Accent;
        _pivotDot.StrokeThickness = 2 / z;
        FloorPlanShapes.Place(_pivotDot, pivot.X - pr, pivot.Y - pr);
        return rotatedHandle;
    }

    private static void SetLine(Line line, double x1, double y1, double x2, double y2, Brush stroke, double thickness)
    {
        line.X1 = x1;
        line.Y1 = y1;
        line.X2 = x2;
        line.Y2 = y2;
        line.Stroke = stroke;
        line.StrokeThickness = thickness;
    }

    /// <summary>
    /// HUD de grados, tamaño constante en pantalla, junto al cursor o encima del asa girada. OPT-B1: el texto se formatea
    /// solo si cambia el ángulo redondeado y el HUD solo se vuelve a medir si cambia su contenido o el zoom.
    /// </summary>
    private void UpdateHud(double deg, PlanPoint? cursor, PlanPoint rotatedHandle)
    {
        var z = _zoom;
        var rounded = Math.Round(deg, 1);
        if (_hudText is null || rounded != _hudRounded)
        {
            _hudRounded = rounded;
            _hudText = FormatAngle(deg);
        }

        var textChanged = !string.Equals(_hudAngle.Text, _hudText, StringComparison.Ordinal);
        if (textChanged)
        {
            _hudAngle.Text = _hudText;
        }

        _snapHint ??= UiText.Get("FloorPlanEditor_RotateSnapHint", "Shift: 15°");
        if (!string.Equals(_hudHint.Text, _snapHint, StringComparison.Ordinal))
        {
            _hudHint.Text = _snapHint;
            textChanged = true;
        }

        var hintVisibility = _snapping ? Visibility.Visible : Visibility.Collapsed;
        if (_hudHint.Visibility != hintVisibility)
        {
            _hudHint.Visibility = hintVisibility;
            textChanged = true;
        }

        _hudScale.ScaleX = 1 / z;
        _hudScale.ScaleY = 1 / z;
        if (textChanged || _hudMeasuredZoom != z)
        {
            _hud.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _hudDesired = _hud.DesiredSize;
            _hudMeasuredZoom = z;
        }

        var hudW = _hudDesired.Width / z;
        var hudH = _hudDesired.Height / z;
        if (cursor is { } c)
        {
            FloorPlanShapes.Place(_hud, c.X + (16 / z), c.Y + (16 / z));
        }
        else
        {
            FloorPlanShapes.Place(_hud, rotatedHandle.X - (hudW / 2), rotatedHandle.Y - (HandleRadiusPx / z) - hudH - (8 / z));
        }

        _hud.Visibility = Visibility.Visible;
        _handle.Visibility = Visibility.Collapsed;
    }

    private static string FormatAngle(double deg)
    {
        var rounded = Math.Round(deg, 1);
        if (rounded == 0)
        {
            return "0°";
        }

        return rounded.ToString("+0.#;-0.#", CultureInfo.CurrentCulture) + "°";
    }

    /// <summary>OPT-B1 (ORC-240) · Estado de una pastilla de nombre reutilizada (para no volver a medirla).</summary>
    private sealed class GhostLabelState
    {
        public GhostLabelState(TextBlock textBlock) => TextBlock = textBlock;

        public TextBlock TextBlock { get; }

        public string? Text { get; set; }

        public double Zoom { get; set; } = double.NaN;

        public PortBrushPalette? Palette { get; set; }

        public Size Size { get; set; }
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Asa de giro (tallo + círculo de contraste + glifo de giro con punta de flecha), creada una vez y
    /// actualizada in situ; todo vectorial y escalado por zoom.
    /// </summary>
    private sealed class RotationHandleVisual
    {
        private readonly Line _stem = new() { IsHitTestVisible = false };
        private readonly Ellipse _circle = new() { IsHitTestVisible = false };
        private readonly PathFigure _figure = new() { IsClosed = false, IsFilled = false };
        private readonly ArcSegment _arc = new() { IsLargeArc = true, SweepDirection = SweepDirection.Clockwise };
        private readonly Microsoft.UI.Xaml.Shapes.Path _glyph = new()
        {
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };

        private readonly Polygon _arrow = new() { IsHitTestVisible = false };
        private readonly PlanPoint[] _arrowPoints = new PlanPoint[3];

        public RotationHandleVisual(Canvas host)
        {
            _figure.Segments.Add(_arc);
            var geometry = new PathGeometry();
            geometry.Figures.Add(_figure);
            _glyph.Data = geometry;
            host.Children.Add(_stem);
            host.Children.Add(_circle);
            host.Children.Add(_glyph);
            host.Children.Add(_arrow);
        }

        public void Update(PlanPoint stemFrom, PlanPoint center, PortBrushPalette palette, double z)
        {
            SetLine(_stem, stemFrom.X, stemFrom.Y, center.X, center.Y, palette.Accent, 1.5 / z);

            var r = HandleRadiusPx / z;
            _circle.Width = r * 2;
            _circle.Height = r * 2;
            _circle.Fill = palette.Surface;
            _circle.Stroke = palette.Accent;
            _circle.StrokeThickness = 2 / z;
            FloorPlanShapes.Place(_circle, center.X - r, center.Y - r);

            // Glifo de giro: arco de 270° con punta de flecha en el extremo.
            var gr = r * 0.5;
            var start = new Point(center.X + gr, center.Y);
            var end = new Point(center.X, center.Y - gr);
            _figure.StartPoint = start;
            _arc.Point = end;
            _arc.Size = new Size(gr, gr);
            _glyph.Stroke = palette.Accent;
            _glyph.StrokeThickness = 1.5 / z;

            var head = gr * 0.7;
            _arrow.Fill = palette.Accent;
            _arrowPoints[0] = new PlanPoint(end.X + head, end.Y);
            _arrowPoints[1] = new PlanPoint(end.X - (head * 0.3), end.Y - (head * 0.7));
            _arrowPoints[2] = new PlanPoint(end.X - (head * 0.3), end.Y + (head * 0.7));
            FloorPlanShapes.SetPoints(_arrow, _arrowPoints); // solo asigna si cambian.
        }
    }
}
