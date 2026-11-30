using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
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

/// <summary>Petición de guardar el nuevo contorno de una sala redimensionada (al soltar un asa).</summary>
public sealed class RoomResizeRequestedEventArgs : EventArgs
{
    public RoomResizeRequestedEventArgs(RoomDto room, IReadOnlyList<PlanPoint> outline, IReadOnlyList<RoomDto> overlaps, double widthPx, double heightPx)
    {
        Room = room;
        Outline = outline;
        Overlaps = overlaps;
        WidthPx = widthPx;
        HeightPx = heightPx;
    }

    /// <summary>Sala original.</summary>
    public RoomDto Room { get; }

    /// <summary>Nuevo contorno (px de mundo).</summary>
    public IReadOnlyList<PlanPoint> Outline { get; }

    /// <summary>Salas con las que solapa el nuevo contorno.</summary>
    public IReadOnlyList<RoomDto> Overlaps { get; }

    /// <summary>Ancho del marco orientado (px de mundo).</summary>
    public double WidthPx { get; }

    /// <summary>Alto del marco orientado (px de mundo).</summary>
    public double HeightPx { get; }
}

/// <summary>
/// ORC-237 · Redimensionado de una sala seleccionada, capa del <see cref="FloorPlanCanvas"/> situada <b>debajo</b> de
/// <see cref="RoomRotationLayer"/> (el asa de giro gana el hit-test). Con exactamente una sala no DEFAULT seleccionada,
/// en modo Selección y sin vista previa de giro, muestra 8 asas (N, NE, E, SE, S, SW, W, NW) sobre el marco orientado
/// (<see cref="RoomResizeMath.ComputeFrame"/>), de tamaño constante en pantalla. Arrastrar un asa calcula el contorno en
/// vivo con <see cref="RoomResizeMath.Resize"/> (Shift conserva la proporción en las esquinas, rejilla por defecto, Alt
/// libre), lo pinta en rojo si solapa con otra sala y muestra un HUD «An × Al m». Al soltar lanza
/// <see cref="ResizeRequested"/>; <c>Esc</c> cancela.
/// </summary>
public sealed partial class RoomResizeLayer : FloorPlanLayer
{
    private const double HandleSizePx = 9.0;
    private const double HandleHitRadiusPx = 9.0;
    private const double MinChangePx = 0.01;

    private static readonly ResizeHandle[] AllHandles =
    {
        ResizeHandle.N, ResizeHandle.NE, ResizeHandle.E, ResizeHandle.SE,
        ResizeHandle.S, ResizeHandle.SW, ResizeHandle.W, ResizeHandle.NW,
    };

    private readonly RoomSelectionModel _selection;
    private readonly Polygon _preview = new() { IsHitTestVisible = false, StrokeLineJoin = PenLineJoin.Miter, Visibility = Visibility.Collapsed };
    private readonly Canvas _handles = new() { IsHitTestVisible = false };
    private readonly Border _hud = new()
    {
        Padding = new Thickness(6, 2, 6, 2),
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _hudText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly ScaleTransform _hudScale = new() { ScaleX = 1, ScaleY = 1 };
    private PortBrushPalette? _palette;
    private double _zoom = 1.0;
    private bool _isResizeEnabled;
    private bool _isSuppressed;
    private bool _isDragging;
    private RoomDto? _room;
    private ResizeHandle _handle;
    private RoomFrame _frame;
    private IReadOnlyList<PlanPoint> _origin = Array.Empty<PlanPoint>();
    private PlanPoint? _cursor;

    // OPT-B1 (ORC-240): 8 asas persistentes (actualizadas in situ), índice de solapes de las salas fijas creado una vez por
    // arrastre (plano + sala) y formatos del HUD resueltos una vez.
    private readonly Rectangle[] _handleSquares = new Rectangle[8];
    private RoomOverlapIndex? _overlapIndex;
    private FloorPlanDto? _overlapIndexPlan;
    private RoomId _overlapIndexRoom;
    private string? _hudFormat;
    private string? _hudFormatPx;

    public RoomResizeLayer(RoomSelectionModel selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        _selection = selection;
        IsHitTestVisible = false;
        _hud.Child = _hudText;
        _hud.RenderTransform = _hudScale;
        Children.Add(_preview);
        Children.Add(_handles);
        Children.Add(_hud);
        for (var i = 0; i < _handleSquares.Length; i++)
        {
            _handleSquares[i] = new Rectangle { IsHitTestVisible = false, RenderTransform = new RotateTransform() };
            _handles.Children.Add(_handleSquares[i]);
        }

        _handles.Visibility = Visibility.Collapsed;
        _selection.Changed += OnSelectionChanged;
        Loaded += (_, _) => ApplyTheme();
    }

    /// <summary>Modo Selección con permiso de edición (lo gestiona la página).</summary>
    public bool IsResizeEnabled
    {
        get => _isResizeEnabled;
        set
        {
            if (_isResizeEnabled == value)
            {
                return;
            }

            _isResizeEnabled = value;
            if (!value)
            {
                CancelDrag();
                ClearPreview();
            }

            Render();
        }
    }

    /// <summary>Ocultación temporal (p. ej. vista previa de giro activa).</summary>
    public bool IsSuppressed
    {
        get => _isSuppressed;
        set
        {
            if (_isSuppressed == value)
            {
                return;
            }

            _isSuppressed = value;
            if (value)
            {
                CancelDrag();
                ClearPreview();
            }

            Render();
        }
    }

    /// <summary>Zoom del visor: asas, trazos y HUD mantienen tamaño constante en pantalla.</summary>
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

    /// <summary>Sala redimensionable: la única sala seleccionada (no DEFAULT, con contorno), o nula.</summary>
    public RoomDto? TargetRoom =>
        _selection.SelectedRooms.Count == 1 && RoomSelectionModel.IsSelectable(_selection.SelectedRooms[0]) ? _selection.SelectedRooms[0] : null;

    /// <summary>Las asas están visibles.</summary>
    public bool IsHandlesVisible => _isResizeEnabled && !_isSuppressed && (IsPreviewActive || TargetRoom is not null);

    /// <summary>Número de asas pintadas ahora mismo (8 cuando están visibles).</summary>
    public int VisibleHandleCount { get; private set; }

    /// <summary>Hay un arrastre de asa en curso.</summary>
    public bool IsDragging => _isDragging;

    /// <summary>Hay vista previa de redimensionado (arrastre o <see cref="BeginPreview"/>).</summary>
    public bool IsPreviewActive { get; private set; }

    /// <summary>Contorno de la vista previa.</summary>
    public IReadOnlyList<PlanPoint> PreviewOutline { get; private set; } = Array.Empty<PlanPoint>();

    /// <summary>Salas con las que solapa la vista previa.</summary>
    public IReadOnlyList<RoomDto> PreviewOverlaps { get; private set; } = Array.Empty<RoomDto>();

    /// <summary>Texto del HUD de dimensiones.</summary>
    public string HudText => _hudText.Text;

    /// <summary>Se soltó un asa con un cambio real de geometría.</summary>
    public event EventHandler<RoomResizeRequestedEventArgs>? ResizeRequested;

    /// <summary>Posiciones (px de mundo) de las 8 asas sobre el marco de la sala seleccionada en reposo.</summary>
    public IReadOnlyList<PlanPoint> RestHandlePositions()
    {
        if (TargetRoom is not { } room)
        {
            return Array.Empty<PlanPoint>();
        }

        var frame = RoomResizeMath.ComputeFrame(room.Outline);
        return AllHandles.Select(h => RoomResizeMath.HandlePosition(frame, h)).ToArray();
    }

    /// <summary>
    /// Vista previa sin persistir (AutoVerify): redimensiona la sala seleccionada arrastrando <paramref name="handle"/>
    /// hasta <paramref name="cursor"/>. Devuelve falso si no hay una sola sala redimensionable.
    /// </summary>
    /// <param name="handle">Asa.</param>
    /// <param name="cursor">Posición del cursor (px de mundo).</param>
    /// <param name="keepAspect">Conservar proporción (Shift).</param>
    /// <returns>Verdadero si se mostró la vista previa.</returns>
    public bool BeginPreview(ResizeHandle handle, PlanPoint cursor, bool keepAspect = false)
    {
        if (TargetRoom is not { } room || _selection.Plan is null)
        {
            return false;
        }

        _room = room;
        _handle = handle;
        _origin = room.Outline.ToArray();
        _frame = RoomResizeMath.ComputeFrame(_origin);
        UpdatePreview(cursor, keepAspect, SnapContext.EffectiveStep);
        return true;
    }

    /// <summary>Quita la vista previa y vuelve a pintar las asas en reposo.</summary>
    public void ClearPreview()
    {
        IsPreviewActive = false;
        PreviewOutline = Array.Empty<PlanPoint>();
        PreviewOverlaps = Array.Empty<RoomDto>();
        _cursor = null;
        _preview.Visibility = Visibility.Collapsed;
        _hud.Visibility = Visibility.Collapsed;
        ReportSnap(null);
        Render();
    }

    /// <summary>Esc: cancela el arrastre y la vista previa.</summary>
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
        ClearPreview();
    }

    /// <inheritdoc />
    public override void OnThemeChanged() => ApplyTheme();

    // ===================================================================== Entrada

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsHandlesVisible || IsPreviewActive || TargetRoom is not { } room || _selection.Plan is null
            || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            return false;
        }

        var frame = RoomResizeMath.ComputeFrame(room.Outline);
        var radius = HandleHitRadiusPx / _zoom;
        ResizeHandle? hit = null;
        var best = double.MaxValue;
        foreach (var h in AllHandles)
        {
            var d = RoomGeometryHelper.Distance(p, RoomResizeMath.HandlePosition(frame, h));
            if (d <= radius && d < best)
            {
                best = d;
                hit = h;
            }
        }

        if (hit is not { } handle)
        {
            return false;
        }

        _isDragging = true;
        _room = room;
        _handle = handle;
        _origin = room.Outline.ToArray();
        _frame = frame;
        CapturePointer(e.Pointer);
        UpdatePreview(p, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift), EffectiveSnapStep(e));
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
        UpdatePreview(p, e?.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) == true, EffectiveSnapStep(e));
        RackPulse.App.Diagnostics.PerfProbe.End(PerfPointerMoveMetric, perfStart);
        return true;
    }

    /// <summary>OPT-B0 (ORC-240): métrica de <see cref="HandlePointerMoved"/> en <c>PerfProbe</c>.</summary>
    internal const string PerfPointerMoveMetric = "editor.pointermove.resize";

    /// <summary>
    /// OPT-B0 (ORC-240) · AutoVerify: inicia un arrastre de <paramref name="handle"/> sin puntero real ni captura (vista
    /// previa, no persiste). Se termina con <see cref="EndPerfDrag"/>, que nunca pide el redimensionado.
    /// </summary>
    /// <param name="handle">Asa.</param>
    /// <param name="cursor">Posición inicial del cursor (px de mundo).</param>
    /// <returns>Falso si no hay una sola sala redimensionable.</returns>
    internal bool BeginPerfDrag(ResizeHandle handle, PlanPoint cursor)
    {
        if (!BeginPreview(handle, cursor))
        {
            return false;
        }

        _isDragging = true;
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
        ReportSnap(null);
        var room = _room;
        var outline = PreviewOutline;
        if (room is null || outline.Count < 3 || !Changed(room.Outline, outline))
        {
            ClearPreview();
            return true;
        }

        var frame = RoomResizeMath.ComputeFrame(outline);
        // La vista previa queda a la vista mientras la página guarda (o pregunta por el solape); la página la limpia.
        ResizeRequested?.Invoke(this, new RoomResizeRequestedEventArgs(room, outline, PreviewOverlaps, frame.Width, frame.Height));
        return true;
    }

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key) => key == VirtualKey.Escape && HandleEscape();

    // ===================================================================== Estado

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (_isDragging || IsPreviewActive)
        {
            CancelDrag();
            ClearPreview();
            return;
        }

        Render();
    }

    private void CancelDrag()
    {
        if (_isDragging)
        {
            _isDragging = false;
            ReleasePointerCaptures();
        }
    }

    private static bool Changed(IReadOnlyList<PlanPoint> a, IReadOnlyList<PlanPoint> b)
    {
        if (a.Count != b.Count)
        {
            return true;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (Math.Abs(a[i].X - b[i].X) > MinChangePx || Math.Abs(a[i].Y - b[i].Y) > MinChangePx)
            {
                return true;
            }
        }

        return false;
    }

    private void UpdatePreview(PlanPoint cursor, bool keepAspect, double step)
    {
        var plan = _selection.Plan;
        var room = _room;
        if (plan is null || room is null || _origin.Count < 3)
        {
            ClearPreview();
            return;
        }

        var ppm = plan.PxPerMeter;
        var minSide = Math.Max(RoomDrawingLayer.MinSidePx, ppm > 0 ? RoomDrawingLayer.MinSideMeters * ppm : 0);
        var outline = RoomResizeMath.Resize(_origin, _frame, _handle, cursor, keepAspect, step, minSide);
        PreviewOverlaps = outline.Count >= 3 ? OverlapIndexFor(plan, room.Id).FindOverlaps(outline) : Array.Empty<RoomDto>();
        PreviewOutline = outline;
        IsPreviewActive = true;
        _cursor = cursor;

        var frame = RoomResizeMath.ComputeFrame(outline);
        var hud = ppm > 0
            ? string.Format(
                CultureInfo.CurrentCulture,
                _hudFormat ??= UiText.Get("FloorPlanEditor_ResizeHud", "An {0} × Al {1} m"),
                (frame.Width / ppm).ToString("0.00", CultureInfo.CurrentCulture),
                (frame.Height / ppm).ToString("0.00", CultureInfo.CurrentCulture))
            : string.Format(
                CultureInfo.CurrentCulture,
                _hudFormatPx ??= UiText.Get("FloorPlanEditor_ResizeHudPx", "An {0} × Al {1} px"),
                frame.Width.ToString("0", CultureInfo.CurrentCulture),
                frame.Height.ToString("0", CultureInfo.CurrentCulture));
        if (!string.Equals(_hudText.Text, hud, StringComparison.Ordinal))
        {
            _hudText.Text = hud;
        }

        ReportSnap(step > 0 ? RoomResizeMath.HandlePosition(frame, _handle) : null);
        Render();
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Índice de solapes de las demás salas (sin la redimensionada), con sus cajas precalculadas una
    /// sola vez por arrastre en lugar de en cada PointerMoved. Mismo resultado que <c>FindOverlaps(outline, others)</c>.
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

    // ===================================================================== Pintado

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void ApplyTheme()
    {
        _palette = PortBrushPalette.Resolve(this);
        _hud.Background = _palette.Elevated;
        _hudText.Foreground = _palette.TextPrimary;
        _hudText.FontFamily = _palette.MonoFont;
        Render();
    }

    private void Render()
    {
        _handles.Visibility = Visibility.Collapsed; // OPT-B1: las asas persisten; se muestran al dibujarlas.
        VisibleHandleCount = 0;
        if (!IsHandlesVisible)
        {
            _preview.Visibility = Visibility.Collapsed;
            _hud.Visibility = Visibility.Collapsed;
            return;
        }

        var palette = Palette;
        var overlap = IsPreviewActive && PreviewOverlaps.Count > 0;
        var stroke = overlap ? palette.LinkDown : palette.Accent;
        if (ResolveRenderOutline(stroke) is not { } outline)
        {
            _preview.Visibility = Visibility.Collapsed;
            _hud.Visibility = Visibility.Collapsed;
            return;
        }

        var frame = RoomResizeMath.ComputeFrame(outline);
        DrawResizeHandles(frame, palette, stroke);
        UpdateResizeHud(frame, stroke);
    }

    /// <summary>
    /// Contorno sobre el que se dibujan las asas: la vista previa (que se pinta) durante el arrastre, o el de la sala
    /// objetivo; nulo si no hay ninguno.
    /// </summary>
    private IReadOnlyList<PlanPoint>? ResolveRenderOutline(Brush stroke)
    {
        if (IsPreviewActive && PreviewOutline.Count >= 3)
        {
            FloorPlanShapes.SetPoints(_preview, PreviewOutline); // OPT-B1: solo si cambia.
            _preview.Stroke = stroke;
            _preview.StrokeThickness = 2 / _zoom;
            _preview.Fill = RoomDrawingLayer.Translucent(stroke, 0.16);
            _preview.Visibility = Visibility.Visible;
            return PreviewOutline;
        }

        if (TargetRoom is { } room)
        {
            _preview.Visibility = Visibility.Collapsed;
            return room.Outline;
        }

        return null;
    }

    /// <summary>Las 8 asas, giradas con el marco de la sala y de tamaño constante en pantalla.</summary>
    private void DrawResizeHandles(RoomFrame frame, PortBrushPalette palette, Brush stroke)
    {
        var z = _zoom;
        var size = HandleSizePx / z;
        var angle = frame.AngleRad * 180 / Math.PI;
        for (var i = 0; i < AllHandles.Length; i++)
        {
            var at = RoomResizeMath.HandlePosition(frame, AllHandles[i]);
            var square = _handleSquares[i];
            square.Width = size;
            square.Height = size;
            square.Fill = palette.Surface;
            square.Stroke = stroke;
            square.StrokeThickness = 1.5 / z;
            var rotate = (RotateTransform)square.RenderTransform;
            rotate.Angle = angle;
            rotate.CenterX = size / 2;
            rotate.CenterY = size / 2;
            FloorPlanShapes.Place(square, at.X - (size / 2), at.Y - (size / 2));
        }

        _handles.Visibility = Visibility.Visible;
        VisibleHandleCount = AllHandles.Length;
    }

    /// <summary>HUD de medidas junto al cursor (o al asa arrastrada) solo durante la vista previa.</summary>
    private void UpdateResizeHud(RoomFrame frame, Brush stroke)
    {
        if (!IsPreviewActive)
        {
            _hud.Visibility = Visibility.Collapsed;
            return;
        }

        var z = _zoom;
        _hud.BorderBrush = stroke;
        _hudScale.ScaleX = 1 / z;
        _hudScale.ScaleY = 1 / z;
        var anchor = _cursor ?? RoomResizeMath.HandlePosition(frame, _handle);
        FloorPlanShapes.Place(_hud, anchor.X + (16 / z), anchor.Y + (16 / z));
        _hud.Visibility = Visibility.Visible;
    }
}
