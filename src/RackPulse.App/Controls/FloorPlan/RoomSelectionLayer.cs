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

/// <summary>
/// Multi-selección de salas (ORC-234), capa del <see cref="FloorPlanCanvas"/>. Siempre pinta el resaltado de
/// <see cref="Selection"/> (venga del lienzo, del panel de salas o del editor de vértices): relleno de acento translúcido,
/// caja envolvente discontinua del grupo y la mira del pivote común. Con <see cref="IsSelectionActive"/> consume el
/// puntero: clic selecciona una sala (Ctrl/Shift la añade o quita), arrastrar en vacío traza un marquee y clic en vacío
/// vacía la selección.
/// </summary>
public sealed partial class RoomSelectionLayer : FloorPlanLayer
{
    private const double MarqueeThresholdPx = 4;

    private readonly Canvas _highlights = new() { IsHitTestVisible = false };
    private readonly Rectangle _bounds = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Canvas _pivot = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Rectangle _marquee = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private PortBrushPalette? _palette;
    private double _zoom = 1.0;
    private PlanPoint _marqueeStart;
    private PlanPoint _marqueeEnd;
    private bool _marqueeAdditive;
    private bool _marqueeDragging;
    private bool _marqueePressed;

    public RoomSelectionLayer(RoomSelectionModel selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        Selection = selection;
        IsHitTestVisible = false;
        Children.Add(_highlights);
        Children.Add(_bounds);
        Children.Add(_pivot);
        Children.Add(_marquee);
        Selection.Changed += (_, _) => Render();
        Loaded += (_, _) => Render();
    }

    /// <summary>Modelo de selección compartido.</summary>
    public RoomSelectionModel Selection { get; }

    /// <summary>Si es verdadero la capa consume el puntero (clic / Ctrl-Shift+clic / marquee).</summary>
    public bool IsSelectionActive { get; set; }

    /// <summary>
    /// ORC-237 · Clic derecho sobre una sala (no DEFAULT) en modo selección: la sala pasa a la selección (si no estaba) y
    /// la página abre el menú contextual (Duplicar / Copiar / Pegar) en la posición del puntero.
    /// </summary>
    public event EventHandler<RoomContextRequestedEventArgs>? RoomContextRequested;

    /// <summary>Zoom actual del visor: los trazos se dividen por él para mantener grosor constante en pantalla.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1.0;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                Render();
            }
        }
    }

    /// <summary>Se está pintando la caja envolvente del grupo.</summary>
    public bool HasBoundingBoxVisual { get; private set; }

    /// <summary>Número de salas resaltadas.</summary>
    public int HighlightedRoomCount { get; private set; }

    /// <summary>Reemplaza la selección.</summary>
    /// <param name="roomIds">Salas.</param>
    public void Select(IEnumerable<RoomId> roomIds) => Selection.Set(roomIds);

    /// <summary>Vacía la selección.</summary>
    public void Clear() => Selection.Clear();

    /// <summary>Esc: cancela el marquee en curso o vacía la selección.</summary>
    /// <returns>Verdadero si consumió la tecla.</returns>
    public bool HandleEscape()
    {
        if (_marqueePressed)
        {
            EndMarquee();
            return true;
        }

        if (Selection.HasSelection)
        {
            Selection.Clear();
            return true;
        }

        return false;
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        if (_marqueePressed)
        {
            EndMarquee();
        }

        Selection.SetPlan(plan);
        Render();
    }

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        _palette = null;
        Render();
    }

    // ===================================================================== Entrada

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsSelectionActive || Selection.Plan is null)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (props.IsRightButtonPressed && RoomContextRequested is not null)
        {
            // ORC-237: menú contextual de salas (no altera la selección si la sala ya estaba seleccionada).
            if (HitRoom(p) is { } target)
            {
                if (!Selection.Contains(target.Id))
                {
                    Selection.Set(new[] { target.Id });
                }

                RoomContextRequested.Invoke(this, new RoomContextRequestedEventArgs(target, e));
                return true;
            }

            return false;
        }

        if (!props.IsLeftButtonPressed)
        {
            return false;
        }

        var additive = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (HitRoom(p) is { } room)
        {
            if (additive)
            {
                Selection.Toggle(room.Id);
            }
            else
            {
                Selection.Set(new[] { room.Id });
            }

            return true;
        }

        _marqueeStart = p;
        _marqueeEnd = p;
        _marqueeAdditive = additive;
        _marqueeDragging = false;
        _marqueePressed = true;
        CapturePointer(e.Pointer);
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_marqueePressed)
        {
            return false;
        }

        _marqueeEnd = p;
        if (!_marqueeDragging && RoomGeometryHelper.Distance(_marqueeStart, p) >= MarqueeThresholdPx / Math.Max(Zoom, 0.05))
        {
            _marqueeDragging = true;
        }

        if (_marqueeDragging)
        {
            RenderMarquee();
        }

        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_marqueePressed)
        {
            return false;
        }

        _marqueeEnd = p;
        var dragging = _marqueeDragging;
        var additive = _marqueeAdditive;
        var rect = MarqueeRect();
        EndMarquee();

        if (dragging)
        {
            var hits = RoomsInRect(rect);
            if (additive)
            {
                Selection.AddRange(hits);
            }
            else
            {
                Selection.Set(hits);
            }
        }
        else if (!additive)
        {
            Selection.Clear();
        }

        return true;
    }

    // ===================================================================== Hit-testing

    private RoomDto? HitRoom(PlanPoint p)
    {
        if (Selection.Plan is null)
        {
            return null;
        }

        RoomDto? best = null;
        var bestArea = double.MaxValue;
        foreach (var room in Selection.Plan.Rooms)
        {
            if (!RoomSelectionModel.IsSelectable(room) || !RoomGeometryHelper.PointInPolygon(room.Outline, p))
            {
                continue;
            }

            // Con solapes gana la sala más pequeña (la interior), para poder seleccionarla.
            var area = RoomGeometryHelper.Area(room.Outline);
            if (area <= bestArea)
            {
                best = room;
                bestArea = area;
            }
        }

        return best;
    }

    private List<RoomId> RoomsInRect(RackPulse.Contracts.Dtos.PlanRect rect)
    {
        var hits = new List<RoomId>();
        if (Selection.Plan is null)
        {
            return hits;
        }

        var corners = RoomGeometryHelper.RectToPolygon(rect);
        foreach (var room in Selection.Plan.Rooms)
        {
            if (RoomSelectionModel.IsSelectable(room) && Intersects(room.Outline, rect, corners))
            {
                hits.Add(room.Id);
            }
        }

        return hits;
    }

    private static bool Intersects(IReadOnlyList<PlanPoint> outline, RackPulse.Contracts.Dtos.PlanRect rect, IReadOnlyList<PlanPoint> corners)
    {
        // 1) Algún vértice del contorno dentro del rectángulo.
        foreach (var v in outline)
        {
            if (v.X >= rect.X && v.X <= rect.Right && v.Y >= rect.Y && v.Y <= rect.Bottom)
            {
                return true;
            }
        }

        // 2) Alguna esquina del rectángulo dentro del polígono.
        foreach (var c in corners)
        {
            if (RoomGeometryHelper.PointInPolygon(outline, c))
            {
                return true;
            }
        }

        // 3) Alguna arista del polígono cruza alguna arista del rectángulo.
        for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
        {
            for (int k = 0, l = corners.Count - 1; k < corners.Count; l = k++)
            {
                if (SegmentsIntersect(outline[j], outline[i], corners[l], corners[k]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool SegmentsIntersect(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint d)
    {
        var d1 = Cross(c, d, a);
        var d2 = Cross(c, d, b);
        var d3 = Cross(a, b, c);
        var d4 = Cross(a, b, d);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
        {
            return true;
        }

        return (d1 == 0 && OnBox(c, d, a)) || (d2 == 0 && OnBox(c, d, b)) || (d3 == 0 && OnBox(a, b, c)) || (d4 == 0 && OnBox(a, b, d));
    }

    private static double Cross(PlanPoint o, PlanPoint a, PlanPoint b) => ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));

    private static bool OnBox(PlanPoint a, PlanPoint b, PlanPoint p) =>
        p.X >= Math.Min(a.X, b.X) && p.X <= Math.Max(a.X, b.X) && p.Y >= Math.Min(a.Y, b.Y) && p.Y <= Math.Max(a.Y, b.Y);

    // ===================================================================== Pintado

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private RackPulse.Contracts.Dtos.PlanRect MarqueeRect()
    {
        var x = Math.Min(_marqueeStart.X, _marqueeEnd.X);
        var y = Math.Min(_marqueeStart.Y, _marqueeEnd.Y);
        return new RackPulse.Contracts.Dtos.PlanRect(x, y, Math.Abs(_marqueeEnd.X - _marqueeStart.X), Math.Abs(_marqueeEnd.Y - _marqueeStart.Y));
    }

    private void EndMarquee()
    {
        _marqueePressed = false;
        _marqueeDragging = false;
        ReleasePointerCaptures();
        _marquee.Visibility = Visibility.Collapsed;
    }

    private void RenderMarquee()
    {
        var palette = Palette;
        var rect = MarqueeRect();
        _marquee.Width = Math.Max(0, rect.Width);
        _marquee.Height = Math.Max(0, rect.Height);
        _marquee.Stroke = palette.Accent;
        _marquee.StrokeThickness = 1 / _zoom;
        _marquee.StrokeDashArray = new DoubleCollection { 4, 3 };
        _marquee.Fill = RoomDrawingLayer.Translucent(palette.Accent, 0.08);
        SetLeft(_marquee, rect.X);
        SetTop(_marquee, rect.Y);
        _marquee.Visibility = Visibility.Visible;
    }

    private void Render()
    {
        _highlights.Children.Clear();
        _pivot.Children.Clear();
        if (!Selection.HasSelection || Selection.SelectedRooms.Count == 0)
        {
            _bounds.Visibility = Visibility.Collapsed;
            _pivot.Visibility = Visibility.Collapsed;
            HasBoundingBoxVisual = false;
            HighlightedRoomCount = 0;
        }
        else
        {
            var palette = Palette;
            DrawHighlights(palette);
            DrawGroupBounds(palette);
            DrawPivot(palette);
        }

        if (_marqueeDragging)
        {
            RenderMarquee();
        }
    }

    /// <summary>Resaltado translúcido de cada sala seleccionada.</summary>
    private void DrawHighlights(PortBrushPalette palette)
    {
        var fill = RoomDrawingLayer.Translucent(palette.Accent, 0.16);
        foreach (var room in Selection.SelectedRooms)
        {
            var polygon = new Polygon
            {
                Fill = fill,
                Stroke = palette.Accent,
                StrokeThickness = 2.0 / _zoom,
                StrokeLineJoin = PenLineJoin.Miter,
                IsHitTestVisible = false,
            };
            foreach (var v in room.Outline)
            {
                polygon.Points.Add(new Point(v.X, v.Y));
            }

            _highlights.Children.Add(polygon);
        }

        HighlightedRoomCount = Selection.SelectedRooms.Count;
    }

    /// <summary>Caja envolvente del grupo.</summary>
    private void DrawGroupBounds(PortBrushPalette palette)
    {
        var b = Selection.Bounds;
        _bounds.Width = Math.Max(0, b.Width);
        _bounds.Height = Math.Max(0, b.Height);
        _bounds.Stroke = palette.Accent;
        _bounds.StrokeThickness = 1.5 / _zoom;
        _bounds.StrokeDashArray = new DoubleCollection { 5, 3 };
        _bounds.Fill = null;
        SetLeft(_bounds, b.X);
        SetTop(_bounds, b.Y);
        _bounds.Visibility = Visibility.Visible;
        HasBoundingBoxVisual = true;
    }

    /// <summary>Pivote: círculo + cruz, con halo de superficie para leerse sobre cualquier fondo.</summary>
    private void DrawPivot(PortBrushPalette palette)
    {
        var pivot = Selection.Pivot;
        var radius = 5 / _zoom;
        var cross = 9 / _zoom;
        AddCross(pivot, cross, palette.Surface, 3.5 / _zoom);
        AddCross(pivot, cross, palette.Accent, 1.5 / _zoom);
        var circle = new Ellipse
        {
            Width = radius * 2,
            Height = radius * 2,
            Fill = palette.Surface,
            Stroke = palette.Accent,
            StrokeThickness = 2 / _zoom,
            IsHitTestVisible = false,
        };
        SetLeft(circle, pivot.X - radius);
        SetTop(circle, pivot.Y - radius);
        _pivot.Children.Add(circle);
        var dot = new Ellipse { Width = radius, Height = radius, Fill = palette.Accent, IsHitTestVisible = false };
        SetLeft(dot, pivot.X - (radius / 2));
        SetTop(dot, pivot.Y - (radius / 2));
        _pivot.Children.Add(dot);
        _pivot.Visibility = Visibility.Visible;
    }

    private void AddCross(PlanPoint c, double half, Brush stroke, double thickness)
    {
        _pivot.Children.Add(new Line { X1 = c.X - half, Y1 = c.Y, X2 = c.X + half, Y2 = c.Y, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false });
        _pivot.Children.Add(new Line { X1 = c.X, Y1 = c.Y - half, X2 = c.X, Y2 = c.Y + half, Stroke = stroke, StrokeThickness = thickness, IsHitTestVisible = false });
    }
}

/// <summary>ORC-237 · Petición de menú contextual sobre una sala del lienzo.</summary>
public sealed class RoomContextRequestedEventArgs : EventArgs
{
    public RoomContextRequestedEventArgs(RoomDto room, PointerRoutedEventArgs pointer)
    {
        Room = room;
        Pointer = pointer;
    }

    /// <summary>Sala bajo el puntero.</summary>
    public RoomDto Room { get; }

    /// <summary>Evento de puntero original (para colocar el menú).</summary>
    public PointerRoutedEventArgs Pointer { get; }
}
