using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Tipo de gesto de edición de un mueble.</summary>
public enum FurnitureEditKind
{
    /// <summary>Mover.</summary>
    Move,

    /// <summary>Redimensionar con las asas.</summary>
    Resize,

    /// <summary>Girar con el asa de giro.</summary>
    Rotate,
}

/// <summary>Gesto de edición terminado (el llamador lo persiste con <c>UpdateFurnitureAsync</c>).</summary>
/// <param name="Original">Estado antes del gesto.</param>
/// <param name="Updated">Estado tras el gesto.</param>
/// <param name="Kind">Tipo de gesto.</param>
public sealed record FurnitureChangeEventArgs(FurnitureDto Original, FurnitureDto Updated, FurnitureEditKind Kind);

/// <summary>
/// ORC-268 · Capa de entrada del mobiliario. Va justo encima de la selección de salas y debajo de las chinchetas, los cables y
/// los racks: ellos ganan el clic; el mueble gana a la selección/marquee de salas. El mueble se pinta en
/// <see cref="RackPlanBackdropLayer"/> (entre salas y rosetas); esta capa solo dibuja el cromo de selección (caja girada, 8
/// asas y asa de giro con tamaño constante en pantalla) y gestiona mover, redimensionar y girar con vista previa
/// incremental sobre el visual del fondo (sin reconstruirlo por fotograma).
/// </summary>
public sealed partial class FurnitureLayer : FloorPlanLayer
{
    private const double HandlePx = 8;
    private const double RotateOffsetPx = 26;
    private const double HitPx = 8;
    private const double MoveThresholdPx = 2;
    private const double MinSizePx = 4;

    private readonly RackPlanBackdropLayer _backdrop;
    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private FurnitureId? _selectedId;
    private double _zoom = 1;
    private bool _showFurniture = true;

    // Gesto en curso.
    private FurnitureEditKind? _drag;
    private FurnitureDto? _dragStart;
    private PlanPoint _dragPointerStart;
    private (int X, int Y) _dragHandle;
    private FurnitureDto? _preview;

    public FurnitureLayer(RackPlanBackdropLayer backdrop)
    {
        _backdrop = backdrop;
        IsHitTestVisible = false;
    }

    /// <summary>La selección cambió (nulo = ninguna).</summary>
    public event EventHandler<FurnitureDto?>? SelectionChanged;

    /// <summary>Un gesto de mover / redimensionar / girar terminó con cambios.</summary>
    public event EventHandler<FurnitureChangeEventArgs>? ChangeRequested;

    /// <summary>Supr / Retroceso sobre el mueble seleccionado.</summary>
    public event EventHandler<FurnitureDto>? DeleteRequested;

    /// <summary>Clic derecho sobre un mueble; <c>Anchor</c> en coordenadas del lienzo.</summary>
    public event EventHandler<(FurnitureDto Furniture, Point Anchor)>? ContextMenuRequested;

    /// <summary>Permite editar (permiso EditRacks). Sin permiso el mueble se selecciona pero no se mueve ni se borra.</summary>
    public bool IsEditable { get; set; }

    /// <summary>Condición dinámica de actividad (herramienta Selección activa); nulo = siempre.</summary>
    public Func<bool>? ActiveGate { get; set; }

    /// <summary>Capa visible: oculta, no se pinta, no recibe puntero y se limpia la selección.</summary>
    public bool ShowFurniture
    {
        get => _showFurniture;
        set
        {
            if (_showFurniture == value)
            {
                return;
            }

            _showFurniture = value;
            _backdrop.ShowFurniture = value;
            if (!value)
            {
                CancelDrag();
                SelectedId = null;
            }

            RenderChrome();
        }
    }

    /// <summary>Zoom del visor: asas y trazos mantienen tamaño constante en pantalla.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                RenderChrome();
            }
        }
    }

    /// <summary>Hay un gesto en curso.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>Elemento seleccionado, o nulo.</summary>
    public FurnitureId? SelectedId
    {
        get => _selectedId;
        set
        {
            if (_selectedId == value)
            {
                return;
            }

            CancelDrag();
            _selectedId = value;
            RenderChrome();
            SelectionChanged?.Invoke(this, SelectedFurniture);
        }
    }

    /// <summary>Elemento seleccionado (del plano cargado), o nulo.</summary>
    public FurnitureDto? SelectedFurniture =>
        _selectedId is { } id ? _plan?.Furniture?.FirstOrDefault(f => f.Id == id) : null;

    /// <summary>Elementos del plano cargado.</summary>
    public IReadOnlyList<FurnitureDto> Furniture => _plan?.Furniture ?? Array.Empty<FurnitureDto>();

    private bool Active => _showFurniture && (ActiveGate?.Invoke() ?? true);

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        CancelDrag();
        _plan = plan;
        var stillThere = _selectedId is { } id && plan.Furniture?.Any(f => f.Id == id) == true;
        if (_selectedId is not null && !stillThere)
        {
            _selectedId = null;
            SelectionChanged?.Invoke(this, null);
        }

        RenderChrome();
    }

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        _palette = null;
        RenderChrome();
    }

    /// <summary>Descarta una vista previa no confirmada y restaura el visual del plano cargado.</summary>
    public void RevertPreview()
    {
        CancelDrag();
        if (SelectedFurniture is { } f)
        {
            _backdrop.PreviewFurniture(f);
        }

        RenderChrome();
    }

    /// <summary>Selecciona el mueble que contiene un punto del plano (AutoVerify y pruebas); devuelve si había uno.</summary>
    /// <param name="p">Punto del plano.</param>
    /// <returns>Verdadero si se seleccionó un mueble.</returns>
    internal bool SelectAt(PlanPoint p)
    {
        if (HitBody(p) is not { } hit)
        {
            return false;
        }

        SelectedId = hit.Id;
        return true;
    }

    // ===================== Puntero =====================

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!Active)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed)
        {
            return false;
        }

        // Asas del mueble ya seleccionado (solo botón izquierdo y si no está bloqueado).
        if (props.IsLeftButtonPressed && IsEditable && SelectedFurniture is { IsLocked: false } selected && HitHandle(selected, p) is { } handle)
        {
            BeginDrag(handle.Kind, selected, p, handle.Handle);
            return true;
        }

        if (HitBody(p) is not { } hit)
        {
            if (_selectedId is not null)
            {
                SelectedId = null; // un clic vacío deselecciona y deja pasar el evento (marquee de salas).
            }

            return false;
        }

        SelectedId = hit.Id;
        if (props.IsRightButtonPressed)
        {
            ContextMenuRequested?.Invoke(this, (hit, e.GetCurrentPoint(this).Position));
            return true;
        }

        if (IsEditable && !hit.IsLocked)
        {
            BeginDrag(FurnitureEditKind.Move, hit, p, (0, 0));
        }

        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (_drag is not { } kind || _dragStart is not { } start)
        {
            return false;
        }

        _preview = Compute(kind, start, p, e);
        _backdrop.PreviewFurniture(_preview);
        RenderChrome();
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (_drag is not { } kind || _dragStart is not { } start)
        {
            return false;
        }

        var final = Compute(kind, start, p, e);
        _drag = null;
        _dragStart = null;
        _preview = null;
        if (HasChanged(start, final))
        {
            ChangeRequested?.Invoke(this, new FurnitureChangeEventArgs(start, final, kind));
        }
        else
        {
            _backdrop.PreviewFurniture(start);
        }

        RenderChrome();
        return true;
    }

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key)
    {
        if (key is VirtualKey.Delete or VirtualKey.Back && Active && IsEditable && SelectedFurniture is { } f)
        {
            DeleteRequested?.Invoke(this, f);
            return true;
        }

        return false;
    }

    private void BeginDrag(FurnitureEditKind kind, FurnitureDto start, PlanPoint pointer, (int X, int Y) handle)
    {
        _drag = kind;
        _dragStart = start;
        _dragPointerStart = pointer;
        _dragHandle = handle;
        _preview = start;
    }

    private void CancelDrag()
    {
        if (_drag is null)
        {
            return;
        }

        var start = _dragStart;
        _drag = null;
        _dragStart = null;
        _preview = null;
        if (start is not null)
        {
            _backdrop.PreviewFurniture(start);
        }
    }

    private static bool HasChanged(FurnitureDto a, FurnitureDto b) =>
        Math.Abs(a.Center.X - b.Center.X) > 1e-6 || Math.Abs(a.Center.Y - b.Center.Y) > 1e-6
        || Math.Abs(a.WidthPx - b.WidthPx) > 1e-6 || Math.Abs(a.DepthPx - b.DepthPx) > 1e-6
        || Math.Abs(a.RotationDeg - b.RotationDeg) > 1e-6;

    // ===================== Matemática del gesto =====================

    private FurnitureDto Compute(FurnitureEditKind kind, FurnitureDto start, PlanPoint p, PointerRoutedEventArgs? e)
        => kind switch
        {
            FurnitureEditKind.Move => ComputeMove(start, p, e),
            FurnitureEditKind.Resize => ComputeResize(start, p, e),
            _ => ComputeRotate(start, p, e),
        };

    private FurnitureDto ComputeMove(FurnitureDto start, PlanPoint p, PointerRoutedEventArgs? e)
    {
        var dx = p.X - _dragPointerStart.X;
        var dy = p.Y - _dragPointerStart.Y;
        if (Math.Sqrt((dx * dx) + (dy * dy)) < MoveThresholdPx / _zoom)
        {
            return start;
        }

        var center = new PlanPoint(start.Center.X + dx, start.Center.Y + dy);
        var step = EffectiveSnapStep(e);
        if (step > 0)
        {
            center = GridSnap.Snap(center, step);
        }

        return start with { Center = PlanCoordinates.Sanitize(center) };
    }

    private FurnitureDto ComputeRotate(FurnitureDto start, PlanPoint p, PointerRoutedEventArgs? e)
    {
        var delta = RoomRotationMath.DragDelta(start.Center, _dragPointerStart, p);
        var angle = FurnitureGeometry.NormalizeDegrees(start.RotationDeg + delta);
        if (e is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift))
        {
            angle = FurnitureGeometry.NormalizeDegrees(RoomRotationMath.Snap(angle, RoomRotationMath.SnapStepDeg));
        }

        return start with { RotationDeg = angle };
    }

    private FurnitureDto ComputeResize(FurnitureDto start, PlanPoint p, PointerRoutedEventArgs? e)
    {
        var (hx, hy) = _dragHandle;
        var rad = -start.RotationDeg * Math.PI / 180;
        var dx = p.X - _dragPointerStart.X;
        var dy = p.Y - _dragPointerStart.Y;
        var lx = (dx * Math.Cos(rad)) - (dy * Math.Sin(rad));
        var ly = (dx * Math.Sin(rad)) + (dy * Math.Cos(rad));
        var w = start.WidthPx + (hx * lx);
        var d = start.DepthPx + (hy * ly);

        var keepRatio = FurnitureCatalog.Get(start.Kind).IsCircular
            || (e is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift));
        var step = EffectiveSnapStep(e);
        if (keepRatio)
        {
            var scale = (hx != 0 && hy != 0) ? Math.Max(w / start.WidthPx, d / start.DepthPx) : (hx != 0 ? w / start.WidthPx : d / start.DepthPx);
            var minScale = MinSizePx / Math.Min(start.WidthPx, start.DepthPx);
            scale = Math.Max(minScale, scale);
            w = start.WidthPx * scale;
            d = start.DepthPx * scale;
        }
        else if (step > 0)
        {
            var snapped = GridSnap.Snap(new PlanPoint(w, d), step);
            if (hx != 0) { w = snapped.X; }
            if (hy != 0) { d = snapped.Y; }
        }

        w = Math.Max(MinSizePx, w);
        d = Math.Max(MinSizePx, d);

        // El lado opuesto al asa queda fijo: el centro se desplaza media variación a lo largo del eje local.
        var shiftX = hx * (w - start.WidthPx) / 2;
        var shiftY = hy * (d - start.DepthPx) / 2;
        var cos = Math.Cos(-rad);
        var sin = Math.Sin(-rad);
        var center = new PlanPoint(start.Center.X + ((shiftX * cos) - (shiftY * sin)), start.Center.Y + ((shiftX * sin) + (shiftY * cos)));
        return start with { Center = center, WidthPx = w, DepthPx = d };
    }

    // ===================== Hit-test =====================

    private FurnitureDto? HitBody(PlanPoint p)
    {
        var list = _plan?.Furniture;
        if (list is null)
        {
            return null;
        }

        // Los de mayor ZOrder se pintan encima: se prueban primero.
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (FurnitureGeometry.Contains(p, list[i]))
            {
                return list[i];
            }
        }

        return null;
    }

    private (FurnitureEditKind Kind, (int X, int Y) Handle)? HitHandle(FurnitureDto f, PlanPoint p)
    {
        var radius = HitPx / _zoom;
        var rotate = LocalToWorld(f, 0, (-f.DepthPx / 2) - (RotateOffsetPx / _zoom));
        if (Dist(rotate, p) <= radius)
        {
            return (FurnitureEditKind.Rotate, (0, 0));
        }

        foreach (var (hx, hy) in Handles)
        {
            var pos = LocalToWorld(f, hx * f.WidthPx / 2, hy * f.DepthPx / 2);
            if (Dist(pos, p) <= radius)
            {
                return (FurnitureEditKind.Resize, (hx, hy));
            }
        }

        return null;
    }

    private static readonly (int X, int Y)[] Handles =
    {
        (-1, -1), (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0),
    };

    private static double Dist(PlanPoint a, PlanPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private static PlanPoint LocalToWorld(FurnitureDto f, double lx, double ly)
    {
        var rad = f.RotationDeg * Math.PI / 180;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);
        return new PlanPoint(f.Center.X + ((lx * cos) - (ly * sin)), f.Center.Y + ((lx * sin) + (ly * cos)));
    }

    // ===================== Cromo de selección =====================

    private void RenderChrome()
    {
        Children.Clear();
        var f = _preview ?? SelectedFurniture;
        if (f is null || !_showFurniture)
        {
            return;
        }

        var accent = Palette.Accent;
        var thickness = 1.5 / _zoom;
        var outline = new Polygon
        {
            Stroke = accent,
            StrokeThickness = thickness,
            StrokeDashArray = FloorPlanBrushCache.Dash(4, 3),
            IsHitTestVisible = false,
        };
        foreach (var (cx, cy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
        {
            var w = LocalToWorld(f, cx * f.WidthPx / 2, cy * f.DepthPx / 2);
            outline.Points.Add(new Point(w.X, w.Y));
        }

        Children.Add(outline);
        if (!IsEditable || f.IsLocked)
        {
            return;
        }

        var size = HandlePx / _zoom;
        foreach (var (hx, hy) in Handles)
        {
            var pos = LocalToWorld(f, hx * f.WidthPx / 2, hy * f.DepthPx / 2);
            var handle = new Rectangle
            {
                Width = size,
                Height = size,
                Fill = Palette.Elevated,
                Stroke = accent,
                StrokeThickness = thickness,
                RenderTransform = new RotateTransform { Angle = f.RotationDeg, CenterX = size / 2, CenterY = size / 2 },
                IsHitTestVisible = false,
            };
            SetLeft(handle, pos.X - (size / 2));
            SetTop(handle, pos.Y - (size / 2));
            Children.Add(handle);
        }

        var top = LocalToWorld(f, 0, -f.DepthPx / 2);
        var knob = LocalToWorld(f, 0, (-f.DepthPx / 2) - (RotateOffsetPx / _zoom));
        Children.Add(new Line
        {
            X1 = top.X,
            Y1 = top.Y,
            X2 = knob.X,
            Y2 = knob.Y,
            Stroke = accent,
            StrokeThickness = thickness,
            IsHitTestVisible = false,
        });
        var knobSize = size * 1.3;
        var knobShape = new Ellipse
        {
            Width = knobSize,
            Height = knobSize,
            Fill = accent,
            IsHitTestVisible = false,
        };
        SetLeft(knobShape, knob.X - (knobSize / 2));
        SetTop(knobShape, knob.Y - (knobSize / 2));
        Children.Add(knobShape);
    }
}
