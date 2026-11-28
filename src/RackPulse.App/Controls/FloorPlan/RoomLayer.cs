using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Capa de habitaciones del plano (ORC-186 · D02/L02). Pinta cada <see cref="RoomDto"/> como un
/// <see cref="Polygon"/> con su contorno, relleno translúcido (<c>RpElevatedBrush</c>), muro
/// <c>RpBorderBrush</c> y etiqueta con nombre y categoría. Reutilizable por otros módulos
/// (editor, rack en plano, asignación de puertos). Sin hex: todo sale de <see cref="PortBrushPalette"/>.
/// </summary>
public sealed partial class RoomLayer : FloorPlanLayer
{
    private const double WallThickness = 2;
    private const double FillOpacity = 0.55;
    private const double HighlightOpacity = 0.18;
    private const double LabelInset = 8;

    private readonly List<RoomVisual> _rooms = new();
    private PortBrushPalette? _palette;
    private RoomId? _highlighted;

    public RoomLayer()
    {
        IsHitTestVisible = true;
    }

    /// <summary>Clic sobre una habitación (no se consume: las capas inferiores no lo necesitan).</summary>
    public event EventHandler<RoomId>? RoomClicked;

    /// <summary>Muestra u oculta la categoría bajo el nombre.</summary>
    public bool ShowCategory { get; set; } = true;

    /// <summary>Habitaciones pintadas.</summary>
    public IReadOnlyList<RoomDto> Rooms => _rooms.Select(r => r.Room).ToList();

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Children.Clear();
        _rooms.Clear();
        _palette = PortBrushPalette.Resolve(this);

        foreach (var room in plan.Rooms)
        {
            if (room.Outline.Count < 3)
            {
                continue;
            }

            var polygon = new Polygon
            {
                StrokeThickness = WallThickness,
                StrokeLineJoin = PenLineJoin.Miter,
                IsHitTestVisible = true,
            };

            var points = new PointCollection();
            foreach (var p in room.Outline)
            {
                points.Add(new Point(p.X, p.Y));
            }

            polygon.Points = points;

            var bounds = BoundsOf(room.Outline);
            var name = new TextBlock
            {
                Text = room.Name.ToUpperInvariant(),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                CharacterSpacing = 40,
                IsHitTestVisible = false,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(24, bounds.Width - LabelInset * 2),
            };

            var category = new TextBlock
            {
                Text = room.Category,
                FontSize = 10,
                IsHitTestVisible = false,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(24, bounds.Width - LabelInset * 2),
                Visibility = ShowCategory && !string.IsNullOrWhiteSpace(room.Category) ? Visibility.Visible : Visibility.Collapsed,
            };

            var label = new StackPanel { Spacing = 1, IsHitTestVisible = false };
            label.Children.Add(name);
            label.Children.Add(category);
            SetLeft(label, bounds.X + LabelInset);
            SetTop(label, bounds.Y + LabelInset - 2);

            Children.Add(polygon);
            Children.Add(label);
            _rooms.Add(new RoomVisual(room, polygon, name, category, bounds));
        }

        ApplyBrushes();
    }

    public override void OnThemeChanged()
    {
        _palette = PortBrushPalette.Resolve(this);
        ApplyBrushes();
    }

    /// <summary>Resalta una habitación (relleno de acento suave) o quita el resaltado con <c>null</c>.</summary>
    public void HighlightRoom(RoomId? roomId)
    {
        if (_highlighted == roomId)
        {
            return;
        }

        _highlighted = roomId;
        ApplyBrushes();
    }

    /// <summary>Habitación que contiene el punto, o nulo (prueba punto en polígono, par-impar).</summary>
    public RoomDto? HitTest(PlanPoint p)
    {
        for (var i = _rooms.Count - 1; i >= 0; i--)
        {
            var r = _rooms[i];
            if (r.Bounds.Contains(new Point(p.X, p.Y)) && Contains(r.Room.Outline, p))
            {
                return r.Room;
            }
        }

        return null;
    }

    public override bool HandlePointerReleased(PlanPoint p, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (RoomClicked is not null && HitTest(p) is { } room)
        {
            RoomClicked.Invoke(this, room.Id);
        }

        return false;
    }

    private void ApplyBrushes()
    {
        var palette = _palette ??= PortBrushPalette.Resolve(this);
        var fill = Translucent(palette.Elevated, FillOpacity);
        var highlight = Translucent(palette.Accent, HighlightOpacity);

        foreach (var r in _rooms)
        {
            r.Polygon.Fill = _highlighted == r.Room.Id ? highlight : fill;
            r.Polygon.Stroke = _highlighted == r.Room.Id ? palette.Accent : palette.Border;
            r.Name.Foreground = palette.TextSecondary;
            r.Category.Foreground = palette.TextSecondary;
            r.Category.Opacity = 0.75;
            r.Name.FontFamily = palette.UiFont;
            r.Category.FontFamily = palette.UiFont;
        }
    }

    /// <summary>Copia el color del token con opacidad propia (no altera el pincel compartido del tema).</summary>
    private static Brush Translucent(Brush brush, double opacity) =>
        brush is SolidColorBrush solid
            ? new SolidColorBrush(solid.Color) { Opacity = opacity }
            : brush;

    private static Rect BoundsOf(IReadOnlyList<PlanPoint> outline)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in outline)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        return new Rect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
    }

    private static bool Contains(IReadOnlyList<PlanPoint> polygon, PlanPoint p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private sealed record RoomVisual(RoomDto Room, Polygon Polygon, TextBlock Name, TextBlock Category, Rect Bounds);
}
