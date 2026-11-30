using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Localization;

namespace RackPulse.Core.CommandPalette;

/// <summary>
/// Textos de la paleta Ctrl+K (P3 · ORC-226) reunidos en un único punto. P3 · ORC-222: cada texto existe en «es-ES» y
/// «en-US»; la App fija <see cref="Language"/> al cambiar de idioma (por defecto español, igual que antes).
/// </summary>
public static class CommandPaletteStrings
{
    private static volatile string _language = SupportedLanguages.Default;

    /// <summary>Idioma actual de los textos («es-ES»/«en-US»).</summary>
    public static string Language
    {
        get => _language;
        set => _language = SupportedLanguages.Normalize(value);
    }

    private static bool English => _language == SupportedLanguages.English;

    private static string L(string es, string en) => English ? en : es;

    /// <summary>Encabezado de la sección de acciones en el desplegable.</summary>
    public static string ActionsHeader => L("Acciones", "Actions");

    /// <summary>Sin acciones que casen con «&gt; término».</summary>
    public static string NoActionsFormat => L("Sin acciones para «{0}»", "No actions for \"{0}\"");

    /// <summary>Sin acciones disponibles con el prefijo solo.</summary>
    public static string NoActionsAvailable => L("No hay acciones disponibles", "No actions available");

    /// <summary>La acción no se pudo ejecutar.</summary>
    public static string ExecutionFailedFormat => L("No se pudo ejecutar «{0}»: {1}", "Could not run \"{0}\": {1}");

    /// <summary>Acción desconocida o ya no disponible.</summary>
    public static string ActionUnavailable => L("La acción ya no está disponible.", "The action is no longer available.");

    /// <summary>Permiso insuficiente.</summary>
    public static string PermissionDenied => L("No tienes permiso para esta acción.", "You are not allowed to run this action.");

    /// <summary>Prefijo «Ir a» de la navegación.</summary>
    public static string GoToFormat => L("Ir a {0}", "Go to {0}");

    /// <summary>Subtítulo genérico de la navegación.</summary>
    public static string NavigationSubtitle => L("Navegar al módulo", "Open the module");

    /// <summary>Tema: alternar.</summary>
    public static string ThemeToggle => L("Alternar tema oscuro / claro", "Toggle dark / light theme");

    /// <summary>Tema: oscuro.</summary>
    public static string ThemeDark => L("Activar tema oscuro", "Switch to dark theme");

    /// <summary>Tema: claro.</summary>
    public static string ThemeLight => L("Activar tema claro", "Switch to light theme");

    /// <summary>Tema en uso.</summary>
    public static string ThemeCurrent => L("Tema actual", "Current theme");

    /// <summary>Organización: cambiar.</summary>
    public static string OrganizationSwitchFormat => L("Cambiar a organización: {0}", "Switch to organization: {0}");

    /// <summary>Organización: gestionar.</summary>
    public static string OrganizationManage => L("Gestionar organizaciones", "Manage organizations");

    /// <summary>Organización por defecto.</summary>
    public static string OrganizationDefault => L("Organización por defecto", "Default organization");

    /// <summary>Sesión: cerrar.</summary>
    public static string SignOut => L("Cerrar sesión", "Sign out");

    /// <summary>Sesión: cambiar de usuario.</summary>
    public static string SwitchUser => L("Cambiar de usuario / iniciar sesión", "Switch user / sign in");

    /// <summary>Idioma: cambiar a otro idioma («Cambiar idioma a English»).</summary>
    public static string LanguageSwitchFormat => L("Cambiar idioma a {0}", "Change language to {0}");

    /// <summary>Texto en el idioma actual elegido entre dos variantes (para tablas de la App).</summary>
    /// <param name="es">Español.</param>
    /// <param name="en">Inglés.</param>
    /// <returns>Texto.</returns>
    public static string Pick(string es, string en) => L(es, en);

    /// <summary>Nombre visible de cada sección.</summary>
    /// <param name="section">Sección.</param>
    /// <returns>Texto.</returns>
    public static string SectionLabel(CommandPaletteSection section) => section switch
    {
        CommandPaletteSection.Navigation => L("Navegación", "Navigation"),
        CommandPaletteSection.Create => L("Crear", "Create"),
        CommandPaletteSection.Export => L("Exportar", "Export"),
        CommandPaletteSection.Appearance => L("Apariencia", "Appearance"),
        CommandPaletteSection.Organization => L("Organización", "Organization"),
        CommandPaletteSection.Session => L("Sesión", "Session"),
        _ => section.ToString(),
    };
}
