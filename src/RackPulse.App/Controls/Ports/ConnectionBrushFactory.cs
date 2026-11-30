using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;
using Windows.UI;

namespace RackPulse.App.Controls.Ports;

/// <summary>
/// Estilo WinUI de una conexión ya resuelto (P2 · ORC-218): pincel del color final (con contraste ≥ 3:1 contra el
/// fondo del tema), patrón discontinuo para cableado estructurado (nulo = trazo continuo de latiguillo) y opacidad
/// sugerida (planificado = atenuado). Las instancias son compartidas: no se deben modificar.
/// </summary>
public sealed class ConnectionBrushStyle
{
    internal ConnectionBrushStyle(ConnectionVisualStyle style, Color color, SolidColorBrush brush, DoubleCollection? dashArray)
    {
        Style = style;
        Color = color;
        Brush = brush;
        DashArray = dashArray;
    }

    /// <summary>Estilo puro devuelto por <see cref="ConnectionVisualHelper.Resolve(TopologyConnectionKind, string?, CableStatus, ConnectionVisualTheme)"/>.</summary>
    public ConnectionVisualStyle Style { get; }

    /// <summary>Color final.</summary>
    public Color Color { get; }

    /// <summary>Pincel cacheado del color final.</summary>
    public SolidColorBrush Brush { get; }

    /// <summary>
    /// Patrón para <c>Shape.StrokeDashArray</c> (en unidades de grosor), o nulo si el trazo es continuo.
    /// Es una instancia compartida: un <see cref="DoubleCollection"/> solo puede asignarse a una forma, así que
    /// para varias formas se usa <see cref="ConnectionBrushFactory.CreateDashArray"/>.
    /// </summary>
    public DoubleCollection? DashArray { get; }

    /// <summary>Trazo discontinuo (cableado estructurado).</summary>
    public bool IsDashed => Style.IsDashed;

    /// <summary>Opacidad sugerida: 0,55 si está planificado, 1 en otro caso.</summary>
    public double Opacity => Style.IsPlanned ? 0.55 : 1.0;
}

/// <summary>
/// Conversor de <see cref="ConnectionVisualHelper"/> a pinceles WinUI 3 (P2 · ORC-218), cacheado por
/// (tema, tipo, color normalizado, estado): en hover/render solo hay búsquedas en diccionario, sin
/// reservar memoria una vez visto cada estilo. Se usa en el plano (<c>CableRoutingLayer</c>), en
/// <c>PortTraceTooltip</c> y en los chasis del rack. Solo se usa desde el hilo de interfaz.
/// </summary>
public static class ConnectionBrushFactory
{
    private const int MaxCachedStyles = 512;

    private static readonly Dictionary<StyleKey, ConnectionBrushStyle> Cache = new();

    /// <summary>Tema de conexión para un <see cref="ElementTheme"/> (Default se resuelve con el tema de la aplicación).</summary>
    /// <param name="theme">Tema del elemento (<see cref="FrameworkElement.ActualTheme"/> o <c>IThemeService.CurrentTheme</c>).</param>
    /// <returns>Tema para <see cref="ConnectionVisualHelper"/>.</returns>
    public static ConnectionVisualTheme ThemeOf(ElementTheme theme)
    {
        if (theme == ElementTheme.Default)
        {
            return Application.Current?.RequestedTheme == ApplicationTheme.Light ? ConnectionVisualTheme.Light : ConnectionVisualTheme.Dark;
        }

        return theme == ElementTheme.Light ? ConnectionVisualTheme.Light : ConnectionVisualTheme.Dark;
    }

    /// <summary>Tema de conexión efectivo de un elemento.</summary>
    /// <param name="scope">Elemento (se usa su <see cref="FrameworkElement.ActualTheme"/>).</param>
    /// <returns>Tema para <see cref="ConnectionVisualHelper"/>.</returns>
    public static ConnectionVisualTheme ThemeOf(FrameworkElement scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return ThemeOf(scope.ActualTheme);
    }

    /// <summary>Estilo cacheado de un cable proyectado para la UI.</summary>
    /// <param name="cable">Cable.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Estilo WinUI.</returns>
    public static ConnectionBrushStyle Get(CableVisualDto cable, ConnectionVisualTheme theme)
    {
        ArgumentNullException.ThrowIfNull(cable);
        return Get(cable.Kind, cable.Color, cable.Status, theme);
    }

    /// <summary>Estilo cacheado de una conexión.</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="color">Color guardado (nombre, <c>#RRGGBB</c>, <c>#AARRGGBB</c>) o nulo.</param>
    /// <param name="status">Estado.</param>
    /// <param name="theme">Tema.</param>
    /// <returns>Estilo WinUI.</returns>
    public static ConnectionBrushStyle Get(TopologyConnectionKind kind, string? color, CableStatus status, ConnectionVisualTheme theme)
    {
        // El color se usa tal cual en la clave (sin normalizar) para no reservar memoria en el camino caliente.
        var key = new StyleKey(theme, kind, color ?? string.Empty, status);
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (Cache.Count >= MaxCachedStyles)
        {
            Cache.Clear();
        }

        var style = ConnectionVisualHelper.Resolve(kind, color, status, theme);
        ConnectionVisualHelper.TryParseArgb(style.StrokeColor, out var a, out var r, out var g, out var b);
        var winColor = Color.FromArgb(a, r, g, b);
        var created = new ConnectionBrushStyle(style, winColor, new SolidColorBrush(winColor), style.IsDashed ? CreateDashArray(style) : null);
        Cache[key] = created;
        return created;
    }

    /// <summary>Crea un patrón discontinuo nuevo para una forma (nulo si el estilo es continuo).</summary>
    /// <param name="style">Estilo resuelto.</param>
    /// <returns>Patrón nuevo o nulo.</returns>
    public static DoubleCollection? CreateDashArray(ConnectionVisualStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (!style.IsDashed)
        {
            return null;
        }

        var dashes = new DoubleCollection();
        foreach (var d in style.DashArray)
        {
            dashes.Add(d);
        }

        return dashes;
    }

    private readonly record struct StyleKey(ConnectionVisualTheme Theme, TopologyConnectionKind Kind, string Color, CableStatus Status);
}
