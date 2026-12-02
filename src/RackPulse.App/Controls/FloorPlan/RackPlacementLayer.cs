using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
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
        if (!_isInteractive || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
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
            if (FootprintContains(_placements[i], p, 2))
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
            Stroke = palette.Accent,
            StrokeThickness = 1.5,
        });

        // Unidades (líneas horizontales) para leerse como rack.
        for (var y = 10.0; y < d - 12; y += 8)
        {
            var unit = new Rectangle { Width = w - 14, Height = 3, Fill = palette.Border };
            Canvas.SetLeft(unit, 7);
            Canvas.SetTop(unit, y);
            body.Children.Add(unit);
        }

        // Puerta frontal: barra de acento en el borde inferior (a 0°), gira con la huella.
        var door = new Rectangle { Width = w - 8, Height = 3, Fill = palette.Accent, RadiusX = 1, RadiusY = 1 };
        Canvas.SetLeft(door, 4);
        Canvas.SetTop(door, d - 6);
        body.Children.Add(door);

        var icon = PlanIcons.Create("RpIconRack", Math.Min(18, w - 12), palette.TextPrimary);
        if (icon is not null)
        {
            Canvas.SetLeft(icon, (w - icon.Width) / 2);
            Canvas.SetTop(icon, Math.Max(2, (d - icon.Height) / 2) - 4);
            body.Children.Add(icon);
        }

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

        return new RackVisual(body, label);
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
        visual.Body.Opacity = _movingRackId == rack.RackId ? 0.7 : 1;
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

    private sealed record RackVisual(Canvas Body, TextBlock Label);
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

    public RackPlanBackdropLayer()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => Render();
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

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void Render()
    {
        Children.Clear();
        _roomVisuals.Clear();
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

        foreach (var outlet in _plan.Outlets)
        {
            DrawOutlet(outlet, palette);
        }
    }

    /// <summary>Contorno y nombre (en mayúsculas, esquina superior izquierda) de una sala.</summary>
    private void DrawRoom(RoomDto room, PortBrushPalette palette)
    {
        var polygon = new Polygon
        {
            Stroke = palette.TextSecondary,
            StrokeThickness = 3,
            StrokeLineJoin = PenLineJoin.Miter,
            Fill = palette.Canvas,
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
        // Chincheta de línea fina: el icono va en la cabeza y la punta toca la posición de la roseta.
        const double size = 20;
        var pinHeight = PinGeometry.HeightFor(size);
        var headCenterY = outlet.Position.Y - PinGeometry.HeadCenterOffset(size);
        var box = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = PinGeometry.Create(size),
            Fill = palette.Elevated,
            Stroke = highlighted ? palette.Accent : palette.TextSecondary,
            StrokeThickness = highlighted ? 2 : 1.25,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        SetLeft(box, outlet.Position.X - (size / 2));
        SetTop(box, outlet.Position.Y - pinHeight);
        Children.Add(box);

        var icon = PlanIcons.Create("RpIconWallOutlet", 11, highlighted ? palette.Accent : palette.TextPrimary);
        if (icon is not null)
        {
            SetLeft(icon, outlet.Position.X - 5.5);
            SetTop(icon, headCenterY - 5.5);
            Children.Add(icon);
        }

        var code = new TextBlock
        {
            Text = outlet.Code,
            FontFamily = palette.MonoFont,
            FontSize = 9,
            Foreground = highlighted ? palette.Accent : palette.TextPrimary,
            IsHitTestVisible = false,
        };
        code.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(code, outlet.Position.X - (code.DesiredSize.Width / 2));
        SetTop(code, outlet.Position.Y + 2);
        Children.Add(code);
    }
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
