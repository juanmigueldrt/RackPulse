using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Services;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Herramienta de dibujo de salas.</summary>
public enum RoomDrawingMode
{
    /// <summary>Apagada (no consume eventos).</summary>
    Inactive,

    /// <summary>Rectángulo: clic en la esquina A, clic en la esquina opuesta.</summary>
    Rectangle,

    /// <summary>Polígono: clic por vértice; se cierra en el primer vértice, con doble clic, Enter o «Cerrar polígono».</summary>
    Polygon,
}

/// <summary>Contorno dibujado y validado, listo para el diálogo de alta.</summary>
/// <param name="ShapeKind">Forma.</param>
/// <param name="Outline">Vértices (px de plano).</param>
/// <param name="Overlaps">Salas existentes con las que solapa.</param>
/// <param name="AreaM2">Área en m² (0 si la planta no tiene escala).</param>
public sealed record RoomShapeDrawnEventArgs(RoomShapeKind ShapeKind, IReadOnlyList<PlanPoint> Outline, IReadOnlyList<RoomDto> Overlaps, double AreaM2);

/// <summary>
/// Herramienta interactiva «Sala rectángulo» / «Sala polígono» (P1 · ORC-212), capa del <see cref="FloorPlanCanvas"/> encima
/// de racks y cables. Sigue el patrón de <see cref="ScaleCalibrationLayer"/>: inactiva no consume ningún evento, así no
/// interfiere con el pan/zoom, el trazado UTP en L ni la calibración. Muestra una vista previa con medidas en metros
/// (según <see cref="FloorPlanDto.PxPerMeter"/>) y la pinta en rojo si solapa con otra sala (<see cref="RoomGeometryHelper.FindOverlaps"/>).
/// </summary>
public sealed partial class RoomDrawingLayer : FloorPlanLayer
{
    /// <summary>Lado mínimo de una sala (m).</summary>
    public const double MinSideMeters = 0.5;

    /// <summary>Área mínima de una sala (m²).</summary>
    public const double MinAreaM2 = 0.25;

    /// <summary>Lado mínimo absoluto (px) aunque la escala sea muy pequeña.</summary>
    public const double MinSidePx = 6;

    /// <summary>Radio (px de plano) del imán al primer vértice.</summary>
    public const double SnapRadiusPx = 12;

    private const double VertexRadius = 4;
    private const double DoubleClickMs = 450;
    private const double DoubleClickDistancePx = 6;

    private readonly Polygon _preview = new() { StrokeThickness = 2, IsHitTestVisible = false, StrokeLineJoin = PenLineJoin.Miter };
    private readonly Polyline _path = new() { StrokeThickness = 2, IsHitTestVisible = false, StrokeLineJoin = PenLineJoin.Miter };
    private readonly Line _guide = new() { StrokeThickness = 2, IsHitTestVisible = false, StrokeDashArray = new DoubleCollection { 4, 3 } };
    private readonly Ellipse _snapRing = new() { Width = SnapRadiusPx * 2, Height = SnapRadiusPx * 2, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Canvas _vertices = new() { IsHitTestVisible = false };
    private readonly Border _badge = new() { Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private readonly TextBlock _badgeText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly List<PlanPoint> _points = new();
    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private PlanPoint _hover;
    private bool _hasHover;
    private DateTime _lastClick = DateTime.MinValue;
    private PlanPoint _lastClickPoint;
    private IReadOnlyList<RoomDto> _liveOverlaps = Array.Empty<RoomDto>();
    private readonly ScaleTransform _badgeScale = new() { ScaleX = 1, ScaleY = 1 };
    private double _zoom = 1.0;
    private double _step;   // ORC-237: paso de ajuste efectivo del último gesto (0 con Alt o sin ajuste).
    private bool _alt;      // ORC-237: Alt mantenido en el último gesto (trazo libre).

    // OPT-B1 (ORC-240): marcadores de vértice reutilizables, índice de solapes de las salas fijas (por plano) y caché del
    // texto/medida de la insignia para no formatear ni medir en cada PointerMoved si no cambia.
    private readonly FloorPlanVisualPool<Ellipse> _vertexPool;
    private RoomOverlapIndex? _overlapIndex;
    private FloorPlanDto? _overlapIndexPlan;
    private string? _badgeMeasuredText;
    private double _badgeMeasuredZoom = double.NaN;
    private Size _badgeDesired;
    private string? _hudFormat;
    private string? _hudFormatPx;

    public RoomDrawingLayer()
    {
        IsHitTestVisible = false;
        _badge.Child = _badgeText;
        _badge.RenderTransform = _badgeScale;
        Children.Add(_preview);
        Children.Add(_path);
        Children.Add(_guide);
        Children.Add(_snapRing);
        Children.Add(_vertices);
        Children.Add(_badge);
        _vertexPool = new FloorPlanVisualPool<Ellipse>(_vertices, () => new Ellipse
        {
            Width = VertexRadius * 2,
            Height = VertexRadius * 2,
            StrokeThickness = 2,
            IsHitTestVisible = false,
        });
        Loaded += (_, _) => ApplyTheme();
        Reset();
    }

    /// <summary>Herramienta activa.</summary>
    public RoomDrawingMode Mode { get; private set; } = RoomDrawingMode.Inactive;

    /// <summary>Indica si la herramienta está activa.</summary>
    public bool IsActive => Mode != RoomDrawingMode.Inactive;

    /// <summary>Vértices fijados (polígono) o la esquina A (rectángulo).</summary>
    public int VertexCount => _points.Count;

    /// <summary>Indica si el polígono puede cerrarse (≥ 3 vértices).</summary>
    public bool CanClose => Mode == RoomDrawingMode.Polygon && _points.Count >= 3;

    /// <summary>Indica si la vista previa solapa ahora mismo con otra sala.</summary>
    public bool HasLiveOverlap => _liveOverlaps.Count > 0;

    /// <summary>Texto de ayuda de la fase actual (para el banner de la página).</summary>
    public string HintText => Mode switch
    {
        RoomDrawingMode.Rectangle when _points.Count == 0 => "Sala rectángulo: clic en la primera esquina (Esc para cancelar)",
        RoomDrawingMode.Rectangle => "Sala rectángulo: clic en la esquina opuesta (Esc o clic derecho para cancelar)",
        RoomDrawingMode.Polygon when _points.Count == 0 => "Sala polígono: clic para colocar el primer vértice (Esc para cancelar)",
        RoomDrawingMode.Polygon when _points.Count < 3 => "Sala polígono: clic para añadir vértices · Retroceso / clic derecho quita el último · Esc cancela",
        RoomDrawingMode.Polygon => "Sala polígono: clic en el primer vértice, doble clic, Enter o «Cerrar polígono» para terminar",
        _ => string.Empty,
    };

    /// <summary>Cambió la fase, el número de vértices o el estado de solape.</summary>
    public event EventHandler? PhaseChanged;

    /// <summary>Se completó un contorno válido.</summary>
    public event EventHandler<RoomShapeDrawnEventArgs>? ShapeDrawn;

    /// <summary>El contorno no era válido (demasiado pequeño, degenerado o cruzado); la herramienta sigue activa.</summary>
    public event EventHandler<string>? Rejected;

    /// <summary>El usuario canceló (Esc / clic derecho sin vértices).</summary>
    public event EventHandler? Canceled;

    /// <summary>Escala de la planta (px/m), o 0 si no hay plano.</summary>
    public double PxPerMeter => _plan?.PxPerMeter ?? 0;

    /// <summary>ORC-237 · Zoom del visor (imán de cierre, guía y HUD de tamaño constante en pantalla).</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1.0;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                if (IsActive)
                {
                    Redraw();
                }
            }
        }
    }

    /// <summary>ORC-237 · Punto vivo acoplado (octilineal en polígono, rejilla en rectángulo), o nulo sin cursor.</summary>
    public PlanPoint? LivePoint { get; private set; }

    /// <summary>ORC-237 · Longitud (m) del tramo vivo del polígono (0 sin escala o sin tramo).</summary>
    public double LiveLengthMeters { get; private set; }

    /// <summary>ORC-237 · Ángulo en pantalla (0..360°, antihorario desde +X) del tramo vivo del polígono.</summary>
    public double LiveAngleDeg { get; private set; }

    /// <summary>ORC-237 · Texto del HUD del tramo vivo (<c>FloorPlanEditor_DrawHud</c>).</summary>
    public string LiveHudText { get; private set; } = string.Empty;

    /// <summary>ORC-237 · Hay un gesto de dibujo en curso (al menos un vértice fijado).</summary>
    public bool IsDrawingInProgress => IsActive && _points.Count > 0;

    /// <summary>Radio del imán de cierre al vértice 0 en px de mundo (constante en pantalla).</summary>
    private double CloseRadius => SnapRadiusPx / _zoom;

    /// <summary>
    /// ORC-237 · Simula (sin persistir) un tramo octilineal del polígono para AutoVerify: activa «Polígono» si hace falta,
    /// fija <paramref name="anchor"/> como primer vértice (ajustado a la rejilla) y coloca el cursor en
    /// <paramref name="cursor"/>. Devuelve el texto del HUD; <see cref="LiveAngleDeg"/> queda con el ángulo acoplado.
    /// </summary>
    /// <param name="anchor">Primer vértice (px de mundo).</param>
    /// <param name="cursor">Posición del cursor (px de mundo).</param>
    /// <returns>Texto del HUD.</returns>
    public string SimulateOctilinearSegment(PlanPoint anchor, PlanPoint cursor)
    {
        if (Mode != RoomDrawingMode.Polygon)
        {
            Start(RoomDrawingMode.Polygon);
        }

        _points.Clear();
        _alt = false;
        _step = SnapContext.EffectiveStep;
        _points.Add(_step > 0 ? GridSnap.Snap(Clamp(anchor), _step) : Clamp(anchor));
        _hover = Clamp(cursor);
        _hasHover = true;
        Redraw();
        RaisePhase();
        return LiveHudText;
    }

    /// <summary>Activa la herramienta.</summary>
    /// <param name="mode">Rectángulo o polígono.</param>
    public void Start(RoomDrawingMode mode)
    {
        Reset();
        if (mode == RoomDrawingMode.Inactive)
        {
            Stop();
            return;
        }

        IsHitTestVisible = true;
        Mode = mode;
        RaisePhase();
    }

    /// <summary>Apaga la herramienta y borra la vista previa.</summary>
    public void Stop()
    {
        Reset();
        IsHitTestVisible = false;
        Mode = RoomDrawingMode.Inactive;
        RaisePhase();
    }

    /// <summary>Cancela el dibujo y avisa con <see cref="Canceled"/>.</summary>
    public void Cancel()
    {
        if (!IsActive)
        {
            return;
        }

        Stop();
        Canceled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Tras cerrar el diálogo de alta: vuelve a empezar con la misma herramienta.</summary>
    public void Restart()
    {
        var mode = Mode;
        if (mode != RoomDrawingMode.Inactive)
        {
            Start(mode);
        }
    }

    /// <summary>Quita el último vértice (polígono) o la esquina A (rectángulo).</summary>
    /// <returns>Verdadero si quitó alguno.</returns>
    public bool UndoLastVertex()
    {
        if (!IsActive || _points.Count == 0)
        {
            return false;
        }

        _points.RemoveAt(_points.Count - 1);
        Redraw();
        RaisePhase();
        return true;
    }

    /// <summary>Cierra el polígono (≥ 3 vértices) y lo valida.</summary>
    /// <returns>Verdadero si se cerró y era válido.</returns>
    public bool ClosePolygon()
    {
        if (!CanClose)
        {
            if (Mode == RoomDrawingMode.Polygon)
            {
                Rejected?.Invoke(this, "Un polígono necesita al menos 3 vértices.");
            }

            return false;
        }

        // ORC-237: el cierre respeta las 8 direcciones (codo a 45°/90° si hace falta); si no hay cierre simple válido se
        // avisa sin descartar el dibujo.
        var closed = OctilinearPath.TryClose(_points.ToArray(), _step);
        if (closed is null)
        {
            Rejected?.Invoke(this, UiText.Get(
                "FloorPlanEditor_CloseInvalid",
                "No hay un cierre a 45°/90° válido sin cruzar aristas: añade o quita un vértice y vuelve a intentarlo."));
            return false;
        }

        ReportSnap(null);
        return Complete(RoomShapeKind.Polygon, closed);
    }

    /// <summary>
    /// ORC-237 · Punto acoplado para el cursor <paramref name="raw"/>: en el polígono con vértices, tramo octilineal desde el
    /// último vértice (<see cref="OctilinearPath.Constrain"/>, longitud cuantizada al paso); en otro caso, la rejilla.
    /// Con Alt se devuelve el punto libre.
    /// </summary>
    private PlanPoint Acquire(PlanPoint raw)
    {
        if (_alt)
        {
            return raw;
        }

        if (Mode == RoomDrawingMode.Polygon && _points.Count > 0)
        {
            return OctilinearPath.Constrain(_points[^1], raw, _step);
        }

        return _step > 0 ? GridSnap.Snap(raw, _step) : raw;
    }

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        _plan = plan;
        if (IsActive)
        {
            Stop();
        }
    }

    public override void OnThemeChanged() => ApplyTheme();

    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        p = Clamp(p);
        _alt = IsAltDown(e);
        _step = EffectiveSnapStep(e);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            HandleRightClick();
            return true;
        }

        if (!props.IsLeftButtonPressed)
        {
            return true;
        }

        var isDoubleClick = RegisterClick(p);

        // ORC-237: rejilla por defecto (esquinas / primer vértice) y tramos octilineales en el polígono; Alt = libre.
        var raw = p;
        p = Acquire(raw);
        if (Mode == RoomDrawingMode.Rectangle)
        {
            HandleRectangleClick(p, raw);
        }
        else if (Mode == RoomDrawingMode.Polygon)
        {
            HandlePolygonClick(p, raw, isDoubleClick);
        }

        return true;
    }

    /// <summary>Clic derecho: en el polígono quita el último vértice; si no hay, cancela el dibujo.</summary>
    private void HandleRightClick()
    {
        if (Mode == RoomDrawingMode.Polygon && _points.Count > 0)
        {
            UndoLastVertex();
        }
        else
        {
            Cancel();
        }
    }

    /// <summary>Registra el clic y devuelve si forma un doble clic con el anterior (tiempo y distancia en pantalla).</summary>
    private bool RegisterClick(PlanPoint p)
    {
        var now = DateTime.UtcNow;
        var isDoubleClick = (now - _lastClick).TotalMilliseconds <= DoubleClickMs && RoomGeometryHelper.Distance(_lastClickPoint, p) <= DoubleClickDistancePx / _zoom;
        _lastClick = now;
        _lastClickPoint = p;
        return isDoubleClick;
    }

    /// <summary>Rectángulo: el primer clic fija una esquina; el segundo completa la sala.</summary>
    private void HandleRectangleClick(PlanPoint p, PlanPoint raw)
    {
        if (_points.Count == 0)
        {
            AddVertex(p, raw);
            return;
        }

        ReportSnap(null);
        Complete(RoomShapeKind.Rectangle, RoomGeometryHelper.RectToPolygon(RectOf(_points[0], p)));
    }

    /// <summary>Polígono: doble clic o clic sobre el primer vértice cierra; un clic repetido se ignora; si no, añade vértice.</summary>
    private void HandlePolygonClick(PlanPoint p, PlanPoint raw, bool isDoubleClick)
    {
        if (isDoubleClick && _points.Count > 0)
        {
            // El primer clic del doble clic ya fijó el último vértice: el segundo cierra (o se ignora si aún no hay 3).
            if (_points.Count >= 3)
            {
                ClosePolygon();
            }

            _lastClick = DateTime.MinValue;
            return;
        }

        if (_points.Count >= 3
            && (RoomGeometryHelper.Distance(_points[0], raw) <= CloseRadius || RoomGeometryHelper.Distance(_points[0], p) <= CloseRadius))
        {
            ClosePolygon();
            return;
        }

        if (_points.Count > 0 && RoomGeometryHelper.Distance(_points[^1], p) < 1)
        {
            return; // clic repetido en el mismo punto
        }

        AddVertex(p, raw);
    }

    private void AddVertex(PlanPoint p, PlanPoint raw)
    {
        _points.Add(p);
        _hover = raw;
        _hasHover = true;
        Redraw();
        RaisePhase();
    }

    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        // OPT-B0 (ORC-240): duración del manejador (solo RACKPULSE_PERF=1). «e» puede ser nulo en el barrido sintético.
        var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin(PerfPointerMoveMetric);
        _hover = Clamp(p);
        _hasHover = true;
        _alt = IsAltDown(e);
        _step = EffectiveSnapStep(e);
        Redraw();
        RackPulse.App.Diagnostics.PerfProbe.End(PerfPointerMoveMetric, perfStart);
        return true;
    }

    /// <summary>OPT-B0 (ORC-240): métrica de <see cref="HandlePointerMoved"/> en <c>PerfProbe</c>.</summary>
    internal const string PerfPointerMoveMetric = "editor.pointermove.drawing";

    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e) => IsActive;

    public override bool HandleKeyDown(VirtualKey key)
    {
        if (!IsActive)
        {
            return false;
        }

        switch (key)
        {
            case VirtualKey.Escape:
                Cancel();
                break;
            case VirtualKey.Back:
                UndoLastVertex();
                break;
            case VirtualKey.Enter:
                ClosePolygon();
                break;
        }

        // Mientras se dibuja, el resto de atajos del lienzo (Supr, R, Espacio…) no deben actuar.
        return true;
    }

    /// <summary>Valida el contorno (tamaño mínimo, no degenerado, no cruzado) y lanza <see cref="ShapeDrawn"/>.</summary>
    private bool Complete(RoomShapeKind kind, IReadOnlyList<PlanPoint> outline)
    {
        if (Validate(kind, outline) is { } error)
        {
            if (kind == RoomShapeKind.Rectangle)
            {
                // Clic accidental: vuelve a esperar la primera esquina.
                _points.Clear();
                Redraw();
                RaisePhase();
            }

            Rejected?.Invoke(this, error);
            return false;
        }

        var overlaps = _plan is null ? Array.Empty<RoomDto>() : RoomGeometryHelper.FindOverlaps(outline, _plan.Rooms);
        var areaM2 = PxPerMeter > 0 ? RoomGeometryHelper.Area(outline) / (PxPerMeter * PxPerMeter) : 0;

        // Deja la forma cerrada a la vista mientras se abre el diálogo.
        _points.Clear();
        _points.AddRange(outline);
        _hasHover = false;
        DrawClosed(outline, overlaps.Count > 0);
        ShapeDrawn?.Invoke(this, new RoomShapeDrawnEventArgs(kind, outline, overlaps, areaM2));
        return true;
    }

    /// <summary>Mensaje de error del contorno, o nulo si es válido.</summary>
    /// <param name="kind">Forma.</param>
    /// <param name="outline">Vértices.</param>
    /// <returns>Error, o nulo.</returns>
    public string? Validate(RoomShapeKind kind, IReadOnlyList<PlanPoint> outline)
    {
        var s = PxPerMeter > 0 ? PxPerMeter : 1;
        var minSide = Math.Max(MinSidePx, MinSideMeters * s);
        var minArea = Math.Max(MinSidePx * MinSidePx, MinAreaM2 * s * s);
        var box = RoomGeometryHelper.ComputeBoundingBox(outline);
        if (box.Width < minSide || box.Height < minSide)
        {
            return string.Create(CultureInfo.CurrentCulture, $"La sala es demasiado pequeña: cada lado debe medir al menos {MinSideMeters:0.##} m.");
        }

        if (kind == RoomShapeKind.Polygon && !RoomGeometryHelper.IsSimplePolygon(outline))
        {
            return "El polígono se cruza consigo mismo o repite vértices: redibuja el contorno sin aristas cruzadas.";
        }

        if (RoomGeometryHelper.Area(outline) < minArea)
        {
            return string.Create(CultureInfo.CurrentCulture, $"El contorno es degenerado: el área debe ser de al menos {MinAreaM2:0.##} m².");
        }

        return null;
    }

    private void Redraw()
    {
        // OPT-B1 (ORC-240): los marcadores de vértice se reutilizan; los que sobran se ocultan al terminar.
        _vertexPool.Begin();
        try
        {
            RedrawCore();
        }
        finally
        {
            _vertexPool.End();
        }
    }

    private void RedrawCore()
    {
        var palette = Palette;
        ResetLiveState();
        if (!IsActive)
        {
            SetOverlaps(Array.Empty<RoomDto>());
            ReportSnap(null);
            return;
        }

        if (_points.Count == 0)
        {
            // Antes del primer clic: el indicador muestra dónde caerá el primer vértice / esquina.
            SetOverlaps(Array.Empty<RoomDto>());
            if (_hasHover)
            {
                LivePoint = Acquire(_hover);
                ReportSnap(!_alt && _step > 0 ? LivePoint : null);
            }

            return;
        }

        if (Mode == RoomDrawingMode.Rectangle)
        {
            RedrawRectangle(palette);
            return;
        }

        RedrawPolygon(palette);
    }

    /// <summary>Oculta las figuras vivas y vacía los datos del HUD antes de redibujar.</summary>
    private void ResetLiveState()
    {
        _preview.Visibility = Visibility.Collapsed;
        _path.Visibility = Visibility.Collapsed;
        _guide.Visibility = Visibility.Collapsed;
        _snapRing.Visibility = Visibility.Collapsed;
        _badge.Visibility = Visibility.Collapsed;
        LivePoint = null;
        LiveLengthMeters = 0;
        LiveAngleDeg = 0;
        LiveHudText = string.Empty;
    }

    /// <summary>Rectángulo en curso: vista previa, esquina fija y medidas (m × m · m²).</summary>
    private void RedrawRectangle(PortBrushPalette palette)
    {
        var corner = _hasHover ? Acquire(_hover) : _points[0];
        LivePoint = corner;
        ReportSnap(!_alt && _step > 0 && _hasHover ? corner : null);
        var rect = RectOf(_points[0], corner);
        var outline = RoomGeometryHelper.RectToPolygon(rect);
        SetOverlaps(OverlapsOf(outline));
        SetPolygon(_preview, outline);
        _preview.Visibility = Visibility.Visible;
        AddVertexMarker(_points[0], palette);
        var label = string.Create(CultureInfo.CurrentCulture, $"{Meters(rect.Width)} × {Meters(rect.Height)} m");
        if (PxPerMeter > 0)
        {
            label += string.Create(CultureInfo.CurrentCulture, $" · {rect.Width * rect.Height / (PxPerMeter * PxPerMeter):0.#} m²");
        }

        ShowBadge(label + OverlapSuffix(), new PlanPoint(rect.X + (rect.Width / 2), rect.Y), above: true);
        ApplyStroke();
    }

    /// <summary>Polígono: tramos fijados + guía viva + relleno provisional (si hay ≥ 2 vértices).</summary>
    private void RedrawPolygon(PortBrushPalette palette)
    {
        DrawFixedPath(palette);
        var acquired = _hasHover ? Acquire(_hover) : _points[^1];
        var snapped = _points.Count >= 3 && _hasHover
            && (RoomGeometryHelper.Distance(_points[0], _hover) <= CloseRadius || RoomGeometryHelper.Distance(_points[0], acquired) <= CloseRadius);
        var live = snapped ? _points[0] : acquired;
        UpdatePolygonGuide(live, snapped);
        UpdatePolygonFill(live, snapped);
        if (snapped)
        {
            ShowCloseRing();
        }

        if (_hasHover)
        {
            ShowPolygonHud(live, snapped);
        }

        ApplyStroke();
    }

    private void DrawFixedPath(PortBrushPalette palette)
    {
        FloorPlanShapes.SetPoints(_path, _points); // OPT-B1: solo si cambian los vértices fijados.
        _path.Visibility = Visibility.Visible;
        foreach (var v in _points)
        {
            AddVertexMarker(v, palette);
        }
    }

    /// <summary>ORC-237: guía punteada sutil a lo largo de la dirección acoplada (0°, 45°, 90°…).</summary>
    private void UpdatePolygonGuide(PlanPoint live, bool snapped)
    {
        if (!_hasHover)
        {
            ReportSnap(null);
            return;
        }

        _guide.X1 = _points[^1].X;
        _guide.Y1 = _points[^1].Y;
        _guide.X2 = live.X;
        _guide.Y2 = live.Y;
        _guide.StrokeThickness = 1.25 / _zoom; // OPT-B1: el patrón de trazos se fija una vez (no un DoubleCollection por movimiento).
        _guide.Opacity = 0.85;
        _guide.Visibility = Visibility.Visible;
        LivePoint = live;
        ReportSnap(!_alt && !snapped ? live : null);
    }

    /// <summary>Relleno provisional y solapes del polígono candidato (vértices fijados + punto vivo).</summary>
    private void UpdatePolygonFill(PlanPoint live, bool snapped)
    {
        if (_points.Count < 3 && !(_points.Count >= 2 && _hasHover))
        {
            SetOverlaps(Array.Empty<RoomDto>());
            return;
        }

        var candidate = new List<PlanPoint>(_points.Count + 1);
        candidate.AddRange(_points);
        if (_hasHover && !snapped)
        {
            candidate.Add(live);
        }

        SetOverlaps(candidate.Count >= 3 ? OverlapsOf(candidate) : Array.Empty<RoomDto>());
        SetPolygon(_preview, candidate);
        _preview.Visibility = Visibility.Visible;
    }

    /// <summary>Anillo de cierre sobre el primer vértice.</summary>
    private void ShowCloseRing()
    {
        var r = CloseRadius;
        _snapRing.Width = r * 2;
        _snapRing.Height = r * 2;
        _snapRing.StrokeThickness = 2 / _zoom;
        SetLeft(_snapRing, _points[0].X - r);
        SetTop(_snapRing, _points[0].Y - r);
        _snapRing.Visibility = Visibility.Visible;
    }

    /// <summary>ORC-237: HUD junto al cursor con longitud (m) y ángulo en pantalla del tramo vivo.</summary>
    private void ShowPolygonHud(PlanPoint live, bool snapped)
    {
        var last = _points[^1];
        LiveAngleDeg = OctilinearPath.ScreenAngleDeg(last, live);
        LiveLengthMeters = OctilinearPath.LengthMeters(last, live, PxPerMeter);
        var angle = Math.Round(LiveAngleDeg) % 360;

        // OPT-B1 (ORC-240): el formato localizado se resuelve una vez (no UiText.Get en cada PointerMoved).
        var text = PxPerMeter > 0
            ? string.Format(CultureInfo.CurrentCulture, _hudFormat ??= UiText.Get("FloorPlanEditor_DrawHud", "Tramo {0} m · {1}°"), LiveLengthMeters.ToString("0.00", CultureInfo.CurrentCulture), angle.ToString("0", CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, _hudFormatPx ??= UiText.Get("FloorPlanEditor_DrawHudPx", "Tramo {0} px · {1}°"), RoomGeometryHelper.Distance(last, live).ToString("0", CultureInfo.CurrentCulture), angle.ToString("0", CultureInfo.CurrentCulture));
        LiveHudText = text;
        if (snapped)
        {
            text += " · cerrar";
        }

        ShowBadge(text + OverlapSuffix(), new PlanPoint(live.X + (14 / _zoom), live.Y + (14 / _zoom)), above: false, alignLeft: true);
    }

    private void DrawClosed(IReadOnlyList<PlanPoint> outline, bool overlap)
    {
        _vertexPool.Begin();
        _guide.Visibility = Visibility.Collapsed;
        _snapRing.Visibility = Visibility.Collapsed;
        _path.Visibility = Visibility.Collapsed;
        _badge.Visibility = Visibility.Collapsed;
        SetPolygon(_preview, outline);
        _preview.Visibility = Visibility.Visible;
        foreach (var v in outline)
        {
            AddVertexMarker(v, Palette);
        }

        _vertexPool.End();
        _liveOverlaps = overlap && _plan is not null ? OverlapIndex().FindOverlaps(outline) : Array.Empty<RoomDto>();
        ApplyStroke();
    }

    private IReadOnlyList<RoomDto> OverlapsOf(IReadOnlyList<PlanPoint> outline) =>
        _plan is null || outline.Count < 3 || RoomGeometryHelper.Area(outline) <= RoomGeometryHelper.Epsilon
            ? Array.Empty<RoomDto>()
            : OverlapIndex().FindOverlaps(outline);

    /// <summary>
    /// OPT-B1 (ORC-240) · Índice de solapes de las salas del plano actual (cajas envolventes precalculadas una vez por
    /// plano, no en cada PointerMoved). Mismo resultado que <see cref="RoomGeometryHelper.FindOverlaps"/>.
    /// </summary>
    private RoomOverlapIndex OverlapIndex()
    {
        if (_plan is not { } plan)
        {
            return RoomOverlapIndex.Empty;
        }

        if (_overlapIndex is null || !ReferenceEquals(_overlapIndexPlan, plan))
        {
            _overlapIndex = new RoomOverlapIndex(plan.Rooms);
            _overlapIndexPlan = plan;
        }

        return _overlapIndex;
    }

    private void SetOverlaps(IReadOnlyList<RoomDto> overlaps)
    {
        var changed = (overlaps.Count > 0) != (_liveOverlaps.Count > 0);
        _liveOverlaps = overlaps;
        if (changed)
        {
            RaisePhase();
        }
    }

    private string OverlapSuffix() => _liveOverlaps.Count switch
    {
        0 => string.Empty,
        1 => $" · ⚠ solapa con «{_liveOverlaps[0].Name}»",
        _ => $" · ⚠ solapa con {_liveOverlaps.Count} salas",
    };

    private string Meters(double px) => PxPerMeter > 0
        ? string.Create(CultureInfo.CurrentCulture, $"{px / PxPerMeter:0.00}")
        : string.Create(CultureInfo.CurrentCulture, $"{px:0}px");

    private void ShowBadge(string text, PlanPoint anchor, bool above, bool alignLeft = false)
    {
        _badge.Visibility = Visibility.Visible;
        _badgeScale.ScaleX = 1 / _zoom;
        _badgeScale.ScaleY = 1 / _zoom;

        // OPT-B1 (ORC-240): solo se vuelve a medir si cambia el texto o el zoom.
        if (!string.Equals(_badgeMeasuredText, text, StringComparison.Ordinal) || _badgeMeasuredZoom != _zoom)
        {
            _badgeText.Text = text;
            _badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _badgeDesired = _badge.DesiredSize;
            _badgeMeasuredText = text;
            _badgeMeasuredZoom = _zoom;
        }

        var w = _badgeDesired.Width / _zoom;
        var h = _badgeDesired.Height / _zoom;
        FloorPlanShapes.Place(_badge, alignLeft ? anchor.X : anchor.X - (w / 2), alignLeft ? anchor.Y : above ? anchor.Y - h - (6 / _zoom) : anchor.Y + (6 / _zoom));
        _badge.BorderBrush = _liveOverlaps.Count > 0 ? Palette.LinkDown : Palette.Accent;
    }

    private void AddVertexMarker(PlanPoint p, PortBrushPalette palette)
    {
        // OPT-B1 (ORC-240): marcador reutilizado del pool (llamar entre _vertexPool.Begin/End).
        var marker = _vertexPool.Next();
        marker.Fill = palette.Surface;
        marker.Stroke = _liveOverlaps.Count > 0 ? palette.LinkDown : palette.Accent;
        FloorPlanShapes.Place(marker, p.X - VertexRadius, p.Y - VertexRadius);
    }

    private void ApplyStroke()
    {
        var palette = Palette;
        var stroke = _liveOverlaps.Count > 0 ? palette.LinkDown : palette.Accent;
        _preview.Stroke = stroke;
        _preview.Fill = Translucent(stroke, 0.14);
        _path.Stroke = stroke;
        _guide.Stroke = _liveOverlaps.Count > 0 ? palette.LinkDown : palette.Poe;
        _snapRing.Stroke = palette.Poe;
        var markers = _vertices.Children;
        for (var i = 0; i < markers.Count; i++)
        {
            if (markers[i] is Ellipse child)
            {
                child.Stroke = stroke;
            }
        }
    }

    private void Reset()
    {
        _points.Clear();
        _hasHover = false;
        LivePoint = null;
        LiveHudText = string.Empty;
        LiveLengthMeters = 0;
        LiveAngleDeg = 0;
        ReportSnap(null);
        _liveOverlaps = Array.Empty<RoomDto>();
        _vertexPool.HideAll();
        _preview.Visibility = Visibility.Collapsed;
        _path.Visibility = Visibility.Collapsed;
        _guide.Visibility = Visibility.Collapsed;
        _snapRing.Visibility = Visibility.Collapsed;
        _badge.Visibility = Visibility.Collapsed;
    }

    private void RaisePhase() => PhaseChanged?.Invoke(this, EventArgs.Empty);

    // ORC-233 (lienzo infinito): ya no se acota a [0, PlanWidthPx] × [0, PlanHeightPx]; solo se sanea
    // (no finitos → 0, |v| ≤ PlanCoordinates.MaxAbs), así se puede dibujar/editar en coordenadas negativas.
    private static PlanPoint Clamp(PlanPoint p) => PlanCoordinates.Sanitize(new PlanPoint(p.X, p.Y));

    private static RackPulse.Contracts.Dtos.PlanRect RectOf(PlanPoint a, PlanPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));

    // OPT-B1 (ORC-240): solo asigna una colección nueva si cambian los puntos.
    private static void SetPolygon(Polygon polygon, IReadOnlyList<PlanPoint> outline) => FloorPlanShapes.SetPoints(polygon, outline);

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void ApplyTheme()
    {
        _palette = PortBrushPalette.Resolve(this);
        _badge.Background = _palette.Elevated;
        _badgeText.Foreground = _palette.TextPrimary;
        _badgeText.FontFamily = _palette.MonoFont;
        _snapRing.Fill = Translucent(_palette.Poe, 0.18);
        _badgeMeasuredText = null; // OPT-B1: la fuente pudo cambiar; se vuelve a medir.
        ApplyStroke();
    }

    /// <summary>Copia el color del token con opacidad propia (no altera el pincel compartido del tema).</summary>
    // OPT-B1 (ORC-240): pincel compartido por (color, opacidad) en lugar de uno nuevo por llamada (PointerMoved).
    internal static Brush Translucent(Brush brush, double opacity) => FloorPlanBrushCache.Translucent(brush, opacity);
}
