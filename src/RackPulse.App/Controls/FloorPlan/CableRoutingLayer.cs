using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Capa de cables UTP del plano (ADR-002 §11.4, D03/D32): pinta cada <see cref="CableRunDto"/> como
/// <see cref="Polyline"/> ortogonal (grosor 2 px, <see cref="PenLineJoin.Miter"/>: esquinas de 90° nítidas,
/// sin redondeo ni Bézier), permite seleccionar y borrar un cable y muestra encima la trayectoria viva de
/// <see cref="CableRunTool"/> con su HUD (orientación H→V / V→H y metros).
/// </summary>
public sealed partial class CableRoutingLayer : FloorPlanLayer
{
    private const double HitTolerancePx = 4;
    private const double SelectionHaloThickness = 6;
    private const double DimmedOpacity = 0.3;

    private readonly List<CableRunDto> _runs = new();
    private readonly Dictionary<CableRunId, Polyline> _lines = new();
    private readonly Canvas _runCanvas = new() { IsHitTestVisible = false };
    private readonly Polyline _selectionHalo = new()
    {
        StrokeThickness = SelectionHaloThickness,
        StrokeLineJoin = PenLineJoin.Miter,
        Opacity = 0.35,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly Polyline _livePath = new()
    {
        StrokeThickness = OrthogonalCableRouter.StrokeWidth,
        StrokeLineJoin = PenLineJoin.Miter,
        StrokeDashArray = new DoubleCollection { 4, 2 },
        IsHitTestVisible = false,
    };

    private readonly Canvas _liveMarkers = new() { IsHitTestVisible = false };
    private readonly Ellipse _targetRing = new()
    {
        Width = 34,
        Height = 34,
        StrokeThickness = 2,
        StrokeDashArray = new DoubleCollection { 3, 2 },
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly Border _hud = new()
    {
        Padding = new Thickness(8, 3, 8, 3),
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(1),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _hudText = new() { FontSize = 11 };

    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private CableRunId? _selectedRunId;
    private HashSet<CableRunId>? _emphasized;
    private bool _isSelectionEnabled = true;

    public CableRoutingLayer()
    {
        Tool = new CableRunTool();
        Tool.ExistingRuns = () => _runs;
        Tool.EndpointResolver = ResolveEndpoint;
        Tool.LiveRouteChanged += (_, _) => RenderLive();
        Tool.CableCompleted += OnToolCableCompleted;

        _hud.Child = _hudText;
        Children.Add(_selectionHalo);
        Children.Add(_runCanvas);
        Children.Add(_targetRing);
        Children.Add(_livePath);
        Children.Add(_liveMarkers);
        Children.Add(_hud);

        IsHitTestVisible = false; // El lienzo enruta el puntero; la capa no necesita hit-test propio.
        Loaded += (_, _) => ApplyTheme();
    }

    /// <summary>Herramienta «clic, mover, clic» asociada a esta capa.</summary>
    public CableRunTool Tool { get; }

    /// <summary>Cables pintados.</summary>
    public IReadOnlyList<CableRunDto> Runs => _runs;

    /// <summary>Se lanza al cambiar la selección (nula = ninguna).</summary>
    public event EventHandler<CableRunDto?>? SelectedRunChanged;

    /// <summary>Se lanza con <c>Supr</c> sobre un cable seleccionado (el ViewModel llama al servicio).</summary>
    public event EventHandler<CableRunDto>? DeleteRequested;

    /// <summary>Permite seleccionar cables con clic (desactivado en vistas de solo lectura).</summary>
    public bool IsSelectionEnabled
    {
        get => _isSelectionEnabled;
        set
        {
            _isSelectionEnabled = value;
            if (!value)
            {
                SelectedRunId = null;
            }
        }
    }

    /// <summary>Cable seleccionado, o nulo.</summary>
    public CableRunId? SelectedRunId
    {
        get => _selectedRunId;
        set
        {
            if (_selectedRunId == value)
            {
                return;
            }

            _selectedRunId = value;
            RenderSelection();
            SelectedRunChanged?.Invoke(this, SelectedRun);
        }
    }

    /// <summary>Cable seleccionado, o nulo.</summary>
    public CableRunDto? SelectedRun => _selectedRunId is CableRunId id ? _runs.Find(r => r.Id == id) : null;

    /// <summary>Resalta solo estos cables (el resto se atenúa); nulo = todos normales.</summary>
    public void SetEmphasis(IEnumerable<CableRunId>? ids)
    {
        _emphasized = ids is null ? null : new HashSet<CableRunId>(ids);
        foreach (var (id, line) in _lines)
        {
            var baseOpacity = line.Tag is double o ? o : 1;
            line.Opacity = (_emphasized is null || _emphasized.Contains(id) ? 1 : DimmedOpacity) * baseOpacity;
        }
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        _plan = plan;
        Tool.Cancel();
        Tool.Router = OrthogonalCableRouter.ForPlan(plan);
        Tool.FloorId = plan.FloorId;
        Tool.PxPerMeter = plan.PxPerMeter > 0 ? plan.PxPerMeter : 1;
        SetRuns(plan.CableRuns);
    }

    /// <summary>Sustituye los cables pintados (p. ej. tras guardar o borrar).</summary>
    public void SetRuns(IEnumerable<CableRunDto> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        _runs.Clear();
        _runs.AddRange(runs);
        if (_selectedRunId is CableRunId id && !_runs.Exists(r => r.Id == id))
        {
            _selectedRunId = null;
            SelectedRunChanged?.Invoke(this, null);
        }

        RenderRuns();
    }

    /// <summary>Añade un cable ya guardado.</summary>
    public void AddRun(CableRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        _runs.RemoveAll(r => r.Id == run.Id);
        _runs.Add(run);
        RenderRuns();
    }

    /// <summary>Quita un cable.</summary>
    public void RemoveRun(CableRunId id)
    {
        if (_runs.RemoveAll(r => r.Id == id) == 0)
        {
            return;
        }

        if (_selectedRunId == id)
        {
            _selectedRunId = null;
            SelectedRunChanged?.Invoke(this, null);
        }

        RenderRuns();
    }

    // ===================================================================== Entrada

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (Tool.IsActive && Tool.HandlePointerPressed(p, e))
        {
            return true;
        }

        if (!_isSelectionEnabled || Tool.IsRouting)
        {
            return false;
        }

        var hit = HitTestRun(p);
        if (hit is not null)
        {
            SelectedRunId = hit.Id;
            return true;
        }

        if (_selectedRunId is not null)
        {
            SelectedRunId = null;
        }

        return false;
    }

    /// <inheritdoc />
    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e) =>
        Tool.IsActive && Tool.HandlePointerMoved(p, e);

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key)
    {
        if (Tool.HandleKeyDown(key))
        {
            return true;
        }

        if (key == VirtualKey.Delete && _isSelectionEnabled && SelectedRun is CableRunDto run)
        {
            DeleteRequested?.Invoke(this, run);
            return true;
        }

        return false;
    }

    /// <summary>Pide borrar el cable seleccionado (botón del panel).</summary>
    public bool RequestDeleteSelected()
    {
        if (SelectedRun is not CableRunDto run)
        {
            return false;
        }

        DeleteRequested?.Invoke(this, run);
        return true;
    }

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        _palette = null;
        ApplyTheme();
    }

    // ===================================================================== Extremos

    /// <summary>Rack o roseta bajo el punto (huella del rack, o radio de 14 px alrededor de la roseta).</summary>
    public CableEndpoint? ResolveEndpoint(PlanPoint p)
    {
        if (_plan is null)
        {
            return null;
        }

        const double outletRadius = 14;
        foreach (var outlet in _plan.Outlets)
        {
            if (Math.Abs(p.X - outlet.Position.X) <= outletRadius && Math.Abs(p.Y - outlet.Position.Y) <= outletRadius)
            {
                return new CableEndpoint(CableEndpointKind.Outlet, outlet.Position, outlet.Code, OutletId: outlet.OutletId);
            }
        }

        foreach (var rack in Owner?.Layers.OfType<RackPlacementLayer>().FirstOrDefault()?.Placements ?? _plan.Racks)
        {
            if (RackPlacementLayer.FootprintContains(rack, p, 4))
            {
                return new CableEndpoint(CableEndpointKind.Rack, rack.Position, rack.RackName, RackId: rack.RackId);
            }
        }

        return null;
    }

    // ===================================================================== Pintado

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void ApplyTheme()
    {
        var palette = Palette;
        _selectionHalo.Stroke = palette.Accent;
        _livePath.Stroke = palette.Accent;
        _targetRing.Stroke = palette.Accent;
        _hud.Background = palette.Elevated;
        _hud.BorderBrush = palette.Accent;
        _hudText.Foreground = palette.TextPrimary;
        _hudText.FontFamily = palette.MonoFont;
        RenderRuns();
        RenderLive();
    }

    private void RenderRuns()
    {
        _runCanvas.Children.Clear();
        _lines.Clear();
        foreach (var run in _runs)
        {
            var (stroke, dashes, baseOpacity) = StyleFor(run);
            var line = new Polyline
            {
                Stroke = stroke,
                StrokeDashArray = dashes,
                StrokeThickness = OrthogonalCableRouter.StrokeWidth,
                StrokeLineJoin = PenLineJoin.Miter,
                StrokeMiterLimit = 2,
                Points = ToPoints(run.Vertices),
                Opacity = (_emphasized is null || _emphasized.Contains(run.Id) ? 1 : DimmedOpacity) * baseOpacity,
                IsHitTestVisible = false,
                Tag = baseOpacity,
            };
            _lines[run.Id] = line;
            _runCanvas.Children.Add(line);
        }

        RenderSelection();
    }

    private void RenderSelection()
    {
        if (SelectedRun is CableRunDto run)
        {
            _selectionHalo.Points = ToPoints(run.Vertices);
            _selectionHalo.Visibility = Visibility.Visible;
        }
        else
        {
            _selectionHalo.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderLive()
    {
        _liveMarkers.Children.Clear();
        var target = Tool.HoverTarget;
        var showTarget = Tool.IsActive && target is not null && !target.IsSameEquipment(Tool.Origin);
        _targetRing.Visibility = showTarget ? Visibility.Visible : Visibility.Collapsed;
        if (showTarget && target is not null)
        {
            SetLeft(_targetRing, target.Anchor.X - (_targetRing.Width / 2));
            SetTop(_targetRing, target.Anchor.Y - (_targetRing.Height / 2));
        }

        if (!Tool.IsRouting)
        {
            _livePath.Points = new PointCollection();
            _hud.Visibility = Visibility.Collapsed;
            return;
        }

        var palette = Palette;
        var path = Tool.LivePath;
        _livePath.Points = ToPoints(path);

        // Codos de 90° (cuadrados de 5 px) y ancla de origen.
        for (var i = 1; i < path.Count - 1; i++)
        {
            AddMarker(path[i], 5, palette.Accent, palette.Elevated);
        }

        if (Tool.FixedPoints.Count > 0)
        {
            AddMarker(Tool.FixedPoints[0], 7, palette.Accent, palette.Accent);
        }

        _hudText.Text = Tool.HudText;
        _hud.Visibility = Visibility.Visible;
        var anchor = Tool.Cursor;
        var left = anchor.X + 14;
        var top = anchor.Y + 12;
        if (_plan is not null)
        {
            left = Math.Min(left, Math.Max(0, _plan.PlanWidthPx - 200));
            top = Math.Min(top, Math.Max(0, _plan.PlanHeightPx - 28));
        }

        SetLeft(_hud, left);
        SetTop(_hud, top);
    }

    private void AddMarker(PlanPoint p, double size, Brush stroke, Brush fill)
    {
        var marker = new Rectangle
        {
            Width = size,
            Height = size,
            Stroke = stroke,
            Fill = fill,
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
        SetLeft(marker, p.X - (size / 2));
        SetTop(marker, p.Y - (size / 2));
        _liveMarkers.Children.Add(marker);
    }

    private void OnToolCableCompleted(object? sender, CableCompletedEventArgs e)
    {
        AddRun(e.Run);
        SelectedRunId = _isSelectionEnabled ? e.Run.Id : null;
    }

    private CableRunDto? HitTestRun(PlanPoint p)
    {
        CableRunDto? best = null;
        var bestDistance = HitTolerancePx;
        foreach (var run in _runs)
        {
            for (var i = 1; i < run.Vertices.Count; i++)
            {
                var d = DistanceToOrthogonalSegment(p, run.Vertices[i - 1], run.Vertices[i]);
                if (d <= bestDistance)
                {
                    bestDistance = d;
                    best = run;
                }
            }
        }

        return best;
    }

    private static double DistanceToOrthogonalSegment(PlanPoint p, PlanPoint a, PlanPoint b)
    {
        var cx = Math.Clamp(p.X, Math.Min(a.X, b.X), Math.Max(a.X, b.X));
        var cy = Math.Clamp(p.Y, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y));
        var dx = p.X - cx;
        var dy = p.Y - cy;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static PointCollection ToPoints(IReadOnlyList<PlanPoint> vertices)
    {
        var points = new PointCollection();
        foreach (var v in vertices)
        {
            points.Add(new Point(v.X, v.Y));
        }

        return points;
    }

    /// <summary>
    /// Estilo de un tendido (P2 · ORC-218): el tendido del plano es cableado estructurado → trazo discontinuo
    /// (salvo que su conexión diga otro tipo: latiguillo → continuo). Color: el de <c>ConnectionEntity.Color</c>
    /// si es válido (con contraste ajustado al tema por <see cref="ConnectionVisualHelper"/>); si no, el token
    /// del tendido (VLAN) o la categoría; sin nada de eso, el fallback por tipo/estado del helper.
    /// </summary>
    private (Brush Stroke, DoubleCollection? Dashes, double Opacity) StyleFor(CableRunDto run)
    {
        var cable = run.Cable ?? new CableVisualDto(TopologyConnectionKind.StructuredCabling, null);
        var style = ConnectionBrushFactory.Get(cable, ConnectionBrushFactory.ThemeOf(Palette.Theme));
        var dashes = ConnectionBrushFactory.CreateDashArray(style.Style); // una colección por forma (no se comparten)
        Brush stroke = style.Style.ColorSource == ConnectionColorSource.Explicit || style.Style.IsFaulty
            ? style.Brush
            : LegacyBrushFor(run) ?? style.Brush;
        return (stroke, dashes, style.Opacity);
    }

    /// <summary>Color por token (<see cref="CableRunDto.ColorTokenKey"/>) o, si falta, por categoría conocida; nulo si no hay pista.</summary>
    private Brush? LegacyBrushFor(CableRunDto run)
    {
        var palette = Palette;
        var byToken = run.ColorTokenKey switch
        {
            null or "" => null,
            "RpAccentBrush" => palette.Accent,
            "RpPoeBrush" => palette.Poe,
            "RpLinkUpBrush" => palette.LinkUp,
            "RpLinkDownBrush" => palette.LinkDown,
            "RpPortFreeBrush" => palette.PortFree,
            "RpTextPrimaryBrush" => palette.TextPrimary,
            "RpTextSecondaryBrush" => palette.TextSecondary,
            _ => TryResolveBrush(run.ColorTokenKey),
        };

        if (byToken is not null)
        {
            return byToken;
        }

        return run.Category switch
        {
            "Cat6" => palette.LinkUp,
            "Cat5e" => palette.TextSecondary,
            "Cat7" => palette.Poe,
            _ => null,
        };
    }

    private static Brush? TryResolveBrush(string key)
    {
        try
        {
            return Application.Current?.Resources.TryGetValue(key, out var value) == true ? value as Brush : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
