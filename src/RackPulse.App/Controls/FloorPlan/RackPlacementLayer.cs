using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Petición de mover o girar un rack del plano.</summary>
public sealed class RackMoveRequestedEventArgs : EventArgs
{
    public RackMoveRequestedEventArgs(RackPlacementDto placement, PlanPoint position, double rotationDeg)
    {
        Placement = placement;
        Position = position;
        RotationDeg = rotationDeg;
    }

    /// <summary>Colocación original.</summary>
    public RackPlacementDto Placement { get; }

    /// <summary>Nuevo centro.</summary>
    public PlanPoint Position { get; }

    /// <summary>Nuevo giro (0, 90, 180 o 270).</summary>
    public double RotationDeg { get; }
}

/// <summary>
/// Capa de racks colocados en el plano (ADR-002 §11.4, D03/D32): huella orientada según
/// <see cref="RackPlacementDto.RotationDeg"/>, indicador de puerta frontal, etiqueta mono (<c>RACK-CPD-01</c>),
/// selección con borde <c>RpAccentBrush</c> y, en modo edición, mover (clic para levantar, mover, clic para soltar;
/// <c>Esc</c> cancela) y girar 90° (<c>R</c>).
/// </summary>
public sealed partial class RackPlacementLayer : FloorPlanLayer
{
    private const double SelectionPadding = 6;
    private const double LabelGap = 4;

    private readonly List<RackPlacementDto> _placements = new();
    private readonly Dictionary<RackId, RackVisual> _visuals = new();
    private readonly Rectangle _selectionHalo = new()
    {
        StrokeThickness = 2,
        StrokeDashArray = new DoubleCollection { 3, 2 },
        RadiusX = 4,
        RadiusY = 4,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private PortBrushPalette? _palette;
    private RackId? _selectedRackId;
    private RackId? _movingRackId;
    private PlanPoint _moveOrigin;
    private bool _isInteractive = true;

    public RackPlacementLayer()
    {
        Children.Add(_selectionHalo);
        IsHitTestVisible = false;
        Loaded += (_, _) => Render();
    }

    /// <summary>Se lanza al cambiar el rack seleccionado (nulo = ninguno).</summary>
    public event EventHandler<RackPlacementDto?>? SelectedRackChanged;

    /// <summary>Se lanza al soltar un rack movido o al girarlo (el ViewModel llama a <c>MoveRackAsync</c>).</summary>
    public event EventHandler<RackMoveRequestedEventArgs>? RackMoveRequested;

    /// <summary>ORC-251: Supr / Retroceso / botón sobre el rack seleccionado: el llamador lo quita del plano.</summary>
    public event EventHandler<RackPlacementDto>? RemoveRequested;

    /// <summary>ORC-251: clic derecho sobre un rack (ya seleccionado); <c>Anchor</c> en coordenadas del lienzo.</summary>
    public event EventHandler<(RackPlacementDto Rack, Point Anchor)>? ContextMenuRequested;

    /// <summary>Racks colocados (con la posición local más reciente).</summary>
    public IReadOnlyList<RackPlacementDto> Placements => _placements;

    /// <summary>Permite mover y girar racks.</summary>
    public bool IsEditable { get; set; }

    /// <summary>Si es falso la capa no consume puntero (p. ej. con la herramienta de cable activa).</summary>
    public bool IsInteractive
    {
        get => _isInteractive;
        set
        {
            _isInteractive = value;
            if (!value)
            {
                CancelMove();
            }
        }
    }

    /// <summary>Rack que se está moviendo (levantado), o nulo.</summary>
    public RackId? MovingRackId => _movingRackId;

    /// <summary>Rack seleccionado, o nulo.</summary>
    public RackId? SelectedRackId
    {
        get => _selectedRackId;
        set
        {
            if (_selectedRackId == value)
            {
                return;
            }

            CancelMove();
            _selectedRackId = value;
            RenderSelection();
            SelectedRackChanged?.Invoke(this, SelectedPlacement);
        }
    }

    /// <summary>Colocación del rack seleccionado, o nula.</summary>
    public RackPlacementDto? SelectedPlacement =>
        _selectedRackId is RackId id ? _placements.Find(r => r.RackId == id) : null;

    /// <summary>Verdadero si <paramref name="p"/> cae en la huella del rack (ampliada <paramref name="inflate"/> px).</summary>
    public static bool FootprintContains(RackPlacementDto rack, PlanPoint p, double inflate = 0)
    {
        ArgumentNullException.ThrowIfNull(rack);
        var (w, h) = RotatedSize(rack);
        return Math.Abs(p.X - rack.Position.X) <= (w / 2) + inflate
            && Math.Abs(p.Y - rack.Position.Y) <= (h / 2) + inflate;
    }

    /// <summary>Ancho y alto ocupados tras el giro (múltiplos de 90°).</summary>
    public static (double Width, double Height) RotatedSize(RackPlacementDto rack)
    {
        ArgumentNullException.ThrowIfNull(rack);
        var quarter = NormalizeRotation(rack.RotationDeg) / 90 % 2;
        return quarter == 1 ? (rack.DepthPx, rack.WidthPx) : (rack.WidthPx, rack.DepthPx);
    }

    /// <summary>Normaliza a 0, 90, 180 o 270.</summary>
    public static int NormalizeRotation(double degrees)
    {
        var snapped = (int)Math.Round(degrees / 90.0) * 90;
        return ((snapped % 360) + 360) % 360;
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        _movingRackId = null;
        _placements.Clear();
        _placements.AddRange(plan.Racks);
        if (_selectedRackId is RackId id && !_placements.Exists(r => r.RackId == id))
        {
            _selectedRackId = null;
            SelectedRackChanged?.Invoke(this, null);
        }

        Render();
    }

    /// <summary>Actualiza localmente una colocación (tras guardar en el servicio).</summary>
    public void UpdatePlacement(RackPlacementDto placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var index = _placements.FindIndex(r => r.RackId == placement.RackId);
        if (index < 0)
        {
            _placements.Add(placement);
        }
        else
        {
            _placements[index] = placement;
        }

        Render();
        if (_selectedRackId == placement.RackId)
        {
            SelectedRackChanged?.Invoke(this, placement);
        }
    }

    /// <summary>ORC-251: pide quitar del plano el rack seleccionado (no hace nada si se está moviendo o no es editable).</summary>
    public bool RequestRemoveSelected()
    {
        if (!IsEditable || _movingRackId is not null || SelectedPlacement is not RackPlacementDto rack)
        {
            return false;
        }

        RemoveRequested?.Invoke(this, rack);
        return true;
    }

    /// <summary>Pide girar 90° el rack seleccionado.</summary>
    public bool RotateSelected()
    {
        if (SelectedPlacement is not RackPlacementDto rack)
        {
            return false;
        }

        var rotation = NormalizeRotation(rack.RotationDeg + 90);
        RackMoveRequested?.Invoke(this, new RackMoveRequestedEventArgs(rack, rack.Position, rotation));
        return true;
    }

    // ===================================================================== Entrada

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_isInteractive)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (props.IsRightButtonPressed && _movingRackId is null)
        {
            // ORC-251: clic derecho = seleccionar y pedir el menú contextual (sin levantar el rack).
            if (HitTest(p) is not { } target)
            {
                return false;
            }

            SelectedRackId = target.RackId;
            if (IsEditable)
            {
                ContextMenuRequested?.Invoke(this, (target, e.GetCurrentPoint(this).Position));
            }

            return true;
        }

        if (!props.IsLeftButtonPressed)
        {
            return false;
        }

        if (_movingRackId is RackId moving)
        {
            // 2.º clic: soltar.
            var rack = _placements.Find(r => r.RackId == moving);
            _movingRackId = null;
            if (rack is not null)
            {
                var drop = new PlanPoint(Math.Round(p.X), Math.Round(p.Y));
                UpdatePlacement(rack with { Position = drop });
                RackMoveRequested?.Invoke(this, new RackMoveRequestedEventArgs(rack, drop, NormalizeRotation(rack.RotationDeg)));
            }

            return true;
        }

        var hit = HitTest(p);
        if (hit is null)
        {
            return false;
        }

        if (IsEditable && _selectedRackId == hit.RackId)
        {
            // Clic sobre el rack ya seleccionado: levantarlo (sin arrastre).
            _movingRackId = hit.RackId;
            _moveOrigin = hit.Position;
            return true;
        }

        SelectedRackId = hit.RackId;
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_isInteractive || _movingRackId is not RackId moving)
        {
            return false;
        }

        var index = _placements.FindIndex(r => r.RackId == moving);
        if (index < 0)
        {
            return false;
        }

        _placements[index] = _placements[index] with { Position = new PlanPoint(Math.Round(p.X), Math.Round(p.Y)) };
        PositionVisual(_placements[index]);
        RenderSelection();
        return true;
    }

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key)
    {
        if (!_isInteractive)
        {
            return false;
        }

        if (key == VirtualKey.Escape && _movingRackId is not null)
        {
            CancelMove();
            return true;
        }

        if (key == VirtualKey.R && IsEditable && _selectedRackId is not null)
        {
            return RotateSelected();
        }

        if (key is VirtualKey.Delete or VirtualKey.Back && IsEditable && _selectedRackId is not null && _movingRackId is null)
        {
            return RequestRemoveSelected();
        }

        return false;
    }

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        _palette = null;
        Render();
    }

    // ===================================================================== Pintado

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private RackPlacementDto? HitTest(PlanPoint p)
    {
        for (var i = _placements.Count - 1; i >= 0; i--)
        {
            if (FootprintContains(_placements[i], p, 2) || DevicePin.Contains(_placements[i].Position, p, DevicePin.Width / 2, PlanPinLayout.RackAngle(_placements[i])))
            {
                return _placements[i];
            }
        }

        return null;
    }

    private void CancelMove()
    {
        if (_movingRackId is not RackId moving)
        {
            return;
        }

        _movingRackId = null;
        var index = _placements.FindIndex(r => r.RackId == moving);
        if (index >= 0)
        {
            _placements[index] = _placements[index] with { Position = _moveOrigin };
            PositionVisual(_placements[index]);
            RenderSelection();
        }
    }

    private void Render()
    {
        foreach (var visual in _visuals.Values)
        {
            Children.Remove(visual.Body);
            Children.Remove(visual.Pin.Root);
            Children.Remove(visual.Label);
        }

        _visuals.Clear();
        var palette = Palette;
        _selectionHalo.Stroke = palette.Accent;

        foreach (var rack in _placements)
        {
            var visual = CreateVisual(rack, palette);
            _visuals[rack.RackId] = visual;
            Children.Add(visual.Body);
            Children.Add(visual.Label);
            PositionVisual(rack);
        }

        // Las chinchetas van encima de todas las huellas para que ninguna quede tapada por un rack vecino.
        foreach (var visual in _visuals.Values)
        {
            Children.Add(visual.Pin.Root);
        }

        RenderSelection();
    }

    private RackVisual CreateVisual(RackPlacementDto rack, PortBrushPalette palette)
    {
        var w = Math.Max(8, rack.WidthPx);
        var d = Math.Max(8, rack.DepthPx);
        var body = new Canvas { Width = w, Height = d, IsHitTestVisible = false };

        body.Children.Add(new Rectangle
        {
            Width = w,
            Height = d,
            RadiusX = 3,
            RadiusY = 3,
            Fill = palette.Elevated,
            Stroke = palette.Border,
            StrokeThickness = 1,
        });

        // Puerta frontal: barra de acento en el borde inferior (a 0°), gira con la huella.
        var door = new Rectangle { Width = w - 8, Height = 3, Fill = palette.Accent, RadiusX = 1, RadiusY = 1 };
        Canvas.SetLeft(door, 4);
        Canvas.SetTop(door, d - 6);
        body.Children.Add(door);


        body.RenderTransform = new RotateTransform
        {
            Angle = NormalizeRotation(rack.RotationDeg),
            CenterX = w / 2,
            CenterY = d / 2,
        };

        var label = new TextBlock
        {
            Text = rack.RackName,
            FontFamily = palette.MonoFont,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextPrimary,
            IsHitTestVisible = false,
        };

        // El rack se identifica con la chincheta estándar (punta en su centro); la huella solo da la escala real
        // y la orientación de la puerta. La chincheta gira con el rack (tecla R), con el icono siempre derecho.
        var pin = DevicePin.Create("RpIconRack", palette.PinRack, palette.PinRack, palette.PinRackGlyph);

        return new RackVisual(body, pin, label);
    }

    private void PositionVisual(RackPlacementDto rack)
    {
        if (!_visuals.TryGetValue(rack.RackId, out var visual))
        {
            return;
        }

        SetLeft(visual.Body, rack.Position.X - (visual.Body.Width / 2));
        SetTop(visual.Body, rack.Position.Y - (visual.Body.Height / 2));

        var (_, h) = RotatedSize(rack);
        visual.Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(visual.Label, rack.Position.X - (visual.Label.DesiredSize.Width / 2));
        SetTop(visual.Label, rack.Position.Y + (h / 2) + LabelGap);
        visual.Pin.PlaceAt(rack.Position, PlanPinLayout.RackAngle(rack));
        visual.Body.Opacity = _movingRackId == rack.RackId ? 0.7 : 1;
        visual.Pin.Root.Opacity = visual.Body.Opacity;
    }

    private void RenderSelection()
    {
        if (SelectedPlacement is not RackPlacementDto rack)
        {
            _selectionHalo.Visibility = Visibility.Collapsed;
            return;
        }

        var (w, h) = RotatedSize(rack);
        _selectionHalo.Width = w + (2 * SelectionPadding);
        _selectionHalo.Height = h + (2 * SelectionPadding);
        _selectionHalo.StrokeDashArray = _movingRackId is null ? new DoubleCollection { 3, 2 } : new DoubleCollection { 1, 1 };
        SetLeft(_selectionHalo, rack.Position.X - (w / 2) - SelectionPadding);
        SetTop(_selectionHalo, rack.Position.Y - (h / 2) - SelectionPadding);
        _selectionHalo.Visibility = Visibility.Visible;
    }

    private sealed record RackVisual(Canvas Body, DevicePin Pin, TextBlock Label);
}

/// <summary>
/// Fondo ligero del plano propio de ORC-187 (salas y rosetas), para no depender de <c>RoomLayer</c>/<c>OutletLayer</c>
/// de ORC-186: contorno de cada habitación con su nombre en versalitas y cada roseta con icono y código mono.
/// </summary>
public sealed partial class RackPlanBackdropLayer : FloorPlanLayer
{
    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private OutletId? _highlightedOutletId;
    private OutletId? _selectedOutletId;
    private readonly Ellipse _selectionRing = new()
    {
        StrokeThickness = 2,
        StrokeDashArray = new DoubleCollection { 3, 2 },
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    public RackPlanBackdropLayer()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => Render();
    }

    /// <summary>ORC-251: se lanza al cambiar la roseta / endpoint seleccionado (nulo = ninguno).</summary>
    public event EventHandler<OutletPlacementDto?>? SelectedOutletChanged;

    /// <summary>ORC-251: Supr / Retroceso / botón sobre la roseta seleccionada: el llamador la quita del plano.</summary>
    public event EventHandler<OutletPlacementDto>? OutletRemoveRequested;

    /// <summary>ORC-252: R sobre la roseta seleccionada: el llamador gira su chincheta 45° (paridad con el antiguo visor).</summary>
    public event EventHandler<OutletPlacementDto>? OutletRotateRequested;

    /// <summary>ORC-251: clic derecho sobre una roseta; <c>Anchor</c> en coordenadas del lienzo.</summary>
    public event EventHandler<(OutletPlacementDto Outlet, Point Anchor)>? OutletContextMenuRequested;

    /// <summary>ORC-251: permite quitar rosetas con Supr (según permisos de cableado).</summary>
    public bool IsEditable { get; set; }

    /// <summary>
    /// ORC-251: permite seleccionar rosetas / endpoints con clic. Solo con la herramienta Selección: el llamador además
    /// puede condicionarlo con <see cref="SelectionGate"/> (no con Cable, Mano o herramientas de sala).
    /// </summary>
    public bool IsSelectionEnabled { get; set; }

    /// <summary>ORC-251: condición dinámica adicional de <see cref="IsSelectionEnabled"/> (nulo = sin condición).</summary>
    public Func<bool>? SelectionGate { get; set; }

    private bool SelectionActive => IsSelectionEnabled && (SelectionGate?.Invoke() ?? true);

    /// <summary>Roseta seleccionada, o nula.</summary>
    public OutletId? SelectedOutletId
    {
        get => _selectedOutletId;
        set
        {
            if (_selectedOutletId == value)
            {
                return;
            }

            _selectedOutletId = value;
            RenderSelection();
            SelectedOutletChanged?.Invoke(this, SelectedOutlet);
        }
    }

    /// <summary>Colocación de la roseta seleccionada, o nula.</summary>
    public OutletPlacementDto? SelectedOutlet =>
        _selectedOutletId is OutletId id ? _plan?.Outlets.FirstOrDefault(o => o.OutletId == id) : null;

    /// <summary>ORC-251: pide quitar del plano la roseta seleccionada.</summary>
    public bool RequestRemoveSelected()
    {
        if (!IsEditable || SelectedOutlet is not OutletPlacementDto outlet)
        {
            return false;
        }

        OutletRemoveRequested?.Invoke(this, outlet);
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        // Solo se consume el clic sobre una chincheta: un clic vacío sigue hasta el marquee de salas.
        if (!SelectionActive || HitOutlet(p) is not { } hit)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed)
        {
            return false;
        }

        SelectedOutletId = hit.OutletId;
        if (props.IsRightButtonPressed && IsEditable)
        {
            OutletContextMenuRequested?.Invoke(this, (hit, e.GetCurrentPoint(this).Position));
        }

        return true;
    }

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key)
    {
        if (key is VirtualKey.Delete or VirtualKey.Back && SelectionActive && IsEditable && _selectedOutletId is not null)
        {
            return RequestRemoveSelected();
        }

        if (key == VirtualKey.R && SelectionActive && IsEditable && SelectedOutlet is OutletPlacementDto outlet)
        {
            OutletRotateRequested?.Invoke(this, outlet);
            return true;
        }

        return false;
    }

    private OutletPlacementDto? HitOutlet(PlanPoint p)
    {
        if (_plan is null)
        {
            return null;
        }

        for (var i = _plan.Outlets.Count - 1; i >= 0; i--)
        {
            var outlet = _plan.Outlets[i];
            if (DevicePin.Contains(outlet.Position, p, DevicePin.Width / 2, PlanPinLayout.For(_plan, outlet).AngleDeg))
            {
                return outlet;
            }
        }

        return null;
    }

    private void RenderSelection()
    {
        if (_plan is null || SelectedOutlet is not OutletPlacementDto outlet)
        {
            _selectionRing.Visibility = Visibility.Collapsed;
            return;
        }

        var rad = PlanPinLayout.For(_plan, outlet).AngleDeg * Math.PI / 180;
        var cx = outlet.Position.X + (DevicePin.HeadOffset * Math.Sin(rad));
        var cy = outlet.Position.Y - (DevicePin.HeadOffset * Math.Cos(rad));
        var d = DevicePin.Width + 8;
        _selectionRing.Stroke = Palette.Accent;
        _selectionRing.Width = d;
        _selectionRing.Height = d;
        SetLeft(_selectionRing, cx - (d / 2));
        SetTop(_selectionRing, cy - (d / 2));
        if (_selectionRing.Parent is null)
        {
            Children.Add(_selectionRing);
        }

        _selectionRing.Visibility = Visibility.Visible;
    }

    /// <summary>Roseta resaltada (p. ej. destino del cable seleccionado), o nula.</summary>
    public OutletId? HighlightedOutletId
    {
        get => _highlightedOutletId;
        set
        {
            if (_highlightedOutletId != value)
            {
                _highlightedOutletId = value;
                Render();
            }
        }
    }

    /// <summary>Sala que no se pinta porque se está editando (P1 · ORC-212), o nula.</summary>
    public RoomId? EditingRoomId
    {
        get => _editingRoomId;
        set
        {
            if (_editingRoomId != value)
            {
                _editingRoomId = value;
                Render();
            }
        }
    }

    /// <summary>
    /// Salas originales atenuadas (opacidad 0,25) mientras se muestra la vista previa de su giro (ORC-234), o nulo.
    /// </summary>
    public IReadOnlyCollection<RoomId>? DimmedRoomIds
    {
        get => _dimmedRoomIds;
        set
        {
            var same = ((_dimmedRoomIds is null || _dimmedRoomIds.Count == 0) && (value is null || value.Count == 0))
                || (_dimmedRoomIds is not null && value is not null && _dimmedRoomIds.Count == value.Count && _dimmedRoomIds.ToHashSet().SetEquals(value));
            _dimmedRoomIds = value;
            if (!same)
            {
                ApplyDimming();
            }
        }
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        _plan = plan;
        if (_selectedOutletId is OutletId id && !plan.Outlets.Any(o => o.OutletId == id))
        {
            _selectedOutletId = null;
            SelectedOutletChanged?.Invoke(this, null);
        }

        Render();
    }

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        _palette = null;
        Render();
    }

    private const double RoomOpacity = 0.9;
    private const double DimmedRoomOpacity = 0.25;

    private readonly List<(RoomId Id, UIElement Element, double Opacity)> _roomVisuals = new();
    private readonly Dictionary<FurnitureId, FurnitureVisual> _furnitureVisuals = new();
    private readonly Dictionary<FloorPlanWallId, WallVisual> _wallVisuals = new();
    private bool _showFurniture = true;
    private bool _showWalls = true;
    private double _zoom = 1;
    private IReadOnlyCollection<RoomId>? _dimmedRoomIds;
    private RoomId? _editingRoomId;

    private bool IsDimmed(RoomId id) => _dimmedRoomIds is { Count: > 0 } dimmed && dimmed.Contains(id);

    private void ApplyDimming()
    {
        foreach (var (id, element, opacity) in _roomVisuals)
        {
            element.Opacity = IsDimmed(id) ? DimmedRoomOpacity : opacity;
        }
    }

    /// <summary>
    /// ORC-268: capa «Mobiliario» visible. Se pinta tras las salas (y su atenuado) y antes de las rosetas; oculta, no se
    /// crea ningún visual de mobiliario.
    /// </summary>
    public bool ShowFurniture
    {
        get => _showFurniture;
        set
        {
            if (_showFurniture != value)
            {
                _showFurniture = value;
                Render();
            }
        }
    }

    /// <summary>Editor de planos v2: capa «Paredes» visible. Se pintan tras las salas y antes del mobiliario.</summary>
    public bool ShowWalls
    {
        get => _showWalls;
        set
        {
            if (_showWalls != value)
            {
                _showWalls = value;
                Render();
            }
        }
    }

    /// <summary>Zoom del visor: fija el grosor mínimo de pantalla (1 px) de las paredes.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1;
            if (Math.Abs(z - _zoom) <= 1e-9)
            {
                return;
            }

            _zoom = z;
            foreach (var visual in _wallVisuals.Values)
            {
                visual.ApplyZoom(z);
            }
        }
    }

    /// <summary>Número de paredes pintadas (AutoVerify).</summary>
    internal int WallVisualCount => _wallVisuals.Count;

    /// <summary>Visual de una pared pintada, o nulo (AutoVerify).</summary>
    internal WallVisual? GetWallVisual(FloorPlanWallId id) => _wallVisuals.GetValueOrDefault(id);

    /// <summary>Vista previa incremental de una pared (arrastre, panel): actualiza solo su visual. No persiste nada.</summary>
    /// <param name="wall">Estado provisional.</param>
    internal void PreviewWall(FloorPlanWallDto wall)
    {
        if (_wallVisuals.TryGetValue(wall.Id, out var visual))
        {
            visual.Update(wall, WallScale, _zoom);
        }
    }

    private double WallScale => _plan is { PxPerMeter: > 0 } p ? p.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;

    /// <summary>ORC-268: número de elementos de mobiliario pintados (AutoVerify).</summary>
    internal int FurnitureVisualCount => _furnitureVisuals.Count;

    /// <summary>
    /// ORC-268: vista previa incremental (arrastre, redimensionado, giro): actualiza solo el visual del elemento, sin
    /// reconstruir el fondo. No persiste nada.
    /// </summary>
    /// <param name="furniture">Estado provisional del elemento.</param>
    internal void PreviewFurniture(FurnitureDto furniture)
    {
        if (_furnitureVisuals.TryGetValue(furniture.Id, out var visual))
        {
            visual.Update(furniture);
        }
    }

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void Render()
    {
        Children.Clear();
        _roomVisuals.Clear();
        _furnitureVisuals.Clear();
        _wallVisuals.Clear();
        if (_plan is null)
        {
            return;
        }

        var palette = Palette;
        foreach (var room in _plan.Rooms)
        {
            // P1 · ORC-212: la sala en edición la pinta RoomVertexEditLayer con su contorno de trabajo.
            if (room.Outline.Count < 3 || room.IsDefault || room.Id == _editingRoomId)
            {
                continue;
            }

            DrawRoom(room, palette);
        }

        ApplyDimming();

        // Editor de planos v2: paredes tras las salas y antes del mobiliario (orden de SortOrder, Id).
        if (_showWalls && _plan.Walls is { Count: > 0 } walls)
        {
            foreach (var wall in walls)
            {
                var visual = new WallVisual(wall, WallScale, _zoom, palette);
                _wallVisuals[wall.Id] = visual;
                Children.Add(visual.Root);
            }
        }

        // ORC-268: el mobiliario va por encima de salas y por debajo de rosetas/chinchetas (orden de ZOrder, Id).
        if (_showFurniture && _plan.Furniture is { Count: > 0 } furniture)
        {
            foreach (var item in furniture)
            {
                var visual = new FurnitureVisual(item, palette);
                _furnitureVisuals[item.Id] = visual;
                Children.Add(visual.Root);
                Children.Add(visual.Label);
            }
        }

        foreach (var outlet in _plan.Outlets)
        {
            DrawOutlet(outlet, palette);
        }

        RenderSelection();
    }

    /// <summary>Contorno y nombre (en mayúsculas, esquina superior izquierda) de una sala.</summary>
    private void DrawRoom(RoomDto room, PortBrushPalette palette)
    {
        var polygon = new Polygon
        {
            Stroke = palette.RoomBorder,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Miter,
            Fill = palette.RoomFill,
            Opacity = RoomOpacity,
            IsHitTestVisible = false,
        };
        _roomVisuals.Add((room.Id, polygon, RoomOpacity));
        foreach (var p in room.Outline)
        {
            polygon.Points.Add(new Point(p.X, p.Y));
        }

        Children.Add(polygon);

        var minX = room.Outline.Min(p => p.X);
        var minY = room.Outline.Min(p => p.Y);
        var name = new TextBlock
        {
            Text = room.Name.ToUpperInvariant(),
            FontFamily = palette.UiFont,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextSecondary,
            IsHitTestVisible = false,
        };
        SetLeft(name, minX + 8);
        SetTop(name, minY + 6);
        Children.Add(name);
        _roomVisuals.Add((room.Id, name, 1.0));
    }

    /// <summary>Roseta: disco, icono y código (resaltada si es la del cable seleccionado).</summary>
    private void DrawOutlet(OutletPlacementDto outlet, PortBrushPalette palette)
    {
        var highlighted = outlet.OutletId == _highlightedOutletId;
        // Chincheta estándar: el icono va en la cabeza y la punta toca la posición de la roseta.
        var placement = PlanPinLayout.For(_plan!, outlet);
        // Endpoint conectado: círculo oscuro con glifo claro; roseta libre: chincheta gris delineada.
        var isDevice = outlet.EndpointKind is not null;
        var fill = isDevice ? palette.PinDevice : palette.PinOutlet;
        var edge = isDevice ? palette.PinDevice : palette.PinOutletBorder;
        var glyph = isDevice ? palette.PinDeviceGlyph : palette.PinOutletGlyph;
        var pin = DevicePin.Create(DevicePin.IconKeyFor(outlet), fill, edge, glyph);
        pin.Paint(highlighted ? palette.Accent : edge, highlighted ? palette.Accent : glyph, highlighted);
        pin.PlaceAt(outlet.Position, placement.AngleDeg);
        Children.Add(pin.Root);

        // La etiqueta que el encuadre oculta por falta de sitio solo se pinta en la roseta resaltada.
        if (placement.Label is null && !highlighted)
        {
            return;
        }

        var labelBox = placement.Label ?? PlanPinLayout.FallbackLabel(outlet, placement.AngleDeg);

        var code = new TextBlock
        {
            Text = outlet.Code,
            FontFamily = palette.MonoFont,
            FontSize = 9,
            Foreground = highlighted ? palette.Accent : palette.TextPrimary,
            IsHitTestVisible = false,
        };
        code.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(code, labelBox.CenterX - (code.DesiredSize.Width / 2));
        SetTop(code, labelBox.Y);
        Children.Add(code);
    }
}

/// <summary>
/// ORC-251: puente de entrada de <see cref="RackPlanBackdropLayer"/>. El fondo va debajo de las salas (z) pero la selección de
/// rosetas debe recibir el puntero antes que el marquee de <see cref="RoomSelectionLayer"/>: esta capa se coloca justo encima
/// de ella, no pinta nada y solo consume clics sobre una chincheta.
/// </summary>
public sealed class OutletPinInputLayer : FloorPlanLayer
{
    private readonly RackPlanBackdropLayer _backdrop;

    public OutletPinInputLayer(RackPlanBackdropLayer backdrop)
    {
        _backdrop = backdrop ?? throw new ArgumentNullException(nameof(backdrop));
        IsHitTestVisible = false;
    }

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e) => _backdrop.HandlePointerPressed(p, e);

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key) => _backdrop.HandleKeyDown(key);
}

/// <summary>Iconos de <c>Themes/Icons.xaml</c> (cadenas de geometría 20×20) convertidos a <see cref="Microsoft.UI.Xaml.Shapes.Path"/>.</summary>
internal static class PlanIcons
{
    public static Microsoft.UI.Xaml.Shapes.Path? Create(string key, double size, Brush fill)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var value) != true || value is not string data)
            {
                return null;
            }

            if (XamlBindingHelper.ConvertValue(typeof(Geometry), data) is not Geometry geometry)
            {
                return null;
            }

            return new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = geometry,
                Fill = fill,
                Stretch = Stretch.Uniform,
                Width = size,
                Height = size,
                IsHitTestVisible = false,
            };
        }
        catch (Exception)
        {
            return null;
        }
    }
}
