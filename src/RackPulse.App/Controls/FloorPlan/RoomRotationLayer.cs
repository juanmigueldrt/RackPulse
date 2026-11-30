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
        _ghosts.Children.Clear();
        _guides.Children.Clear();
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
        Rerender();
    }

    private void RenderHandle()
    {
        _handle.Children.Clear();
        if (!IsHandleVisible || IsPreviewActive)
        {
            _handle.Visibility = Visibility.Collapsed;
            return;
        }

        DrawHandle(_handle, FrontEdgeMid, HandleCenter(), Palette);
        _handle.Visibility = Visibility.Visible;
    }

    /// <summary>Tallo + círculo de contraste + glifo de giro (arco con punta de flecha), todo vectorial y escalado por zoom.</summary>
    private void DrawHandle(Canvas target, PlanPoint stemFrom, PlanPoint center, PortBrushPalette palette)
    {
        var z = _zoom;
        target.Children.Add(new Line
        {
            X1 = stemFrom.X,
            Y1 = stemFrom.Y,
            X2 = center.X,
            Y2 = center.Y,
            Stroke = palette.Accent,
            StrokeThickness = 1.5 / z,
            IsHitTestVisible = false,
        });

        var r = HandleRadiusPx / z;
        var circle = new Ellipse
        {
            Width = r * 2,
            Height = r * 2,
            Fill = palette.Surface,
            Stroke = palette.Accent,
            StrokeThickness = 2 / z,
            IsHitTestVisible = false,
        };
        SetLeft(circle, center.X - r);
        SetTop(circle, center.Y - r);
        target.Children.Add(circle);

        // Glifo de giro: arco de 270° con punta de flecha en el extremo.
        var gr = r * 0.5;
        var start = new Point(center.X + gr, center.Y);
        var end = new Point(center.X, center.Y - gr);
        var figure = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(gr, gr),
            IsLargeArc = true,
            SweepDirection = SweepDirection.Clockwise,
        });
        var arc = new PathGeometry();
        arc.Figures.Add(figure);
        target.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = arc,
            Stroke = palette.Accent,
            StrokeThickness = 1.5 / z,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        });

        var head = gr * 0.7;
        var arrow = new Polygon { Fill = palette.Accent, IsHitTestVisible = false };
        arrow.Points.Add(new Point(end.X + head, end.Y));
        arrow.Points.Add(new Point(end.X - (head * 0.3), end.Y - (head * 0.7)));
        arrow.Points.Add(new Point(end.X - (head * 0.3), end.Y + (head * 0.7)));
        target.Children.Add(arrow);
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
        var preview = RoomRotationPlanner.Preview(plan, selectedIds, deg, pivot);
        var palette = Palette;
        var ids = selectedIds.ToHashSet();

        _ghosts.Children.Clear();
        _guides.Children.Clear();

        // 1) Salas fantasma.
        var (outlines, labels) = DrawGhostRooms(preview, ids, palette);

        // 3) Cables recalculados (solo los que cambian), racks y rosetas que giran con el grupo.
        DrawGhostCables(plan, preview, palette);
        var selectedOutlines = _selection.SelectedRooms.Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();
        var unselectedOutlines = plan.Rooms
            .Where(r => RoomSelectionModel.IsSelectable(r) && !ids.Contains(r.Id))
            .Select(r => new RotationOutline(r.Id.Value, r.Outline))
            .ToArray();
        DrawGhostRacks(plan, preview, selectedOutlines, unselectedOutlines, palette);
        DrawGhostOutlets(plan, preview, selectedOutlines, unselectedOutlines, palette);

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
        var outlines = new List<IReadOnlyList<PlanPoint>>();
        var labels = new List<(string Name, PlanPoint At)>();
        var ghostFill = RoomDrawingLayer.Translucent(palette.Accent, 0.22);
        foreach (var room in preview.Rooms)
        {
            if (!ids.Contains(room.Id) || !RoomSelectionModel.IsSelectable(room))
            {
                continue;
            }

            outlines.Add(room.Outline);
            var polygon = new Polygon
            {
                Fill = ghostFill,
                Stroke = palette.Accent,
                StrokeThickness = 2.5 / z,
                StrokeLineJoin = PenLineJoin.Miter,
                IsHitTestVisible = false,
            };
            foreach (var v in room.Outline)
            {
                polygon.Points.Add(new Point(v.X, v.Y));
            }

            _ghosts.Children.Add(polygon);
            labels.Add((room.Name, RoomRotationMath.Centroid(room.Outline)));
        }

        return (outlines, labels);
    }

    /// <summary>Cables recalculados por el giro (solo los que cambian), punteados.</summary>
    private void DrawGhostCables(FloorPlanDto plan, FloorPlanDto preview, PortBrushPalette palette)
    {
        var z = _zoom;
        var cableBrush = palette.LinkUp;
        for (var i = 0; i < preview.CableRuns.Count && i < plan.CableRuns.Count; i++)
        {
            var run = preview.CableRuns[i];
            if (ReferenceEquals(run, plan.CableRuns[i]) || run.Vertices is not { Count: >= 2 })
            {
                continue;
            }

            var line = new Polyline
            {
                Stroke = cableBrush,
                StrokeThickness = 1.5 / z,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };
            foreach (var v in run.Vertices)
            {
                line.Points.Add(new Point(v.X, v.Y));
            }

            _ghosts.Children.Add(line);
        }
    }

    /// <summary>Racks que giran con el grupo (misma regla de pertenencia que el backend).</summary>
    private void DrawGhostRacks(
        FloorPlanDto plan, FloorPlanDto preview, RotationOutline[] selectedOutlines, RotationOutline[] unselectedOutlines, PortBrushPalette palette)
    {
        var z = _zoom;
        for (var i = 0; i < preview.Racks.Count && i < plan.Racks.Count; i++)
        {
            var original = plan.Racks[i];
            if (!RoomRotationPlanner.IsMember(original.Position, original.RoomId?.Value, selectedOutlines, unselectedOutlines))
            {
                continue;
            }

            var rack = preview.Racks[i];
            var w = Math.Max(8, rack.WidthPx);
            var d = Math.Max(8, rack.DepthPx);
            var body = new Rectangle
            {
                Width = w,
                Height = d,
                RadiusX = 3,
                RadiusY = 3,
                Fill = RoomDrawingLayer.Translucent(palette.Elevated, 0.85),
                Stroke = palette.Accent,
                StrokeThickness = 1.5 / z,
                IsHitTestVisible = false,
                RenderTransform = new RotateTransform { Angle = rack.RotationDeg, CenterX = w / 2, CenterY = d / 2 },
            };
            SetLeft(body, rack.Position.X - (w / 2));
            SetTop(body, rack.Position.Y - (d / 2));
            _ghosts.Children.Add(body);
        }
    }

    /// <summary>Rosetas que giran con el grupo (misma regla de pertenencia que el backend).</summary>
    private void DrawGhostOutlets(
        FloorPlanDto plan, FloorPlanDto preview, RotationOutline[] selectedOutlines, RotationOutline[] unselectedOutlines, PortBrushPalette palette)
    {
        var z = _zoom;
        for (var i = 0; i < preview.Outlets.Count && i < plan.Outlets.Count; i++)
        {
            var original = plan.Outlets[i];
            if (!RoomRotationPlanner.IsMember(original.Position, original.RoomId?.Value, selectedOutlines, unselectedOutlines))
            {
                continue;
            }

            var outlet = preview.Outlets[i];
            const double r = 7;
            var dot = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Fill = palette.Elevated,
                Stroke = palette.Accent,
                StrokeThickness = 1.5 / z,
                IsHitTestVisible = false,
            };
            SetLeft(dot, outlet.Position.X - r);
            SetTop(dot, outlet.Position.Y - r);
            _ghosts.Children.Add(dot);
        }
    }

    /// <summary>
    /// Nombres en el nuevo centroide (encima de racks y cables), sobre una pastilla semiopaca para que se lean aunque
    /// caigan sobre rosetas o cables.
    /// </summary>
    private void DrawLabels(List<(string Name, PlanPoint At)> labels, PlanPoint pivot, PortBrushPalette palette)
    {
        var z = _zoom;
        foreach (var (name, at) in labels)
        {
            var label = new Border
            {
                Background = RoomDrawingLayer.Translucent(palette.Surface, 0.85),
                CornerRadius = new CornerRadius(3 / z),
                Padding = new Thickness(4 / z, 1 / z, 4 / z, 1 / z),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = name,
                    FontFamily = palette.UiFont,
                    FontSize = 11 / z,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = palette.TextPrimary,
                    IsHitTestVisible = false,
                },
            };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelW = label.DesiredSize.Width;
            var labelH = label.DesiredSize.Height;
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

            SetLeft(label, labelLeft);
            SetTop(label, labelTop);
            _ghosts.Children.Add(label);
        }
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
        _guides.Children.Add(new Line
        {
            X1 = pivot.X,
            Y1 = pivot.Y,
            X2 = handle.X,
            Y2 = handle.Y,
            Stroke = palette.TextSecondary,
            StrokeThickness = 1 / z,
            StrokeDashArray = new DoubleCollection { 2, 3 },
            Opacity = 0.6,
            IsHitTestVisible = false,
        });
        _guides.Children.Add(new Line
        {
            X1 = pivot.X,
            Y1 = pivot.Y,
            X2 = radialEnd.X,
            Y2 = radialEnd.Y,
            Stroke = palette.Accent,
            StrokeThickness = 1.5 / z,
            StrokeDashArray = new DoubleCollection { 3, 3 },
            IsHitTestVisible = false,
        });

        DrawHandle(_guides, rotatedStem, rotatedHandle, palette);

        var pr = 5 / z;
        var cross = 9 / z;
        _guides.Children.Add(new Line { X1 = pivot.X - cross, Y1 = pivot.Y, X2 = pivot.X + cross, Y2 = pivot.Y, Stroke = palette.Accent, StrokeThickness = 1.5 / z, IsHitTestVisible = false });
        _guides.Children.Add(new Line { X1 = pivot.X, Y1 = pivot.Y - cross, X2 = pivot.X, Y2 = pivot.Y + cross, Stroke = palette.Accent, StrokeThickness = 1.5 / z, IsHitTestVisible = false });
        var pivotDot = new Ellipse
        {
            Width = pr * 2,
            Height = pr * 2,
            Fill = palette.Surface,
            Stroke = palette.Accent,
            StrokeThickness = 2 / z,
            IsHitTestVisible = false,
        };
        SetLeft(pivotDot, pivot.X - pr);
        SetTop(pivotDot, pivot.Y - pr);
        _guides.Children.Add(pivotDot);
        return rotatedHandle;
    }

    /// <summary>HUD de grados, tamaño constante en pantalla, junto al cursor o encima del asa girada.</summary>
    private void UpdateHud(double deg, PlanPoint? cursor, PlanPoint rotatedHandle)
    {
        var z = _zoom;
        _hudAngle.Text = FormatAngle(deg);
        _hudHint.Text = UiText.Get("FloorPlanEditor_RotateSnapHint", "Shift: 15°");
        _hudHint.Visibility = _snapping ? Visibility.Visible : Visibility.Collapsed;
        _hudScale.ScaleX = 1 / z;
        _hudScale.ScaleY = 1 / z;
        _hud.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var hudW = _hud.DesiredSize.Width / z;
        var hudH = _hud.DesiredSize.Height / z;
        if (cursor is { } c)
        {
            SetLeft(_hud, c.X + (16 / z));
            SetTop(_hud, c.Y + (16 / z));
        }
        else
        {
            SetLeft(_hud, rotatedHandle.X - (hudW / 2));
            SetTop(_hud, rotatedHandle.Y - (HandleRadiusPx / z) - hudH - (8 / z));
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
}
