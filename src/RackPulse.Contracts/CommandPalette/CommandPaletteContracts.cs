namespace RackPulse.Contracts.CommandPalette;

// P3 · ORC-226 — Ctrl+K ejecutable. Coexiste con la búsqueda global actual (IGlobalSearchService, M4-02):
//  - Texto normal → búsqueda (como hoy) + sección «Acciones» con las acciones que casen.
//  - Prefijo «>» → solo acciones (CommandPaletteQuery.Parse).
// Las acciones las aportan proveedores ICommandPaletteActionProvider (App: navegación, tema, organización, altas,
// exportar, sesión). La ejecución real vive en la App (navegación/diálogos), así que la implementación de
// ICommandPaletteService está en RackPulse.App; aquí solo el contrato y la lógica pura de consulta/puntuación.

/// <summary>Sección de la paleta.</summary>
public enum CommandPaletteSection
{
    /// <summary>Ir a un módulo.</summary>
    Navigation,

    /// <summary>Altas rápidas (sitio, planta, rack, usuario…).</summary>
    Create,

    /// <summary>Exportar (PDF/CSV/JSON).</summary>
    Export,

    /// <summary>Apariencia (tema, idioma).</summary>
    Appearance,

    /// <summary>Cambiar de organización (ORC-229).</summary>
    Organization,

    /// <summary>Sesión (cambiar de usuario, cerrar sesión).</summary>
    Session
}

/// <summary>Acción de la paleta.</summary>
/// <param name="Id">Id estable («nav.racks», «theme.toggle», «org.switch:{guid}»…).</param>
/// <param name="Title">Título visible.</param>
/// <param name="Section">Sección.</param>
/// <param name="Subtitle">Subtítulo, o nulo.</param>
/// <param name="IconKey">Clave de icono de <c>Themes/Icons.xaml</c> (p. ej. «IconRack»), o nula.</param>
/// <param name="Keywords">Palabras clave extra para la búsqueda.</param>
/// <param name="Shortcut">Atajo visible («Ctrl+Shift+L»), o nulo.</param>
/// <param name="RequiredPermission">Permiso requerido (la UI oculta o deshabilita con <c>PermissionUiHelper</c>), o nulo.</param>
/// <param name="IsEnabled">Habilitada en el contexto actual.</param>
public sealed record CommandPaletteActionDto(
    string Id,
    string Title,
    CommandPaletteSection Section,
    string? Subtitle = null,
    string? IconKey = null,
    IReadOnlyList<string>? Keywords = null,
    string? Shortcut = null,
    Permission? RequiredPermission = null,
    bool IsEnabled = true);

/// <summary>Consulta analizada.</summary>
/// <param name="Term">Término sin el prefijo y recortado.</param>
/// <param name="ActionsOnly">Verdadero si empezaba por <see cref="CommandPaletteQuery.ActionPrefix"/>.</param>
public readonly record struct CommandPaletteParsedQuery(string Term, bool ActionsOnly);

/// <summary>Lógica pura de consulta de la paleta.</summary>
public static class CommandPaletteQuery
{
    /// <summary>Prefijo de modo acciones.</summary>
    public const char ActionPrefix = '>';

    /// <summary>Analiza el texto del cuadro Ctrl+K.</summary>
    /// <param name="input">Texto.</param>
    /// <returns>Consulta.</returns>
    public static CommandPaletteParsedQuery Parse(string? input)
    {
        var text = (input ?? string.Empty).TrimStart();
        return text.Length > 0 && text[0] == ActionPrefix
            ? new CommandPaletteParsedQuery(text[1..].Trim(), true)
            : new CommandPaletteParsedQuery(text.Trim(), false);
    }

    /// <summary>
    /// Puntuación de coincidencia (0 = no casa): título que empieza por el término (300) &gt; palabra del título que empieza
    /// (200) &gt; título que contiene (100) &gt; palabra clave/subtítulo que contiene (50). Sin distinguir mayúsculas ni
    /// diacríticos. Término vacío → 1 (todas casan).
    /// </summary>
    /// <param name="action">Acción.</param>
    /// <param name="term">Término.</param>
    /// <returns>Puntuación.</returns>
    public static int Score(CommandPaletteActionDto action, string? term)
    {
        ArgumentNullException.ThrowIfNull(action);
        var t = Fold(term);
        if (t.Length == 0) return 1;
        var title = Fold(action.Title);
        if (title.StartsWith(t, StringComparison.Ordinal)) return 300;
        if (title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.StartsWith(t, StringComparison.Ordinal))) return 200;
        if (title.Contains(t, StringComparison.Ordinal)) return 100;
        if (Fold(action.Subtitle).Contains(t, StringComparison.Ordinal)) return 50;
        return action.Keywords?.Any(k => Fold(k).Contains(t, StringComparison.Ordinal)) == true ? 50 : 0;
    }

    /// <summary>Filtra y ordena (puntuación desc., sección, título).</summary>
    /// <param name="actions">Acciones.</param>
    /// <param name="term">Término.</param>
    /// <param name="max">Máximo de resultados.</param>
    /// <returns>Acciones que casan.</returns>
    public static IReadOnlyList<CommandPaletteActionDto> Filter(IEnumerable<CommandPaletteActionDto> actions, string? term, int max = 20)
        => actions.Select(a => (a, s: Score(a, term))).Where(x => x.s > 0)
            .OrderByDescending(x => x.s).ThenBy(x => x.a.Section).ThenBy(x => x.a.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(Math.Max(0, max)).Select(x => x.a).ToList();

    private static string Fold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var d = value.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}

/// <summary>Proveedor extensible de acciones (cada módulo registra el suyo como singleton en DI).</summary>
public interface ICommandPaletteActionProvider
{
    /// <summary>Acciones disponibles ahora.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Acciones.</returns>
    Task<IReadOnlyList<CommandPaletteActionDto>> GetActionsAsync(CancellationToken ct = default);

    /// <summary>Indica si este proveedor ejecuta la acción.</summary>
    /// <param name="actionId">Id.</param>
    /// <returns>Verdadero si la reconoce.</returns>
    bool CanExecute(string actionId);

    /// <summary>Ejecuta la acción (en el hilo de UI).</summary>
    /// <param name="actionId">Id.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se ejecutó.</returns>
    Task<bool> ExecuteAsync(string actionId, CancellationToken ct = default);
}

/// <summary>Agregador de proveedores usado por el cuadro Ctrl+K de <c>ShellPage</c>.</summary>
public interface ICommandPaletteService
{
    /// <summary>Acciones que casan con el texto (ya analizado con <see cref="CommandPaletteQuery.Parse"/>).</summary>
    /// <param name="input">Texto del cuadro.</param>
    /// <param name="max">Máximo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Acciones.</returns>
    Task<IReadOnlyList<CommandPaletteActionDto>> QueryAsync(string? input, int max = 20, CancellationToken ct = default);

    /// <summary>Ejecuta una acción por id (delegando en el proveedor que la reconozca).</summary>
    /// <param name="actionId">Id.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si algún proveedor la ejecutó.</returns>
    Task<bool> ExecuteAsync(string actionId, CancellationToken ct = default);
}
