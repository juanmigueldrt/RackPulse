using RackPulse.Contracts.CommandPalette;

namespace RackPulse.Core.CommandPalette;

/// <summary>
/// Textos de la paleta Ctrl+K (P3 · ORC-226) reunidos en un único punto para que ORC-222 (i18n) los sustituya por
/// recursos localizados sin tocar la lógica de los proveedores.
/// </summary>
public static class CommandPaletteStrings
{
    /// <summary>Encabezado de la sección de acciones en el desplegable.</summary>
    public const string ActionsHeader = "Acciones";

    /// <summary>Sin acciones que casen con «&gt; término».</summary>
    public const string NoActionsFormat = "Sin acciones para «{0}»";

    /// <summary>Sin acciones disponibles con el prefijo solo.</summary>
    public const string NoActionsAvailable = "No hay acciones disponibles";

    /// <summary>La acción no se pudo ejecutar.</summary>
    public const string ExecutionFailedFormat = "No se pudo ejecutar «{0}»: {1}";

    /// <summary>Acción desconocida o ya no disponible.</summary>
    public const string ActionUnavailable = "La acción ya no está disponible.";

    /// <summary>Permiso insuficiente.</summary>
    public const string PermissionDenied = "No tienes permiso para esta acción.";

    /// <summary>Prefijo «Ir a» de la navegación.</summary>
    public const string GoToFormat = "Ir a {0}";

    /// <summary>Subtítulo genérico de la navegación.</summary>
    public const string NavigationSubtitle = "Navegar al módulo";

    /// <summary>Tema: alternar.</summary>
    public const string ThemeToggle = "Alternar tema oscuro / claro";

    /// <summary>Tema: oscuro.</summary>
    public const string ThemeDark = "Activar tema oscuro";

    /// <summary>Tema: claro.</summary>
    public const string ThemeLight = "Activar tema claro";

    /// <summary>Tema en uso.</summary>
    public const string ThemeCurrent = "Tema actual";

    /// <summary>Organización: cambiar.</summary>
    public const string OrganizationSwitchFormat = "Cambiar a organización: {0}";

    /// <summary>Organización: gestionar.</summary>
    public const string OrganizationManage = "Gestionar organizaciones";

    /// <summary>Organización por defecto.</summary>
    public const string OrganizationDefault = "Organización por defecto";

    /// <summary>Sesión: cerrar.</summary>
    public const string SignOut = "Cerrar sesión";

    /// <summary>Sesión: cambiar de usuario.</summary>
    public const string SwitchUser = "Cambiar de usuario / iniciar sesión";

    /// <summary>Nombre visible de cada sección.</summary>
    /// <param name="section">Sección.</param>
    /// <returns>Texto.</returns>
    public static string SectionLabel(CommandPaletteSection section) => section switch
    {
        CommandPaletteSection.Navigation => "Navegación",
        CommandPaletteSection.Create => "Crear",
        CommandPaletteSection.Export => "Exportar",
        CommandPaletteSection.Appearance => "Apariencia",
        CommandPaletteSection.Organization => "Organización",
        CommandPaletteSection.Session => "Sesión",
        _ => section.ToString(),
    };
}
