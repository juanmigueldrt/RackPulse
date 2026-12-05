using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.FloorPlan;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Tipo de gesto de edición de una pared.</summary>
public enum WallEditKind
{
    /// <summary>Mover la pared entera.</summary>
    Move,

    /// <summary>Arrastrar un extremo (P1 o P2).</summary>
    Endpoint,

    /// <summary>Arrastrar el tirador central de curvatura.</summary>
    Curvature,
}

/// <summary>Gesto de edición de pared terminado (el llamador lo persiste con <c>UpdateWallAsync</c>).</summary>
/// <param name="Original">Estado antes del gesto.</param>
/// <param name="Updated">Estado tras el gesto.</param>
/// <param name="Kind">Tipo de gesto.</param>
public sealed record WallChangeEventArgs(FloorPlanWallDto Original, FloorPlanWallDto Updated, WallEditKind Kind);

/// <summary>
/// Editor de planos v2 · Capa de entrada de las paredes. Va entre la selección de salas y el mobiliario. La pared se pinta
/// en <see cref="RackPlanBackdropLayer"/>; esta capa gestiona selección, arrastre de P1/P2, tirador central de curvatura
/// y mover la pared entera, con vista previa incremental, y dibuja el cromo (nodos, tirador, guías y cotas) con tamaño
/// constante en pantalla. Sin selección no hace trabajo en <see cref="HandlePointerMoved"/>.
/// </summary>
public sealed partial class WallLayer : FloorPlanLayer
{
    private const double HandlePx = 9;
    private const double HitPx = 8;
    private const double ExtraHitPx = 6;
    private const double MoveThresholdPx = 2;

    private readonly RackPlanBackdropLayer _backdrop;
    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private FloorPlanWallId? _selectedId;
    private double _zoom = 1;
    private bool _showWalls = true;

    private WallEditKind? _drag;
    private int _dragEnd; // 1 = P1, 2 = P2
    private FloorPlanWallDto? _dragStart;
    private PlanPoint _dragPointerStart;
    private FloorPlanWallDto? _preview;
    private WallSnapKind _lastSnap;

    public WallLayer(RackPlanBackdropLayer backdrop)
    {
        _backdrop = backdrop;
        IsHitTestVisible = false;
    }

    /// <summary>La selección cambió (nulo = ninguna).</summary>
    public event EventHandler<FloorPlanWallDto?>? SelectionChanged;

    /// <summary>Un gesto terminó con cambios.</summary>
    public event EventHandler<WallChangeEventArgs>? ChangeRequested;

    /// <summary>Supr / Retroceso sobre la pared seleccionada.</summary>
    public event EventHandler<FloorPlanWallDto>? DeleteRequested;

    /// <summary>Permite editar (permiso EditRacks). Sin permiso la pared se selecciona pero no se mueve ni se borra.</summary>
    public bool IsEditable { get; set; }

    /// <summary>Condición dinámica de actividad (herramienta Seleccionar); nulo = siempre.</summary>
    public Func<bool>? ActiveGate { get; set; }

    /// <summary>Capa visible: oculta, no se pinta, no recibe puntero y se limpia la selección.</summary>
    public bool ShowWalls
    {
        get => _showWalls;
        set
        {
            if (_showWalls == value)
            {
                return;
            }

            _showWalls = value;
            _backdrop.ShowWalls = value;
            if (!value)
            {
                CancelDrag();
                SelectedId = null;
            }

            RenderChrome();
        }
    }

    /// <summary>Zoom del visor: nodos, tirador y cotas mantienen tamaño constante en pantalla.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                _backdrop.Zoom = z;
                if (_selectedId is not null)
                {
                    RenderChrome();
                }
            }
        }
    }

    /// <summary>Hay un gesto en curso.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>Pared seleccionada, o nula.</summary>
    public FloorPlanWallId? SelectedId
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
            SelectionChanged?.Invoke(this, SelectedWall);
        }
    }

    /// <summary>Pared seleccionada (del plano cargado), o nula.</summary>
    public FloorPlanWallDto? SelectedWall =>
        _selectedId is { } id ? _plan?.Walls?.FirstOrDefault(w => w.Id == id) : null;

    /// <summary>Paredes del plano cargado.</summary>
    public IReadOnlyList<FloorPlanWallDto> Walls => _plan?.Walls ?? Array.Empty<FloorPlanWallDto>();

    private bool Active => _showWalls && (ActiveGate?.Invoke() ?? true);

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        CancelDrag();
        _preview = null;
        _plan = plan;
        if (_selectedId is { } id && plan.Walls?.Any(w => w.Id == id) != true)
        {
            _selectedId = null;
            SelectionChanged?.Invoke(this, null);
        }
        else if (_selectedId is not null)
        {
            SelectionChanged?.Invoke(this, SelectedWall); // refresca el panel con los valores recargados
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
        if (SelectedWall is { } w)
        {
            _backdrop.PreviewWall(w);
        }

        RenderChrome();
    }

    /// <summary>Muestra un estado provisional (panel de propiedades) sin persistir: pinta pared y cromo.</summary>
    /// <param name="wall">Estado provisional de la pared seleccionada.</param>
    public void ShowPreview(FloorPlanWallDto wall)
    {
        _preview = wall;
        _backdrop.PreviewWall(wall);
        RenderChrome();
    }

    /// <summary>Quita el estado provisional del panel y vuelve al plano cargado.</summary>
    public void ClearPreview()
    {
        if (_preview is null || _drag is not null)
        {
            return;
        }

        _preview = null;
        RevertPreview();
    }

    /// <summary>Selecciona la pared bajo un punto (AutoVerify y pruebas).</summary>
    /// <param name="p">Punto del plano.</param>
    /// <returns>Verdadero si se seleccionó una pared.</returns>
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

        if (props.IsLeftButtonPressed && IsEditable && SelectedWall is { } selected && HitHandle(selected, p) is { } handle)
        {
            Begin(handle.Kind, selected, p, handle.End);
            return true;
        }

        if (HitBody(p) is not { } hit)
        {
            if (_selectedId is not null)
            {
                SelectedId = null; // un clic vacío deselecciona y deja pasar el evento.
            }

            return false;
        }

        SelectedId = hit.Id;
        if (props.IsLeftButtonPressed && IsEditable)
        {
            Begin(WallEditKind.Move, hit, p, 0);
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
        _backdrop.PreviewWall(_preview);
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
        ReportSnap(null);
        _lastSnap = WallSnapKind.None;
        if (HasChanged(start, final))
        {
            ChangeRequested?.Invoke(this, new WallChangeEventArgs(start, final, kind));
        }
        else
        {
            _backdrop.PreviewWall(start);
        }

        RenderChrome();
        return true;
    }

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key)
    {
        if (key is VirtualKey.Delete or VirtualKey.Back && Active && IsEditable && SelectedWall is { } w)
        {
            DeleteRequested?.Invoke(this, w);
            return true;
        }

        return false;
    }

    private void Begin(WallEditKind kind, FloorPlanWallDto start, PlanPoint pointer, int end)
    {
        _drag = kind;
        _dragStart = start;
        _dragPointerStart = pointer;
        _dragEnd = end;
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
        ReportSnap(null);
        if (start is not null)
        {
            _backdrop.PreviewWall(start);
        }
    }

    private static bool HasChanged(FloorPlanWallDto a, FloorPlanWallDto b) =>
        Math.Abs(a.P1.X - b.P1.X) > 1e-6 || Math.Abs(a.P1.Y - b.P1.Y) > 1e-6
        || Math.Abs(a.P2.X - b.P2.X) > 1e-6 || Math.Abs(a.P2.Y - b.P2.Y) > 1e-6
        || Math.Abs(a.SweepDeg - b.SweepDeg) > 1e-6;

    // ===================== Matemática del gesto =====================

    private FloorPlanWallDto Compute(WallEditKind kind, FloorPlanWallDto start, PlanPoint p, PointerRoutedEventArgs? e)
        => kind switch
        {
            WallEditKind.Move => ComputeMove(start, p, e),
            WallEditKind.Endpoint => ComputeEndpoint(start, p, e),
            _ => ComputeCurvature(start, p, e),
        };

    private FloorPlanWallDto ComputeMove(FloorPlanWallDto start, PlanPoint p, PointerRoutedEventArgs? e)
    {
        var dx = p.X - _dragPointerStart.X;
        var dy = p.Y - _dragPointerStart.Y;
        _lastSnap = WallSnapKind.None;
        if (Math.Sqrt((dx * dx) + (dy * dy)) < MoveThresholdPx / _zoom)
        {
            return start;
        }

        var p1 = new PlanPoint(start.P1.X + dx, start.P1.Y + dy);
        var step = EffectiveSnapStep(e);
        if (step > 0)
        {
            var snapped = GridSnap.Snap(p1, step);
            dx += snapped.X - p1.X;
            dy += snapped.Y - p1.Y;
        }

        return start with
        {
            P1 = PlanCoordinates.Sanitize(new PlanPoint(start.P1.X + dx, start.P1.Y + dy)),
            P2 = PlanCoordinates.Sanitize(new PlanPoint(start.P2.X + dx, start.P2.Y + dy)),
        };
    }

    private FloorPlanWallDto ComputeEndpoint(FloorPlanWallDto start, PlanPoint p, PointerRoutedEventArgs? e)
    {
        var fixedEnd = _dragEnd == 1 ? start.P2 : start.P1;
        var moved = p;
        _lastSnap = WallSnapKind.None;
        if (e is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift))
        {
            moved = AngleStep(fixedEnd, p);
        }
        else if (!IsAltDown(e))
        {
            var r = WallGeometry.Snap(p, WallUi.SnapVertices(_plan, start.Id), WallUi.SnapWalls(_plan, start.Id), WallUi.SnapRadiusScreenPx / _zoom, EffectiveSnapStep(e));
            moved = r.Point;
            _lastSnap = r.Kind;
        }

        moved = PlanCoordinates.Sanitize(moved);
        var dx = moved.X - fixedEnd.X;
        var dy = moved.Y - fixedEnd.Y;
        if (Math.Sqrt((dx * dx) + (dy * dy)) < WallGeometry.MinChordPx)
        {
            return start;
        }

        return _dragEnd == 1 ? start with { P1 = moved } : start with { P2 = moved };
    }

    private FloorPlanWallDto ComputeCurvature(FloorPlanWallDto start, PlanPoint p, PointerRoutedEventArgs? e)
    {
        var snap = e is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)
            ? WallSweepSnap.Step15
            : IsAltDown(e) ? WallSweepSnap.None : WallSweepSnap.Presets;
        _lastSnap = WallSnapKind.None;
        return start with { SweepDeg = WallGeometry.SweepFromHandle(start.P1, start.P2, p, snap) };
    }

    /// <summary>Punto a la misma distancia de <paramref name="origin"/> con el ángulo redondeado a pasos de 15°.</summary>
    internal static PlanPoint AngleStep(PlanPoint origin, PlanPoint p)
    {
        var dx = p.X - origin.X;
        var dy = p.Y - origin.Y;
        var len = Math.Sqrt((dx * dx) + (dy * dy));
        var step = WallGeometry.ShiftStepDeg * Math.PI / 180.0;
        var ang = Math.Round(Math.Atan2(dy, dx) / step) * step;
        return new PlanPoint(origin.X + (len * Math.Cos(ang)), origin.Y + (len * Math.Sin(ang)));
    }

    // ===================== Hit-test =====================

    private FloorPlanWallDto? HitBody(PlanPoint p)
    {
        var list = _plan?.Walls;
        if (list is null)
        {
            return null;
        }

        var ppm = WallUi.Scale(_plan);
        var tol = ExtraHitPx / _zoom;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            var w = list[i];
            var half = Math.Max(WallGeometry.CmToPx(w.ThicknessCm, ppm), 1.0 / _zoom) / 2;
            if (WallGeometry.HitTest(p, w.P1, w.P2, w.SweepDeg, half, tol))
            {
                return w;
            }
        }

        return null;
    }

    private (WallEditKind Kind, int End)? HitHandle(FloorPlanWallDto w, PlanPoint p)
    {
        var radius = HitPx / _zoom;
        var info = WallGeometry.Describe(w.P1, w.P2, w.SweepDeg);
        if (Dist(info.Handle, p) <= radius)
        {
            return (WallEditKind.Curvature, 0);
        }

        if (Dist(w.P1, p) <= radius)
        {
            return (WallEditKind.Endpoint, 1);
        }

        if (Dist(w.P2, p) <= radius)
        {
            return (WallEditKind.Endpoint, 2);
        }

        return null;
    }

    private static double Dist(PlanPoint a, PlanPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    // ===================== Cromo =====================

    private void RenderChrome()
    {
        Children.Clear();
        var w = _preview ?? SelectedWall;
        if (w is null || !_showWalls)
        {
            return;
        }

        var palette = Palette;
        var accent = palette.Accent;
        var thin = 1.5 / _zoom;
        var ppm = WallUi.Scale(_plan);
        var info = WallGeometry.Describe(w.P1, w.P2, w.SweepDeg);

        Children.Add(new Path
        {
            Data = WallVisual.BuildGeometry(w),
            Stroke = accent,
            StrokeThickness = thin,
            StrokeDashArray = FloorPlanBrushCache.Dash(4, 3),
            IsHitTestVisible = false,
        });

        var curvatureDrag = _drag == WallEditKind.Curvature;
        if (curvatureDrag || (_drag == WallEditKind.Endpoint && !info.IsStraight))
        {
            Children.Add(new Line
            {
                X1 = w.P1.X,
                Y1 = w.P1.Y,
                X2 = w.P2.X,
                Y2 = w.P2.Y,
                Stroke = palette.WallGuide,
                StrokeThickness = thin,
                StrokeDashArray = FloorPlanBrushCache.Dash(5, 4),
                IsHitTestVisible = false,
            });
            if (!info.IsStraight)
            {
                var d = info.Radius * 2;
                var circle = new Ellipse
                {
                    Width = d,
                    Height = d,
                    Stroke = palette.WallGuide,
                    StrokeThickness = thin,
                    StrokeDashArray = FloorPlanBrushCache.Dash(5, 4),
                    IsHitTestVisible = false,
                };
                SetLeft(circle, info.Center.X - info.Radius);
                SetTop(circle, info.Center.Y - info.Radius);
                Children.Add(circle);
            }
        }

        if (IsEditable)
        {
            var size = HandlePx / _zoom;
            AddNode(w.P1, "P1", size, thin, palette);
            AddNode(w.P2, "P2", size, thin, palette);
            var knobSize = size * 1.3;
            var knob = new Ellipse { Width = knobSize, Height = knobSize, Fill = accent, Stroke = palette.Elevated, StrokeThickness = thin, IsHitTestVisible = false };
            SetLeft(knob, info.Handle.X - (knobSize / 2));
            SetTop(knob, info.Handle.Y - (knobSize / 2));
            Children.Add(knob);
        }

        // Cotas en vivo (píldoras con tamaño constante en pantalla).
        var lines = new List<string>();
        if (curvatureDrag)
        {
            lines.Add(WallUi.Degrees(w.SweepDeg));
            if (!info.IsStraight)
            {
                lines.Add(WallUi.Format("FloorPlanEditor_WallPillRadius", "R {0} m", WallUi.Meters(info.Radius, ppm)));
            }

            lines.Add(WallUi.Format("FloorPlanEditor_WallPillArc", "Arco {0} m", WallUi.Meters(info.Length, ppm)));
        }
        else
        {
            if (_drag == WallEditKind.Endpoint)
            {
                lines.Add(WallUi.Format("FloorPlanEditor_WallPillLength", "{0} m", WallUi.Meters(info.Length, ppm)));
            }

            lines.Add(WallUi.Format("FloorPlanEditor_WallPillThickness", "{0} cm", string.Format(System.Globalization.CultureInfo.CurrentCulture, "{0:0.#}", w.ThicknessCm)));
        }

        var y = info.Handle.Y + (16 / _zoom);
        foreach (var text in lines)
        {
            Children.Add(WallUi.Pill(text, palette, _zoom, info.Handle.X + (14 / _zoom), y, accent: true));
            y += 22 / _zoom;
        }

        if (_drag is not null && WallUi.SnapText(_lastSnap) is { } snapText)
        {
            Children.Add(WallUi.Pill(snapText, palette, _zoom, info.Handle.X + (14 / _zoom), y, accent: false));
        }
    }

    private void AddNode(PlanPoint at, string label, double size, double thin, PortBrushPalette palette)
    {
        var node = new Rectangle { Width = size, Height = size, Fill = palette.Elevated, Stroke = palette.Accent, StrokeThickness = thin, IsHitTestVisible = false };
        SetLeft(node, at.X - (size / 2));
        SetTop(node, at.Y - (size / 2));
        Children.Add(node);
        var text = new TextBlock { Text = label, Foreground = palette.TextSecondary, FontFamily = palette.MonoFont, FontSize = 10 / _zoom, IsHitTestVisible = false };
        SetLeft(text, at.X + (size * 0.8));
        SetTop(text, at.Y - (size * 1.7));
        Children.Add(text);
    }
}
