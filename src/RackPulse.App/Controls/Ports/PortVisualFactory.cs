using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace RackPulse.App.Controls.Ports;

/// <summary>
/// Pinceles del tema resueltos una sola vez (por chasis o por tema de la aplicación) a partir
/// de los tokens Rp* de <c>Themes/UniFiTheme.xaml</c>. Todos los puertos de un chasis comparten
/// las mismas instancias: nunca se crea un pincel por puerto.
/// </summary>
public sealed class PortBrushPalette
{
    private static readonly Dictionary<string, PortBrushPalette> AppPalettes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, PortBrushPalette> ThemePalettes = new(StringComparer.Ordinal);

    private PortBrushPalette(ElementTheme theme)
    {
        Theme = theme;
    }

    /// <summary>Tema (Light/Dark) para el que se resolvió la paleta.</summary>
    public ElementTheme Theme { get; }

    /// <summary>LED de enlace activo (<c>RpLinkUpBrush</c>).</summary>
    public Brush LinkUp { get; private set; } = null!;

    /// <summary>Cable averiado anotado (<c>RpLinkDownBrush</c>, ORC-271).</summary>
    public Brush LinkDown { get; private set; } = null!;

    /// <summary>Contorno de puerto planificado (<c>DsFillSystemAttentionBrush</c>, ORC-271).</summary>
    public Brush Attention { get; private set; } = null!;

    /// <summary>LED de puerto libre o deshabilitado (<c>RpPortFreeBrush</c>).</summary>
    public Brush PortFree { get; private set; } = null!;

    /// <summary>Indicador PoE (<c>RpPoeBrush</c>).</summary>
    public Brush Poe { get; private set; } = null!;

    /// <summary>Borde de resaltado (<c>RpAccentBrush</c>).</summary>
    public Brush Accent { get; private set; } = null!;

    /// <summary>Texto sobre acento (<c>RpOnAccentBrush</c>).</summary>
    public Brush OnAccent { get; private set; } = null!;

    /// <summary>Fondo de resaltado (<c>RpElevatedBrush</c>).</summary>
    public Brush Elevated { get; private set; } = null!;

    /// <summary>Superficie de chasis y jaulas SFP (<c>RpSurfaceBrush</c>).</summary>
    public Brush Surface { get; private set; } = null!;

    /// <summary>Lienzo (huecos de las orejas de montaje) (<c>RpCanvasBrush</c>).</summary>
    public Brush Canvas { get; private set; } = null!;

    /// <summary>Contornos (<c>RpBorderBrush</c>).</summary>
    public Brush Border { get; private set; } = null!;

    /// <summary>Texto principal (<c>RpTextPrimaryBrush</c>).</summary>
    public Brush TextPrimary { get; private set; } = null!;

    /// <summary>Texto secundario (<c>RpTextSecondaryBrush</c>).</summary>
    public Brush TextSecondary { get; private set; } = null!;

    /// <summary>
    /// Interior del conector (siempre el <c>RpSurfaceColor</c> oscuro, #1C1F26): el hueco de un
    /// RJ45/SFP es oscuro en ambos temas y el LED debe leerse nítido sobre él.
    /// </summary>
    public Brush Socket { get; private set; } = null!;

    /// <summary>Chincheta de dispositivo / endpoint: relleno (<c>RpPlanPinDeviceBrush</c>).</summary>
    public Brush PinDevice { get; private set; } = null!;

    /// <summary>Glifo de la chincheta de dispositivo (<c>RpPlanPinDeviceGlyphBrush</c>).</summary>
    public Brush PinDeviceGlyph { get; private set; } = null!;

    /// <summary>Chincheta de rack: relleno (<c>RpPlanPinRackBrush</c>).</summary>
    public Brush PinRack { get; private set; } = null!;

    /// <summary>Glifo de la chincheta de rack (<c>RpPlanPinRackGlyphBrush</c>).</summary>
    public Brush PinRackGlyph { get; private set; } = null!;

    /// <summary>Roseta / outlet: relleno (<c>RpPlanPinOutletBrush</c>).</summary>
    public Brush PinOutlet { get; private set; } = null!;

    /// <summary>Roseta / outlet: borde (<c>RpPlanPinOutletBorderBrush</c>).</summary>
    public Brush PinOutletBorder { get; private set; } = null!;

    /// <summary>Roseta / outlet: glifo (<c>RpPlanPinOutletGlyphBrush</c>).</summary>
    public Brush PinOutletGlyph { get; private set; } = null!;

    /// <summary>Línea fina de conexión hacia racks (<c>RpPlanConnectionBrush</c>).</summary>
    public Brush Connection { get; private set; } = null!;

    /// <summary>Relleno cálido translúcido de una sala (<c>RpPlanRoomFillBrush</c>).</summary>
    public Brush RoomFill { get; private set; } = null!;

    /// <summary>Borde de una sala (<c>RpPlanRoomBorderBrush</c>).</summary>
    public Brush RoomBorder { get; private set; } = null!;

    /// <summary>Relleno de zonas ajenas / atenuadas (<c>RpPlanRoomForeignFillBrush</c>).</summary>
    public Brush RoomForeignFill { get; private set; } = null!;

    /// <summary>Relleno del mobiliario del plano (<c>RpPlanFurnitureFillBrush</c>; ORC-268).</summary>
    public Brush FurnitureFill { get; private set; } = null!;

    /// <summary>Trazo del cuerpo del mobiliario (<c>RpPlanFurnitureStrokeBrush</c>).</summary>
    public Brush FurnitureStroke { get; private set; } = null!;

    /// <summary>Detalles del mobiliario: sillas, arcos de puerta, peldaños (<c>RpPlanFurnitureDetailBrush</c>).</summary>
    public Brush FurnitureDetail { get; private set; } = null!;

    /// <summary>Elementos arquitectónicos: muros, pilares, marcos (<c>RpPlanFurnitureArchitectureBrush</c>).</summary>
    public Brush FurnitureArchitecture { get; private set; } = null!;

    /// <summary>Etiqueta del mobiliario (<c>RpPlanFurnitureLabelBrush</c>).</summary>
    public Brush FurnitureLabel { get; private set; } = null!;

    /// <summary>Pared maciza (<c>RpPlanWallSolidBrush</c>).</summary>
    public Brush WallSolid { get; private set; } = null!;

    /// <summary>Tabique ligero (<c>RpPlanWallLightBrush</c>).</summary>
    public Brush WallLight { get; private set; } = null!;

    /// <summary>Pared acristalada (<c>RpPlanWallGlassBrush</c>).</summary>
    public Brush WallGlass { get; private set; } = null!;

    /// <summary>Cuerda y circunferencia guía de la pared (<c>RpPlanWallGuideBrush</c>).</summary>
    public Brush WallGuide { get; private set; } = null!;

    /// <summary>Pincel transparente (mantiene el hit-test del puerto sin resaltar).</summary>
    public Brush Transparent { get; private set; } = null!;

    /// <summary>Familia monoespaciada (<c>RpMonoFontFamily</c>) para los números de puerto.</summary>
    public FontFamily MonoFont { get; private set; } = null!;

    /// <summary>Familia de interfaz (<c>RpFontFamily</c>) para etiquetas de chasis.</summary>
    public FontFamily UiFont { get; private set; } = null!;

    /// <summary>
    /// Resuelve la paleta para el <see cref="FrameworkElement.ActualTheme"/> de <paramref name="scope"/>
    /// (buscando primero en <see cref="FrameworkElement.Resources"/> y luego en los recursos de la aplicación).
    /// Los chasis la llaman una vez al construirse y otra en cada <c>ActualThemeChanged</c>.
    /// </summary>
    public static PortBrushPalette Resolve(FrameworkElement scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Build(NormalizeTheme(scope.ActualTheme), scope);
    }

    /// <summary>
    /// Como <see cref="Resolve"/>, pero cacheada por tema (y alto contraste) cuando <paramref name="scope"/> no
    /// tiene recursos locales: todos los chasis de un rack comparten la misma resolución de tokens, así que
    /// el cambio de tema de un rack de 34 chasis resuelve los tokens una sola vez.
    /// </summary>
    public static PortBrushPalette ResolveShared(FrameworkElement scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Resources.Count > 0)
        {
            return Resolve(scope);
        }

        var theme = NormalizeTheme(scope.ActualTheme);
        var key = (IsHighContrast() ? "HC-" : string.Empty) + theme.ToString();
        if (!ThemePalettes.TryGetValue(key, out var palette))
        {
            palette = Build(theme, scope: null);
            ThemePalettes[key] = palette;
        }

        return palette;
    }

    /// <summary>
    /// Paleta del tema de la aplicación (<see cref="Application.RequestedTheme"/>), cacheada por tema.
    /// Se usa cuando se crea un puerto sin paleta explícita.
    /// </summary>
    public static PortBrushPalette ForApplication()
    {
        var theme = NormalizeTheme(ElementTheme.Default);
        var key = (IsHighContrast() ? "HC-" : string.Empty) + theme.ToString();
        if (!AppPalettes.TryGetValue(key, out var palette))
        {
            palette = Build(theme, scope: null);
            AppPalettes[key] = palette;
        }

        return palette;
    }

    private static PortBrushPalette Build(ElementTheme theme, FrameworkElement? scope)
    {
        var highContrast = IsHighContrast();
        var themeKeys = highContrast
            ? new[] { "HighContrast", theme == ElementTheme.Light ? "Light" : "Default", "Dark" }
            : theme == ElementTheme.Light
                ? new[] { "Light", "Default", "Dark" }
                : new[] { "Default", "Dark" };
        var darkKeys = highContrast
            ? new[] { "HighContrast", "Default", "Dark" }
            : new[] { "Default", "Dark" };

        var transparent = new SolidColorBrush(Colors.Transparent);
        var portFree = ResolveBrush("RpPortFree", themeKeys, scope) ?? new SolidColorBrush(Colors.Gray);
        var border = ResolveBrush("RpBorder", themeKeys, scope) ?? portFree;
        var surface = ResolveBrush("RpSurface", themeKeys, scope) ?? transparent;
        var textPrimary = ResolveBrush("RpTextPrimary", themeKeys, scope) ?? portFree;

        return new PortBrushPalette(theme)
        {
            Transparent = transparent,
            PortFree = portFree,
            Border = border,
            Surface = surface,
            TextPrimary = textPrimary,
            LinkUp = ResolveBrush("RpLinkUp", themeKeys, scope) ?? portFree,
            LinkDown = ResolveBrush("RpLinkDown", themeKeys, scope) ?? portFree,
            Attention = ResolveBrush("DsFillSystemAttention", themeKeys, scope) ?? portFree,
            Poe = ResolveBrush("RpPoe", themeKeys, scope) ?? portFree,
            Accent = ResolveBrush("RpAccent", themeKeys, scope) ?? border,
            OnAccent = ResolveBrush("RpOnAccent", themeKeys, scope) ?? textPrimary,
            Elevated = ResolveBrush("RpElevated", themeKeys, scope) ?? surface,
            Canvas = ResolveBrush("RpCanvas", themeKeys, scope) ?? surface,
            TextSecondary = ResolveBrush("RpTextSecondary", themeKeys, scope) ?? textPrimary,
            PinDevice = ResolveBrush("RpPlanPinDevice", themeKeys, scope) ?? textPrimary,
            PinDeviceGlyph = ResolveBrush("RpPlanPinDeviceGlyph", themeKeys, scope) ?? surface,
            PinRack = ResolveBrush("RpPlanPinRack", themeKeys, scope) ?? ResolveBrush("RpLinkUp", themeKeys, scope) ?? portFree,
            PinRackGlyph = ResolveBrush("RpPlanPinRackGlyph", themeKeys, scope) ?? surface,
            PinOutlet = ResolveBrush("RpPlanPinOutlet", themeKeys, scope) ?? surface,
            PinOutletBorder = ResolveBrush("RpPlanPinOutletBorder", themeKeys, scope) ?? portFree,
            PinOutletGlyph = ResolveBrush("RpPlanPinOutletGlyph", themeKeys, scope) ?? portFree,
            Connection = ResolveBrush("RpPlanConnection", themeKeys, scope) ?? ResolveBrush("RpPoe", themeKeys, scope) ?? portFree,
            RoomFill = ResolveBrush("RpPlanRoomFill", themeKeys, scope) ?? surface,
            RoomBorder = ResolveBrush("RpPlanRoomBorder", themeKeys, scope) ?? border,
            RoomForeignFill = ResolveBrush("RpPlanRoomForeignFill", themeKeys, scope) ?? surface,
            FurnitureFill = ResolveBrush("RpPlanFurnitureFill", themeKeys, scope) ?? surface,
            FurnitureStroke = ResolveBrush("RpPlanFurnitureStroke", themeKeys, scope) ?? border,
            FurnitureDetail = ResolveBrush("RpPlanFurnitureDetail", themeKeys, scope) ?? portFree,
            FurnitureArchitecture = ResolveBrush("RpPlanFurnitureArchitecture", themeKeys, scope) ?? textPrimary,
            FurnitureLabel = ResolveBrush("RpPlanFurnitureLabel", themeKeys, scope) ?? textPrimary,
            WallSolid = ResolveBrush("RpPlanWallSolid", themeKeys, scope) ?? textPrimary,
            WallLight = ResolveBrush("RpPlanWallLight", themeKeys, scope) ?? border,
            WallGlass = ResolveBrush("RpPlanWallGlass", themeKeys, scope) ?? portFree,
            WallGuide = ResolveBrush("RpPlanWallGuide", themeKeys, scope) ?? border,
            Socket = ResolveBrush("RpSurface", darkKeys, scope) ?? surface,
            MonoFont = ResolveUntyped("RpMonoFontFamily", scope) as FontFamily ?? new FontFamily("Consolas"),
            UiFont = ResolveUntyped("RpFontFamily", scope) as FontFamily ?? new FontFamily("Segoe UI"),
        };
    }

    private static ElementTheme NormalizeTheme(ElementTheme theme)
    {
        if (theme != ElementTheme.Default)
        {
            return theme;
        }

        return Application.Current?.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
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

    /// <summary>
    /// Busca <c>{token}Color</c> (y crea un único pincel para la paleta) o, si el tema solo define
    /// pinceles (alto contraste), <c>{token}Brush</c>; recorre los temas en orden de preferencia.
    /// </summary>
    private static Brush? ResolveBrush(string token, string[] themeKeys, FrameworkElement? scope)
    {
        foreach (var themeKey in themeKeys)
        {
            if (TryFindThemed(token + "Color", themeKey, scope, out var colorValue) && colorValue is Windows.UI.Color color)
            {
                return new SolidColorBrush(color);
            }

            if (TryFindThemed(token + "Brush", themeKey, scope, out var brushValue) && brushValue is Brush brush)
            {
                return brush;
            }
        }

        return ResolveUntyped(token + "Brush", scope) as Brush;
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

    private static object? ResolveUntyped(string key, FrameworkElement? scope)
    {
        if (scope is not null && scope.Resources.TryGetValue(key, out var local))
        {
            return local;
        }

        var appResources = Application.Current?.Resources;
        return appResources is not null && appResources.TryGetValue(key, out var value) ? value : null;
    }
}

/// <summary>
/// Referencias ligeras a las piezas de un puerto creado por <see cref="PortVisualFactory"/>,
/// para que <see cref="PortVisualState"/> cambie pinceles en O(1) sin recorrer el árbol visual.
/// </summary>
internal sealed class PortVisualParts
{
    public PortVisualParts(
        Border root,
        Shape outline,
        Shape? innerCage,
        Rectangle led,
        Ellipse? poe,
        TextBlock label,
        PortMedium medium,
        PortBrushPalette palette)
    {
        Root = root;
        Outline = outline;
        InnerCage = innerCage;
        Led = led;
        Poe = poe;
        Label = label;
        Medium = medium;
        Palette = palette;
    }

    public Border Root { get; }

    public Shape Outline { get; }

    public Shape? InnerCage { get; }

    public Rectangle Led { get; }

    public Ellipse? Poe { get; }

    public TextBlock Label { get; }

    public PortMedium Medium { get; }

    public PortBrushPalette Palette { get; set; }

    public PortLinkState State { get; set; }

    public bool Highlighted { get; set; }
}

/// <summary>
/// Crea el visual ligero de un puerto (sin <c>UserControl</c>, bindings ni <c>VisualStateManager</c>).
/// El elemento raíz devuelto es un <see cref="Border"/> cuyo <see cref="FrameworkElement.Tag"/> es el
/// <see cref="PortId"/> del puerto; su tamaño total lo da <see cref="GetFootprint(PortMedium)"/>.
/// </summary>
public static class PortVisualFactory
{
    /// <summary>Ancho del cuerpo RJ45.</summary>
    public const double Rj45Width = 22;

    /// <summary>Alto del cuerpo RJ45.</summary>
    public const double Rj45Height = 18;

    /// <summary>Ancho de la jaula SFP+.</summary>
    public const double SfpWidth = 26;

    /// <summary>Alto de la jaula SFP+.</summary>
    public const double SfpHeight = 16;

    /// <summary>Alto reservado al número de puerto.</summary>
    public const double LabelHeight = 10;

    /// <summary>Lado del LED de estado.</summary>
    public const double LedSize = 4;

    /// <summary>Borde (1) + relleno (1) del contenedor de resaltado, por lado.</summary>
    public const double ChromeInset = 2;

    private static readonly ConditionalWeakTable<FrameworkElement, PortVisualParts> PartsTable = new();

    /// <summary>Crea el puerto con la paleta de la aplicación; la etiqueta va encima en la fila 0.</summary>
    public static FrameworkElement Create(PortDto port) => Create(port, null, port.Row == 0);

    /// <summary>Crea el visual del puerto y le aplica su estado inicial.</summary>
    /// <param name="port">Puerto a representar.</param>
    /// <param name="palette">Paleta cacheada del chasis; si es nula se usa la de la aplicación.</param>
    /// <param name="labelAbove">Coloca el número encima del conector (fila superior) en vez de debajo.</param>
    public static FrameworkElement Create(PortDto port, PortBrushPalette? palette = null, bool labelAbove = false)
    {
        ArgumentNullException.ThrowIfNull(port);
        palette ??= PortBrushPalette.ForApplication();

        var isRj45 = port.Medium == PortMedium.Rj45;
        var bodyWidth = isRj45 ? Rj45Width : SfpWidth;
        var bodyHeight = isRj45 ? Rj45Height : SfpHeight;
        var footprint = GetFootprint(port.Medium);

        var body = new Canvas
        {
            Width = bodyWidth,
            Height = bodyHeight,
            UseLayoutRounding = true,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        Shape outline;
        Shape? innerCage = null;
        double ledLeft, ledTop, poeLeft, poeTop;

        if (isRj45)
        {
            // Hueco del conector con la pestaña del clip en el lado opuesto al número.
            var notchAtTop = !labelAbove;
            outline = new Path
            {
                Width = Rj45Width,
                Height = Rj45Height,
                StrokeThickness = 1,
                Data = CreateRj45Silhouette(notchAtTop),
                UseLayoutRounding = true,
            };
            ledLeft = 3;
            poeLeft = Rj45Width - 3 - LedSize;
            ledTop = notchAtTop ? Rj45Height - 3 - LedSize : 3;
            poeTop = ledTop;
        }
        else
        {
            // Jaula SFP+: borde doble (marco exterior + boca interior).
            outline = new Rectangle
            {
                Width = SfpWidth,
                Height = SfpHeight,
                StrokeThickness = 1,
                RadiusX = 1,
                RadiusY = 1,
            };
            innerCage = new Rectangle
            {
                Width = SfpWidth - 6,
                Height = SfpHeight - 6,
                StrokeThickness = 1,
            };
            Canvas.SetLeft(innerCage, 3);
            Canvas.SetTop(innerCage, 3);
            ledLeft = 5;
            ledTop = (SfpHeight - LedSize) / 2;
            poeLeft = SfpWidth - 5 - LedSize;
            poeTop = ledTop;
        }

        body.Children.Add(outline);
        if (innerCage is not null)
        {
            body.Children.Add(innerCage);
        }

        var led = new Rectangle { Width = LedSize, Height = LedSize };
        Canvas.SetLeft(led, ledLeft);
        Canvas.SetTop(led, ledTop);
        body.Children.Add(led);

        Ellipse? poe = null;
        if (port.PoE)
        {
            poe = new Ellipse { Width = LedSize, Height = LedSize };
            Canvas.SetLeft(poe, poeLeft);
            Canvas.SetTop(poe, poeTop);
            body.Children.Add(poe);
        }

        var label = new TextBlock
        {
            Text = port.Number.ToString(CultureInfo.InvariantCulture),
            FontFamily = palette.MonoFont,
            FontSize = 8,
            Height = LabelHeight,
            LineHeight = LabelHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
        };

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            UseLayoutRounding = true,
        };
        if (labelAbove)
        {
            stack.Children.Add(label);
            stack.Children.Add(body);
        }
        else
        {
            stack.Children.Add(body);
            stack.Children.Add(label);
        }

        var root = new Border
        {
            Width = footprint.Width,
            Height = footprint.Height,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            UseLayoutRounding = true,
            Child = stack,
            Tag = port.Id,
        };

        var parts = new PortVisualParts(root, outline, innerCage, led, poe, label, port.Medium, palette);
        PartsTable.AddOrUpdate(root, parts);
        PortVisualState.Apply(root, port.State, highlighted: false, palette);
        return root;
    }

    /// <summary>Tamaño total (cuerpo + número + borde de resaltado) del visual de un puerto.</summary>
    public static Size GetFootprint(PortMedium medium)
    {
        var isRj45 = medium == PortMedium.Rj45;
        var bodyWidth = isRj45 ? Rj45Width : SfpWidth;
        var bodyHeight = isRj45 ? Rj45Height : SfpHeight;
        return new Size(bodyWidth + (2 * ChromeInset), bodyHeight + LabelHeight + (2 * ChromeInset));
    }

    /// <summary>Devuelve el <see cref="PortId"/> guardado en el <c>Tag</c> del visual, si lo hay.</summary>
    public static bool TryGetPortId(FrameworkElement visual, out PortId id)
    {
        if (visual?.Tag is PortId portId)
        {
            id = portId;
            return true;
        }

        id = default;
        return false;
    }

    internal static bool TryGetParts(FrameworkElement visual, out PortVisualParts parts)
    {
        if (PartsTable.TryGetValue(visual, out var found))
        {
            parts = found;
            return true;
        }

        parts = null!;
        return false;
    }

    private static PathGeometry CreateRj45Silhouette(bool notchAtTop)
    {
        // Coordenadas a medio píxel para un trazo de 1 px nítido. Cuerpo 22×18: boca ancha de
        // 22×15 y pestaña del clip de 10×3 centrada en el borde superior o inferior.
        double Y(double y) => notchAtTop ? Rj45Height - y : y;

        Point[] points =
        [
            new(0.5, Y(0.5)),
            new(21.5, Y(0.5)),
            new(21.5, Y(14.5)),
            new(16.5, Y(14.5)),
            new(16.5, Y(17.5)),
            new(5.5, Y(17.5)),
            new(5.5, Y(14.5)),
            new(0.5, Y(14.5)),
        ];

        var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
        for (var i = 1; i < points.Length; i++)
        {
            figure.Segments.Add(new LineSegment { Point = points[i] });
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}
