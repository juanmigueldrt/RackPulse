using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Marcador de la capa de asignación: un puerto cableado (roseta o puerto de rack) o una
/// interfaz inalámbrica de un AP, con el token de color de su red (o nulo si no está asignado).
/// </summary>
/// <param name="Key">Clave estable del destino (la misma que usa el ViewModel).</param>
/// <param name="Position">Posición en el plano.</param>
/// <param name="Label">Etiqueta legible.</param>
/// <param name="ColorTokenKey">Clave <c>Rp*Brush</c> de la red asignada, o nulo si está libre.</param>
/// <param name="IsWireless">Indica si es una interfaz inalámbrica de un AP.</param>
public sealed record PortAssignmentMarker(
    string Key,
    PlanPoint Position,
    string Label,
    string? ColorTokenKey,
    bool IsWireless);

/// <summary>Entrada de la leyenda de colores de la capa.</summary>
/// <param name="Label">Nombre de la red (por ejemplo «VLAN 10 · Wi-Fi Corporativa»).</param>
/// <param name="ColorTokenKey">Clave <c>Rp*Brush</c> de la red.</param>
public sealed record PortAssignmentLegendEntry(string Label, string ColorTokenKey);

/// <summary>
/// Resuelve claves de token <c>Rp*Brush</c> (las de <see cref="NetworkDto.ColorTokenKey"/>) al pincel
/// del tema real de un elemento, sin colores hex fuera de <c>UniFiTheme.xaml</c>.
/// </summary>
public static class NetworkTokenBrushes
{
    /// <summary>Tokens del tema ofrecidos como color identificador de una red, en el orden del selector (D16).</summary>
    public static IReadOnlyList<string> PaletteKeys { get; } = new[]
    {
        "RpPortFreeBrush",
        "RpAccentBrush",
        "RpAccentHoverBrush",
        "RpAccentPressedBrush",
        "RpLinkUpBrush",
        "RpPoeBrush",
        "RpLinkDownBrush",
        "RpTextSecondaryBrush",
    };

    /// <summary>Nombre legible de un token (accesibilidad y tooltips del selector).</summary>
    public static string DisplayName(string? tokenKey) => tokenKey switch
    {
        "RpPortFreeBrush" => "Gris neutro",
        "RpAccentBrush" => "Azul acento",
        "RpAccentHoverBrush" => "Azul intenso",
        "RpAccentPressedBrush" => "Azul oscuro",
        "RpLinkUpBrush" => "Verde",
        "RpPoeBrush" => "Ámbar",
        "RpLinkDownBrush" => "Rojo",
        "RpTextSecondaryBrush" => "Gris claro",
        null or "" => "Sin color",
        _ => tokenKey,
    };

    /// <summary>
    /// Devuelve el pincel del token para el tema real de <paramref name="scope"/>. Si la clave no es un
    /// token <c>Rp*Brush</c> conocido, devuelve <c>RpPortFreeBrush</c>.
    /// </summary>
    public static Brush Resolve(string? tokenKey, FrameworkElement? scope)
    {
        var key = IsTokenKey(tokenKey) ? tokenKey! : "RpPortFreeBrush";
        return TryResolve(key, scope)
            ?? TryResolve("RpPortFreeBrush", scope)
            ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }

    /// <summary>Pincel de un token de sistema del tema (<c>Ds…Brush</c>, p. ej. atención) sin la validación de tokens de usuario; si falta, <c>RpPortFreeBrush</c>.</summary>
    public static Brush ResolveSystem(string brushKey, FrameworkElement? scope) =>
        TryResolve(brushKey, scope) ?? Resolve("RpPortFreeBrush", scope);

    /// <summary>Indica si la clave tiene forma de token de pincel del tema (<c>Rp…Brush</c>).</summary>
    public static bool IsTokenKey(string? tokenKey) =>
        tokenKey is not null
        && tokenKey.StartsWith("Rp", StringComparison.Ordinal)
        && tokenKey.EndsWith("Brush", StringComparison.Ordinal);

    private static Brush? TryResolve(string brushKey, FrameworkElement? scope)
    {
        var colorKey = brushKey[..^"Brush".Length] + "Color";
        foreach (var themeKey in ThemeKeys(scope))
        {
            // Los temas Dark/Light definen el color; el de alto contraste solo pinceles.
            if (TryFindThemed(colorKey, themeKey, scope, out var colorValue) && colorValue is Windows.UI.Color color)
            {
                return new SolidColorBrush(color);
            }

            if (TryFindThemed(brushKey, themeKey, scope, out var brushValue) && brushValue is Brush brush)
            {
                return brush;
            }
        }

        var appResources = Application.Current?.Resources;
        return appResources is not null && appResources.TryGetValue(brushKey, out var value) ? value as Brush : null;
    }

    private static string[] ThemeKeys(FrameworkElement? scope)
    {
        var theme = scope?.ActualTheme ?? ElementTheme.Default;
        if (theme == ElementTheme.Default)
        {
            theme = Application.Current?.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        }

        var light = theme == ElementTheme.Light;
        if (IsHighContrast())
        {
            return light ? new[] { "HighContrast", "Light", "Default" } : new[] { "HighContrast", "Default", "Dark" };
        }

        return light ? new[] { "Light", "Default", "Dark" } : new[] { "Default", "Dark" };
    }

    private static bool IsHighContrast()
    {
        try
        {
            return new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryFindThemed(string key, string themeKey, FrameworkElement? scope, out object? value)
    {
        if (scope is not null && TryFindInTheme(scope.Resources, key, themeKey, out value))
        {
            return true;
        }

        var appResources = Application.Current?.Resources;
        if (appResources is not null && TryFindInTheme(appResources, key, themeKey, out value))
        {
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryFindInTheme(ResourceDictionary dictionary, string key, string themeKey, out object? value)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out var themed)
            && themed is ResourceDictionary themeDictionary
            && themeDictionary.TryGetValue(key, out value))
        {
            return true;
        }

        var merged = dictionary.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            if (TryFindInTheme(merged[i], key, themeKey, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }
}

/// <summary>
/// Capa de asignación de puertos (ORC-188, D18). Pinta de forma sutil las salas de fondo, los puertos
/// cableados (rosetas y puertos de rack) y las interfaces inalámbricas de los AP con el color de su
/// red/VLAN, una leyenda de colores y la selección por clic.
/// No depende de <c>RoomLayer</c>: dibuja sus propias salas con baja opacidad.
/// </summary>
public sealed partial class PortAssignmentLayer : FloorPlanLayer
{
    private const double WiredSize = 12;
    private const double WirelessSize = 16;
    private const double SelectionPadding = 5;
    private const double ClusterRadius = 14;
    private const double HitRadius = 11;
    private const double CoverageRadius = 64;
    private const double RoomFillOpacity = 0.35;
    private const double CoverageOpacity = 0.45;

    private readonly Canvas _rooms = new() { IsHitTestVisible = false };
    private readonly Canvas _coverage = new() { IsHitTestVisible = false };
    private readonly Canvas _markers = new() { IsHitTestVisible = false };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Dictionary<string, Point> _drawnCenters = new(StringComparer.Ordinal);

    private FloorPlanDto? _plan;
    private IReadOnlyList<PortAssignmentMarker> _items = Array.Empty<PortAssignmentMarker>();
    private IReadOnlyList<PortAssignmentLegendEntry> _legend = Array.Empty<PortAssignmentLegendEntry>();
    private string? _selectedKey;

    public PortAssignmentLayer()
    {
        Children.Add(_rooms);
        Children.Add(_coverage);
        Children.Add(_markers);
        Children.Add(_overlay);
    }

    /// <summary>Se lanza al seleccionar un marcador con clic; el argumento es su <see cref="PortAssignmentMarker.Key"/>.</summary>
    public event EventHandler<string>? MarkerSelected;

    /// <summary>Clave del marcador seleccionado, o nulo.</summary>
    public string? SelectedKey => _selectedKey;

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        _plan = plan;
        DrawRooms();
        DrawMarkers();
    }

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        DrawRooms();
        DrawMarkers();
    }

    /// <summary>Sustituye los marcadores y la leyenda y redibuja al instante.</summary>
    public void SetMarkers(IReadOnlyList<PortAssignmentMarker> markers, IReadOnlyList<PortAssignmentLegendEntry> legend)
    {
        _items = markers ?? Array.Empty<PortAssignmentMarker>();
        _legend = legend ?? Array.Empty<PortAssignmentLegendEntry>();
        if (_selectedKey is not null && !_items.Any(m => m.Key == _selectedKey))
        {
            _selectedKey = null;
        }

        DrawMarkers();
    }

    /// <summary>Marca un marcador como seleccionado (sin lanzar <see cref="MarkerSelected"/>).</summary>
    public void Select(string? key)
    {
        if (string.Equals(_selectedKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _selectedKey = key;
        DrawMarkers();
    }

    /// <summary>Centro dibujado de un marcador (tras repartir los coincidentes), para centrar la vista.</summary>
    public PlanPoint? GetMarkerCenter(string key) =>
        _drawnCenters.TryGetValue(key, out var c) ? new PlanPoint(c.X, c.Y) : null;

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        string? hit = null;
        var best = double.MaxValue;
        foreach (var (key, center) in _drawnCenters)
        {
            var dx = center.X - p.X;
            var dy = center.Y - p.Y;
            var d = (dx * dx) + (dy * dy);
            if (d <= HitRadius * HitRadius && d < best)
            {
                best = d;
                hit = key;
            }
        }

        if (hit is null)
        {
            return false;
        }

        Select(hit);
        MarkerSelected?.Invoke(this, hit);
        return true;
    }

    private void DrawRooms()
    {
        _rooms.Children.Clear();
        if (_plan is null)
        {
            return;
        }

        var palette = PortBrushPalette.Resolve(this);
        foreach (var room in _plan.Rooms)
        {
            if (room.Outline.Count < 3)
            {
                continue;
            }

            var points = new PointCollection();
            foreach (var v in room.Outline)
            {
                points.Add(new Point(v.X, v.Y));
            }

            _rooms.Children.Add(new Polygon
            {
                Points = points,
                Fill = palette.Elevated,
                Opacity = RoomFillOpacity,
            });

            // El trazo encima con opacidad completa para que el muro se lea.
            var outline = new PointCollection();
            foreach (var v in room.Outline)
            {
                outline.Add(new Point(v.X, v.Y));
            }

            _rooms.Children.Add(new Polygon { Points = outline, Stroke = palette.Border, StrokeThickness = 2 });

            var minX = room.Outline.Min(v => v.X);
            var minY = room.Outline.Min(v => v.Y);
            var name = new TextBlock
            {
                Text = room.Name.ToUpperInvariant(),
                FontFamily = palette.UiFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = palette.TextSecondary,
                CharacterSpacing = 40,
            };
            SetLeft(name, minX + 10);
            SetTop(name, minY + 8);
            _rooms.Children.Add(name);
        }
    }

    private void DrawMarkers()
    {
        _coverage.Children.Clear();
        _markers.Children.Clear();
        _overlay.Children.Clear();
        _drawnCenters.Clear();
        if (_plan is null)
        {
            return;
        }

        var palette = PortBrushPalette.Resolve(this);

        // Los marcadores que comparten posición (puertos de un rack, SSID de un AP) se reparten en corona.
        foreach (var group in _items.GroupBy(m => (Math.Round(m.Position.X, 1), Math.Round(m.Position.Y, 1))))
        {
            var list = group.ToList();
            var origin = new Point(group.Key.Item1, group.Key.Item2);

            var firstWireless = list.FirstOrDefault(m => m.IsWireless && m.ColorTokenKey is not null);
            if (firstWireless is not null)
            {
                DrawCoverage(origin, NetworkTokenBrushes.Resolve(firstWireless.ColorTokenKey, this));
            }

            for (var i = 0; i < list.Count; i++)
            {
                var center = origin;
                if (list.Count > 1)
                {
                    var radius = ClusterRadius + (Math.Max(0, list.Count - 6) * 1.6);
                    var angle = (-Math.PI / 2) + (2 * Math.PI * i / list.Count);
                    center = new Point(origin.X + (radius * Math.Cos(angle)), origin.Y + (radius * Math.Sin(angle)));
                }

                DrawMarker(list[i], center, palette);
                _drawnCenters[list[i].Key] = center;
            }
        }

        DrawSelectionLabel(palette);
        DrawLegend(palette);
    }

    private void DrawCoverage(Point center, Brush brush)
    {
        var ring = new Ellipse
        {
            Width = CoverageRadius * 2,
            Height = CoverageRadius * 2,
            Stroke = brush,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            Opacity = CoverageOpacity,
        };
        SetLeft(ring, center.X - CoverageRadius);
        SetTop(ring, center.Y - CoverageRadius);
        _coverage.Children.Add(ring);
    }

    private void DrawMarker(PortAssignmentMarker marker, Point center, PortBrushPalette palette)
    {
        var assigned = marker.ColorTokenKey is not null;
        var fill = assigned ? NetworkTokenBrushes.Resolve(marker.ColorTokenKey, this) : palette.Surface;
        var stroke = assigned ? palette.Canvas : palette.PortFree;
        var selected = string.Equals(marker.Key, _selectedKey, StringComparison.Ordinal);

        if (selected)
        {
            var size = (marker.IsWireless ? WirelessSize : WiredSize) + (SelectionPadding * 2);
            var halo = new Ellipse
            {
                Width = size,
                Height = size,
                Stroke = palette.Accent,
                StrokeThickness = 2,
                StrokeDashArray = new DoubleCollection { 2, 2 },
            };
            SetLeft(halo, center.X - (size / 2));
            SetTop(halo, center.Y - (size / 2));
            _markers.Children.Add(halo);
        }

        Shape shape;
        double s;
        if (marker.IsWireless)
        {
            s = WirelessSize;
            shape = new Ellipse { Width = s, Height = s };
        }
        else
        {
            s = WiredSize;
            shape = new Rectangle { Width = s, Height = s, RadiusX = 2, RadiusY = 2 };
        }

        shape.Fill = fill;
        shape.Stroke = selected ? palette.Accent : stroke;
        shape.StrokeThickness = 1.5;
        if (!assigned)
        {
            shape.StrokeDashArray = new DoubleCollection { 2, 1.5 };
        }

        SetLeft(shape, center.X - (s / 2));
        SetTop(shape, center.Y - (s / 2));
        _markers.Children.Add(shape);

        if (marker.IsWireless)
        {
            // Punto central: distingue el AP de una roseta incluso sin color.
            var dot = new Ellipse { Width = 4, Height = 4, Fill = assigned ? palette.OnAccent : palette.PortFree };
            SetLeft(dot, center.X - 2);
            SetTop(dot, center.Y - 2);
            _markers.Children.Add(dot);
        }
    }

    private void DrawSelectionLabel(PortBrushPalette palette)
    {
        if (_selectedKey is null || !_drawnCenters.TryGetValue(_selectedKey, out var center))
        {
            return;
        }

        var marker = _items.FirstOrDefault(m => m.Key == _selectedKey);
        if (marker is null)
        {
            return;
        }

        var label = new Border
        {
            Background = palette.Surface,
            BorderBrush = marker.ColorTokenKey is null ? palette.Border : NetworkTokenBrushes.Resolve(marker.ColorTokenKey, this),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 3),
            Child = new TextBlock
            {
                Text = marker.Label,
                FontFamily = palette.MonoFont,
                FontSize = 11,
                Foreground = palette.TextPrimary,
            },
        };
        SetLeft(label, center.X + 14);
        SetTop(label, center.Y - 11);
        _overlay.Children.Add(label);
    }

    private void DrawLegend(PortBrushPalette palette)
    {
        if (_legend.Count == 0)
        {
            return;
        }

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock
        {
            Text = "LEYENDA",
            FontFamily = palette.UiFont,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextSecondary,
            CharacterSpacing = 60,
        });

        foreach (var entry in _legend)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = NetworkTokenBrushes.Resolve(entry.ColorTokenKey, this),
                VerticalAlignment = VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock
            {
                Text = entry.Label,
                FontFamily = palette.UiFont,
                FontSize = 11,
                Foreground = palette.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(row);
        }

        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        kinds.Children.Add(LegendGlyph(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2 }, "Cableado", palette));
        kinds.Children.Add(LegendGlyph(new Ellipse { Width = 10, Height = 10 }, "Inalámbrico", palette));
        stack.Children.Add(kinds);

        var card = new Border
        {
            Background = palette.Surface,
            BorderBrush = palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Child = stack,
        };
        SetLeft(card, 12);
        SetTop(card, 12);
        _overlay.Children.Add(card);
    }

    private static StackPanel LegendGlyph(Shape glyph, string text, PortBrushPalette palette)
    {
        glyph.Stroke = palette.TextSecondary;
        glyph.StrokeThickness = 1.5;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(glyph);
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = palette.UiFont,
            FontSize = 11,
            Foreground = palette.TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }
}
