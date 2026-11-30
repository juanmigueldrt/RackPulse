using System.Globalization;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Validation;

namespace RackPulse.Core.Connections;

/// <summary>Tema para el que se calcula el estilo (mismos fondos que <c>Themes/UniFiTheme.xaml</c>).</summary>
public enum ConnectionVisualTheme
{
    /// <summary>Tema oscuro (fondo <c>#13151A</c>).</summary>
    Dark,

    /// <summary>Tema claro (fondo de superficie <c>#FFFFFF</c>).</summary>
    Light
}

/// <summary>Origen del color final de una conexión.</summary>
public enum ConnectionColorSource
{
    /// <summary>Color del propio cable (<c>ConnectionEntity.Color</c>) válido.</summary>
    Explicit,

    /// <summary>Sin color válido: color por defecto según el tipo de conexión.</summary>
    KindFallback,

    /// <summary>Sin color válido y estado Planificado/Avería: color por defecto según el estado.</summary>
    StatusFallback
}

/// <summary>Estilo visual resuelto de una conexión, independiente de WinUI.</summary>
/// <param name="IsDashed">Trazo discontinuo (cableado estructurado) o continuo (latiguillo / conexión de usuario).</param>
/// <param name="DashArray">Patrón de discontinuidad en unidades de grosor (vacío si es continuo).</param>
/// <param name="StrokeColor">Color final normalizado <c>#AARRGGBB</c> (mayúsculas).</param>
/// <param name="ColorSource">De dónde sale el color.</param>
/// <param name="ContrastRatio">Contraste WCAG del color final contra el fondo del tema.</param>
/// <param name="ContrastAdjusted">El color se aclaró/oscureció para alcanzar <see cref="ConnectionVisualHelper.MinContrastRatio"/>.</param>
/// <param name="IsPlanned">Conexión planificada (la UI puede bajar la opacidad).</param>
/// <param name="IsFaulty">Conexión con avería (la UI puede añadir un marcador).</param>
public sealed record ConnectionVisualStyle(
    bool IsDashed,
    IReadOnlyList<double> DashArray,
    string StrokeColor,
    ConnectionColorSource ColorSource,
    double ContrastRatio,
    bool ContrastAdjusted,
    bool IsPlanned,
    bool IsFaulty);

/// <summary>
/// Reglas puras de estilo y color de conexiones (P2 · ORC-218):
/// <list type="bullet">
/// <item><see cref="TopologyConnectionKind.StructuredCabling"/> → discontinuo; <see cref="TopologyConnectionKind.PatchCable"/> y
/// <see cref="TopologyConnectionKind.UserDrop"/> (latiguillos) → continuo.</item>
/// <item><c>Color</c> admite <c>#RRGGBB</c>, <c>#AARRGGBB</c> y los nombres que ofrece hoy <c>PortWiringDialog</c>
/// («Azul», «Amarillo», «Verde», «Rojo», «Naranja», «Gris», «Blanco», «Negro» y equivalentes en inglés).</item>
/// <item>Sin color válido se usa un fallback por estado (Avería/Planificado) o por tipo, con los tokens del tema.</item>
/// <item>El color final se ajusta hasta contraste ≥ 3:1 (WCAG 1.4.11, objetos gráficos) con el fondo del tema.</item>
/// </list>
/// </summary>
public static class ConnectionVisualHelper
{
    /// <summary>Contraste mínimo exigido contra el fondo (WCAG 2.1 · 1.4.11).</summary>
    public const double MinContrastRatio = 3.0;

    /// <summary>Patrón discontinuo del cableado estructurado (mismo que el trazo en vivo de <c>CableRoutingLayer</c>).</summary>
    public static IReadOnlyList<double> StructuredDashArray { get; } = new[] { 4d, 2d };

    private static readonly IReadOnlyDictionary<string, string> NamedColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["azul"] = "#FF1E6FD9", ["blue"] = "#FF1E6FD9",
        ["amarillo"] = "#FFF5C518", ["yellow"] = "#FFF5C518",
        ["verde"] = "#FF22A447", ["green"] = "#FF22A447",
        ["rojo"] = "#FFE03131", ["red"] = "#FFE03131",
        ["naranja"] = "#FFF08C00", ["orange"] = "#FFF08C00",
        ["gris"] = "#FF868E96", ["gray"] = "#FF868E96", ["grey"] = "#FF868E96",
        ["blanco"] = "#FFFFFFFF", ["white"] = "#FFFFFFFF",
        ["negro"] = "#FF000000", ["black"] = "#FF000000",
        ["morado"] = "#FF8E44AD", ["violeta"] = "#FF8E44AD", ["purple"] = "#FF8E44AD",
        ["rosa"] = "#FFE64980", ["pink"] = "#FFE64980",
    };

    /// <summary>Indica si la conexión es cableado estructurado (trazo discontinuo).</summary>
    /// <param name="kind">Tipo de conexión.</param>
    /// <returns>Verdadero para cableado estructurado.</returns>
    public static bool IsStructuredCabling(TopologyConnectionKind kind) => kind == TopologyConnectionKind.StructuredCabling;

    /// <summary>Indica si la conexión es un latiguillo (puerto ↔ puerto o roseta → equipo final).</summary>
    /// <param name="kind">Tipo de conexión.</param>
    /// <returns>Verdadero para latiguillos.</returns>
    public static bool IsPatchCord(TopologyConnectionKind kind) => kind is TopologyConnectionKind.PatchCable or TopologyConnectionKind.UserDrop;

    /// <summary>Trazo discontinuo para el tipo dado.</summary>
    /// <param name="kind">Tipo de conexión.</param>
    /// <returns>Verdadero si se dibuja discontinuo.</returns>
    public static bool IsDashed(TopologyConnectionKind kind) => IsStructuredCabling(kind);

    /// <summary>Normaliza un color de cable a <c>#AARRGGBB</c> en mayúsculas.</summary>
    /// <param name="value">Valor almacenado (<c>#RRGGBB</c>, <c>#AARRGGBB</c> o nombre conocido).</param>
    /// <param name="normalized">Color normalizado, o nulo.</param>
    /// <returns>Verdadero si el valor es un color válido.</returns>
    public static bool TryNormalizeColor(string? value, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (NamedColors.TryGetValue(text, out var named))
        {
            normalized = named;
            return true;
        }
        if (text[0] != '#') return false;
        var hex = text.AsSpan(1);
        if (hex.Length is not (6 or 8)) return false;
        foreach (var c in hex)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }
        normalized = "#" + (hex.Length == 6 ? "FF" : string.Empty) + hex.ToString().ToUpperInvariant();
        return true;
    }

    /// <summary>Descompone un color normalizado o de entrada en ARGB.</summary>
    /// <param name="value">Color (cualquier forma aceptada por <see cref="TryNormalizeColor"/>).</param>
    /// <param name="a">Alfa.</param>
    /// <param name="r">Rojo.</param>
    /// <param name="g">Verde.</param>
    /// <param name="b">Azul.</param>
    /// <returns>Verdadero si el color es válido.</returns>
    public static bool TryParseArgb(string? value, out byte a, out byte r, out byte g, out byte b)
    {
        a = r = g = b = 0;
        if (!TryNormalizeColor(value, out var n) || n is null) return false;
        var argb = uint.Parse(n.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        a = (byte)(argb >> 24);
        r = (byte)(argb >> 16);
        g = (byte)(argb >> 8);
        b = (byte)argb;
        return true;
    }

    /// <summary>Color por defecto (sin ajuste de contraste) para un tipo y estado en un tema.</summary>
    /// <param name="kind">Tipo de conexión.</param>
    /// <param name="status">Estado.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Color <c>#AARRGGBB</c> y su origen.</returns>
    public static (string Color, ConnectionColorSource Source) FallbackColor(TopologyConnectionKind kind, CableStatus status, ConnectionVisualTheme theme)
    {
        var dark = theme == ConnectionVisualTheme.Dark;
        return status switch
        {
            CableStatus.Faulty => (dark ? "#FFFF5C5C" : "#FFD93636", ConnectionColorSource.StatusFallback),     // RpLinkDown
            CableStatus.Planned => (dark ? "#FF5C6470" : "#FFA0A7B2", ConnectionColorSource.StatusFallback),    // RpPortFree
            _ => kind switch
            {
                TopologyConnectionKind.StructuredCabling => (dark ? "#FF9AA2AF" : "#FF5C6470", ConnectionColorSource.KindFallback), // RpTextSecondary
                TopologyConnectionKind.UserDrop => (dark ? "#FF00C853" : "#FF00A846", ConnectionColorSource.KindFallback),          // RpLinkUp
                _ => ("#FF006FFF", ConnectionColorSource.KindFallback),                                                              // RpAccent
            },
        };
    }

    /// <summary>Resuelve el estilo visual de una conexión.</summary>
    /// <param name="kind">Tipo de conexión.</param>
    /// <param name="color">Color almacenado, o nulo.</param>
    /// <param name="status">Estado.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Estilo resuelto.</returns>
    public static ConnectionVisualStyle Resolve(TopologyConnectionKind kind, string? color, CableStatus status, ConnectionVisualTheme theme)
    {
        string baseColor;
        ConnectionColorSource source;
        if (TryNormalizeColor(color, out var normalized) && normalized is not null)
        {
            baseColor = normalized;
            source = ConnectionColorSource.Explicit;
        }
        else
        {
            (baseColor, source) = FallbackColor(kind, status, theme);
        }

        var (finalColor, ratio, adjusted) = EnsureContrast(baseColor, theme);
        var dashed = IsDashed(kind);
        return new ConnectionVisualStyle(
            dashed,
            dashed ? StructuredDashArray : Array.Empty<double>(),
            finalColor,
            source,
            ratio,
            adjusted,
            status == CableStatus.Planned,
            status == CableStatus.Faulty);
    }

    /// <summary>Resuelve el estilo visual de una conexión persistida.</summary>
    /// <param name="connection">Conexión.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Estilo resuelto.</returns>
    public static ConnectionVisualStyle Resolve(ConnectionDto connection, ConnectionVisualTheme theme)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Resolve(connection.Kind, connection.Color, connection.Status, theme);
    }

    /// <summary>Resuelve el estilo visual de un cable ya proyectado para la UI (rack, traza o plano).</summary>
    /// <param name="cable">Datos visuales del cable.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Estilo resuelto.</returns>
    public static ConnectionVisualStyle Resolve(RackPulse.Contracts.Dtos.CableVisualDto cable, ConnectionVisualTheme theme)
    {
        ArgumentNullException.ThrowIfNull(cable);
        return Resolve(cable.Kind, cable.Color, cable.Status, theme);
    }

    /// <summary>Etiqueta corta del estilo de línea («Latiguillo · continuo» / «Estructurado · discontinuo»).</summary>
    /// <param name="kind">Tipo de conexión.</param>
    /// <returns>Etiqueta legible.</returns>
    public static string KindLabel(TopologyConnectionKind kind) => kind switch
    {
        TopologyConnectionKind.StructuredCabling => "Estructurado",
        TopologyConnectionKind.UserDrop => "Latiguillo usuario",
        _ => "Latiguillo",
    };

    /// <summary>Contraste WCAG de un color (compuesto sobre el fondo si es translúcido) contra el fondo del tema.</summary>
    /// <param name="color">Color válido.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Relación de contraste (1–21).</returns>
    public static double ContrastAgainstBackground(string color, ConnectionVisualTheme theme)
    {
        if (!TryParseArgb(color, out var a, out var r, out var g, out var b)) throw new ArgumentException("Color no válido.", nameof(color));
        var (br, bg, bb) = Background(theme);
        var (cr, cg, cb) = Composite(a, r, g, b, br, bg, bb);
        return ContrastRatio(Luminance(cr, cg, cb), Luminance(br, bg, bb));
    }

    private static (string Color, double Ratio, bool Adjusted) EnsureContrast(string color, ConnectionVisualTheme theme)
    {
        TryParseArgb(color, out var a, out var r, out var g, out var b);
        var (br, bg, bb) = Background(theme);
        var ratio = RatioOf(a, r, g, b, br, bg, bb);
        if (ratio >= MinContrastRatio) return (Format(a, r, g, b), ratio, false);

        // Oscuro: mezclar hacia blanco; claro: hacia negro. Si con alfa bajo no basta, se fuerza opaco.
        var target = theme == ConnectionVisualTheme.Dark ? (byte)255 : (byte)0;
        foreach (var alpha in a == 255 ? new[] { a } : new[] { a, (byte)255 })
        {
            for (var step = 1; step <= 20; step++)
            {
                var t = step / 20d;
                var nr = Mix(r, target, t);
                var ng = Mix(g, target, t);
                var nb = Mix(b, target, t);
                ratio = RatioOf(alpha, nr, ng, nb, br, bg, bb);
                if (ratio >= MinContrastRatio) return (Format(alpha, nr, ng, nb), ratio, true);
            }
        }
        // Inalcanzable con fondos actuales (blanco/negro puro siempre superan 3:1), pero devolvemos el extremo.
        return (Format(255, target, target, target), RatioOf(255, target, target, target, br, bg, bb), true);
    }

    private static (byte R, byte G, byte B) Background(ConnectionVisualTheme theme)
        => theme == ConnectionVisualTheme.Dark ? ((byte)0x13, (byte)0x15, (byte)0x1A) : ((byte)0xFF, (byte)0xFF, (byte)0xFF);

    private static double RatioOf(byte a, byte r, byte g, byte b, byte br, byte bg, byte bb)
    {
        var (cr, cg, cb) = Composite(a, r, g, b, br, bg, bb);
        return ContrastRatio(Luminance(cr, cg, cb), Luminance(br, bg, bb));
    }

    private static (double R, double G, double B) Composite(byte a, byte r, byte g, byte b, byte br, byte bg, byte bb)
    {
        var alpha = a / 255d;
        return (r * alpha + br * (1 - alpha), g * alpha + bg * (1 - alpha), b * alpha + bb * (1 - alpha));
    }

    private static double Luminance(double r, double g, double b) => 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);

    private static double Channel(double value)
    {
        var c = value / 255d;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static double ContrastRatio(double l1, double l2)
    {
        var (hi, lo) = l1 >= l2 ? (l1, l2) : (l2, l1);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static byte Mix(byte from, byte to, double t) => (byte)Math.Round(from + (to - from) * t);

    private static string Format(byte a, byte r, byte g, byte b) => string.Create(CultureInfo.InvariantCulture, $"#{a:X2}{r:X2}{g:X2}{b:X2}");
}
