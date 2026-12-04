using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Search;
using RackPulse.Core.CommandPalette;

namespace RackPulse.App.ViewModels.Search;

/// <summary>
/// Fila del desplegable de la búsqueda global <c>Ctrl+K</c> (ORC-201). El desplegable es una lista plana:
/// encabezado de grupo, sus resultados, siguiente encabezado… Solo <see cref="GlobalSearchResultSuggestion"/> navega.
/// </summary>
public abstract class GlobalSearchSuggestion
{
    /// <summary>Indica si elegir la fila navega a algún sitio.</summary>
    public abstract bool IsNavigable { get; }

    /// <summary>Aplana los grupos del servicio en filas (encabezado + resultados por grupo).</summary>
    /// <param name="groups">Grupos devueltos por <see cref="IGlobalSearchService"/>.</param>
    /// <param name="query">Texto buscado (para el mensaje «sin resultados»).</param>
    /// <returns>Filas listas para <c>AutoSuggestBox.ItemsSource</c>.</returns>
    public static IReadOnlyList<GlobalSearchSuggestion> Flatten(IReadOnlyList<GlobalSearchGroupDto> groups, string query)
    {
        var rows = new List<GlobalSearchSuggestion>();
        foreach (var group in groups)
        {
            if (group.Items.Count == 0)
            {
                continue;
            }

            rows.Add(new GlobalSearchHeaderSuggestion(group.Header, group.Items.Count));
            foreach (var item in group.Items)
            {
                rows.Add(new GlobalSearchResultSuggestion(item));
            }
        }

        if (rows.Count == 0)
        {
            rows.Add(new GlobalSearchMessageSuggestion($"Sin resultados para «{query.Trim()}»"));
        }

        return rows;
    }

    /// <summary>
    /// P3 · ORC-226 — Búsqueda combinada: sección «Acciones» (si alguna casa) encima de los resultados de entidades.
    /// </summary>
    /// <param name="actions">Acciones de la paleta que casan.</param>
    /// <param name="groups">Grupos de la búsqueda global.</param>
    /// <param name="query">Texto buscado.</param>
    /// <returns>Filas.</returns>
    public static IReadOnlyList<GlobalSearchSuggestion> Combine(
        IReadOnlyList<CommandPaletteActionDto> actions,
        IReadOnlyList<GlobalSearchGroupDto> groups,
        string query)
    {
        var rows = new List<GlobalSearchSuggestion>();
        AppendActions(rows, actions);
        var entityRows = Flatten(groups, query);
        if (rows.Count > 0 && entityRows is [GlobalSearchMessageSuggestion])
        {
            return rows; // hay acciones: no se añade «sin resultados» debajo
        }

        rows.AddRange(entityRows);
        return rows;
    }

    /// <summary>Modo solo acciones (prefijo «&gt;»): encabezado + acciones, o un mensaje si no hay ninguna.</summary>
    /// <param name="actions">Acciones que casan.</param>
    /// <param name="term">Término sin el prefijo.</param>
    /// <returns>Filas.</returns>
    public static IReadOnlyList<GlobalSearchSuggestion> ActionsOnly(IReadOnlyList<CommandPaletteActionDto> actions, string term)
    {
        var rows = new List<GlobalSearchSuggestion>();
        AppendActions(rows, actions);
        if (rows.Count == 0)
        {
            rows.Add(new GlobalSearchMessageSuggestion(string.IsNullOrWhiteSpace(term)
                ? CommandPaletteStrings.NoActionsAvailable
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, CommandPaletteStrings.NoActionsFormat, term.Trim())));
        }

        return rows;
    }

    private static void AppendActions(List<GlobalSearchSuggestion> rows, IReadOnlyList<CommandPaletteActionDto> actions)
    {
        if (actions.Count == 0)
        {
            return;
        }

        rows.Add(new GlobalSearchHeaderSuggestion(CommandPaletteStrings.ActionsHeader, actions.Count));
        foreach (var action in actions)
        {
            rows.Add(new GlobalSearchActionSuggestion(action));
        }
    }
}

/// <summary>Encabezado de grupo («RACKS · 2»). No seleccionable a efectos de navegación.</summary>
public sealed class GlobalSearchHeaderSuggestion : GlobalSearchSuggestion
{
    /// <summary>Crea el encabezado.</summary>
    public GlobalSearchHeaderSuggestion(string header, int count)
    {
        Header = header.ToUpperInvariant();
        CountText = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>Texto del grupo en versalitas.</summary>
    public string Header { get; }

    /// <summary>Número de resultados del grupo.</summary>
    public string CountText { get; }

    /// <inheritdoc />
    public override bool IsNavigable => false;

    /// <inheritdoc />
    public override string ToString() => Header;
}

/// <summary>Mensaje informativo (sin resultados, búsqueda no disponible…). No navega.</summary>
public sealed class GlobalSearchMessageSuggestion : GlobalSearchSuggestion
{
    /// <summary>Crea el mensaje.</summary>
    public GlobalSearchMessageSuggestion(string message) => Message = message;

    /// <summary>Texto del mensaje.</summary>
    public string Message { get; }

    /// <inheritdoc />
    public override bool IsNavigable => false;

    /// <inheritdoc />
    public override string ToString() => Message;
}

/// <summary>Resultado navegable: icono por tipo, título, subtítulo y distintivo opcional.</summary>
public sealed class GlobalSearchResultSuggestion : GlobalSearchSuggestion
{
    /// <summary>Crea la fila a partir del DTO del servicio.</summary>
    public GlobalSearchResultSuggestion(GlobalSearchResultDto result)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
    }

    /// <summary>Resultado original (destino de navegación).</summary>
    public GlobalSearchResultDto Result { get; }

    /// <summary>Texto principal.</summary>
    public string Title => Result.Title;

    /// <summary>Texto secundario.</summary>
    public string Subtitle => Result.Subtitle;

    /// <summary>Distintivo (IP, VLAN, código…), o cadena vacía.</summary>
    public string Badge => Result.Badge ?? string.Empty;

    /// <summary>Visibilidad del subtítulo.</summary>
    public Visibility SubtitleVisibility => string.IsNullOrWhiteSpace(Result.Subtitle) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Visibilidad del distintivo.</summary>
    public Visibility BadgeVisibility => string.IsNullOrWhiteSpace(Result.Badge) ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public override bool IsNavigable => true;

    /// <summary>
    /// Geometría del icono del tipo (iconos <c>RpIcon*</c> de <c>Themes/Icons.xaml</c>). Una instancia nueva por
    /// llamada: cada <c>PathIcon</c> necesita la suya.
    /// </summary>
    public Geometry? CreateIconGeometry()
    {
        var key = Result.Category switch
        {
            GlobalSearchCategory.Rack => "RpIconRack",
            GlobalSearchCategory.Device => "RpIconSwitch",
            GlobalSearchCategory.Port => "RpIconPatchPanel",
            GlobalSearchCategory.Outlet => "RpIconWallOutlet",
            GlobalSearchCategory.Site => "RpIconPin", // ORC-236
            GlobalSearchCategory.Room => "RpIconDevices", // ORC-236
            GlobalSearchCategory.Network => "RpIconRouter", // ORC-259
            _ => "RpIconEndpointPc",
        };

        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is string data)
        {
            return XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry;
        }

        return null;
    }

    /// <inheritdoc />
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Result.Subtitle) ? $"{Result.CategoryLabel}: {Result.Title}" : $"{Result.CategoryLabel}: {Result.Title}, {Result.Subtitle}";
}

/// <summary>
/// P3 · ORC-226 — Acción ejecutable de la paleta: icono, título, sección/subtítulo y atajo. Elegirla ejecuta la acción
/// con <see cref="ICommandPaletteService"/> (no navega a ninguna entidad).
/// </summary>
public sealed class GlobalSearchActionSuggestion : GlobalSearchSuggestion
{
    private static readonly Dictionary<string, string> Glyphs = new(StringComparer.Ordinal)
    {
        ["Site"] = "\uE707",
        ["Floor"] = "\uE80F",
        ["Room"] = "\uE8A1",
        ["Network"] = "\uE839",
        ["Tag"] = "\uE8EC",
        ["Resources"] = "\uE8FD",
        ["Activity"] = "\uE81C",
        ["Library"] = "\uE8F1",
        ["Projects"] = "\uE8B7",
        ["User"] = "\uE716",
        ["Settings"] = "\uE713",
        ["Billing"] = "\uE8C7",
        ["Organization"] = "\uE821",
        ["Theme"] = "\uE793",
        ["ThemeDark"] = "\uE708",
        ["ThemeLight"] = "\uE706",
        ["Pdf"] = "\uEA90",
        ["Csv"] = "\uE9F9",
        ["Json"] = "\uE943",
        ["SignOut"] = "\uF3B1",
    };

    /// <summary>Crea la fila.</summary>
    /// <param name="action">Acción.</param>
    public GlobalSearchActionSuggestion(CommandPaletteActionDto action)
    {
        Action = action ?? throw new ArgumentNullException(nameof(action));
    }

    /// <summary>Acción original.</summary>
    public CommandPaletteActionDto Action { get; }

    /// <summary>Título.</summary>
    public string Title => Action.Title;

    /// <summary>Subtítulo: «Sección · subtítulo».</summary>
    public string Subtitle
    {
        get
        {
            var section = CommandPaletteStrings.SectionLabel(Action.Section);
            return string.IsNullOrWhiteSpace(Action.Subtitle) || string.Equals(Action.Subtitle, section, StringComparison.Ordinal)
                ? section
                : $"{section} · {Action.Subtitle}";
        }
    }

    /// <summary>Atajo, o cadena vacía.</summary>
    public string Shortcut => Action.Shortcut ?? string.Empty;

    /// <summary>Visibilidad del atajo.</summary>
    public Visibility ShortcutVisibility => string.IsNullOrWhiteSpace(Action.Shortcut) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Glifo de Segoe Fluent Icons (cuando el icono no es un <c>RpIcon*</c> de <c>Icons.xaml</c>).</summary>
    public string Glyph => Action.IconKey is { } key && Glyphs.TryGetValue(key, out var glyph) ? glyph : "\uE756";

    /// <summary>Indica si el icono es una geometría de <c>Icons.xaml</c>.</summary>
    public bool HasPathIcon => Action.IconKey is { } key && key.StartsWith("RpIcon", StringComparison.Ordinal)
        && Application.Current?.Resources.ContainsKey(key) == true;

    /// <summary>Visibilidad del <c>PathIcon</c>.</summary>
    public Visibility PathIconVisibility => HasPathIcon ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Visibilidad del glifo.</summary>
    public Visibility GlyphVisibility => HasPathIcon ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public override bool IsNavigable => false;

    /// <summary>Geometría del icono (nueva instancia por llamada), o nula.</summary>
    /// <returns>Geometría.</returns>
    public Geometry? CreateIconGeometry()
    {
        if (HasPathIcon && Application.Current.Resources.TryGetValue(Action.IconKey!, out var value) && value is string data)
        {
            return XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry;
        }

        return null;
    }

    /// <inheritdoc />
    public override string ToString() => $"{CommandPaletteStrings.ActionsHeader}: {Title}, {Subtitle}";
}
