using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Core.CommandPalette;

namespace RackPulse.App.Services.CommandPalette;

// P3 · ORC-226 — Proveedores de la App. La lógica (filtrado, permisos, ejecución segura) es la de RackPulse.Core
// (CommandPaletteService y proveedores con delegados, probados en P3CommandPaletteTests); aquí solo se conectan los
// delegados a la navegación, el tema, la sesión y los flujos reales de cada página (CommandPaletteIntent).
// Todos los textos salen de CommandPaletteStrings o de esta tabla para que ORC-222 los localice en un único sitio.

/// <summary>Altas rápidas: abren el diálogo real de la página correspondiente.</summary>
public sealed class CreateActionProvider : StaticCommandPaletteProvider
{
    /// <summary>Crea el proveedor.</summary>
    /// <param name="navigation">Navegación.</param>
    public CreateActionProvider(INavigationService navigation)
        : base("create.", Build(navigation))
    {
    }

    private static IEnumerable<CommandPaletteCommand> Build(INavigationService navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var section = CommandPaletteStrings.SectionLabel(CommandPaletteSection.Create);
        CommandPaletteCommand Route(string id, string title, string page, string icon, Permission permission, params string[] keywords)
            => CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(id, title, CommandPaletteSection.Create, section, icon, ["nuevo", "nueva", "crear", "alta", .. keywords], RequiredPermission: permission),
                () => navigation.NavigateTo(page, new CommandPaletteIntent(id)));

        yield return Route(CommandPaletteActionIds.CreateSite, "Nuevo local / sitio", PageKeys.Resources, "Site", Permission.EditRacks, "local", "sitio", "site");
        yield return Route(CommandPaletteActionIds.CreateFloor, "Nueva planta", PageKeys.Resources, "Floor", Permission.EditRacks, "planta", "piso", "floor");
        yield return Route(CommandPaletteActionIds.CreateRoom, "Nueva sala", PageKeys.Resources, "Room", Permission.EditRacks, "sala", "habitacion", "room");
        yield return Route(CommandPaletteActionIds.CreateRack, "Nuevo rack", PageKeys.Racks, "RpIconRack", Permission.EditRacks, "rack", "armario");
        yield return Route(CommandPaletteActionIds.CreateDevice, "Nuevo dispositivo", PageKeys.Resources, "RpIconSwitch", Permission.EditRacks, "dispositivo", "equipo", "device");
        yield return Route(CommandPaletteActionIds.InviteUser, "Invitar usuario", PageKeys.Users, "User", Permission.ManageUsers, "usuario", "invitacion", "invite");
        yield return Route(CommandPaletteActionIds.CreateOrganization, "Nueva organización", PageKeys.Organizations, "Organization", Permission.ManageUsers, "organizacion", "org", "tenant");
    }
}

/// <summary>Exportaciones: abren el flujo real (selector de archivo incluido) de Recursos o Configuración.</summary>
public sealed class ExportActionProvider : StaticCommandPaletteProvider
{
    /// <summary>Crea el proveedor.</summary>
    /// <param name="navigation">Navegación.</param>
    public ExportActionProvider(INavigationService navigation)
        : base("export.", Build(navigation))
    {
    }

    private static IEnumerable<CommandPaletteCommand> Build(INavigationService navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        CommandPaletteCommand Route(string id, string title, string subtitle, string page, string icon, params string[] keywords)
            => CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(id, title, CommandPaletteSection.Export, subtitle, icon, ["exportar", "export", "descargar", .. keywords], RequiredPermission: Permission.ImportExport),
                () => navigation.NavigateTo(page, new CommandPaletteIntent(id)));

        yield return Route(CommandPaletteActionIds.ExportPdf, "Exportar informe PDF", "Inventario de recursos", PageKeys.Resources, "Pdf", "pdf", "informe", "report");
        yield return Route(CommandPaletteActionIds.ExportCsv, "Exportar CSV", "Inventario de recursos", PageKeys.Resources, "Csv", "csv", "excel", "inventario");
        yield return Route(CommandPaletteActionIds.ExportJson, "Exportar backup JSON", "Copia completa del espacio de trabajo", PageKeys.Settings, "Json", "json", "backup", "copia");
    }
}

/// <summary>Registro en DI de la paleta y de todos sus proveedores.</summary>
public static class CommandPaletteRegistration
{
    /// <summary>Módulos navegables desde la paleta (mismas secciones que el menú lateral de <c>ShellPage</c>).</summary>
    public static IReadOnlyList<CommandPaletteNavigationTarget> NavigationTargets { get; } =
    [
        new(PageKeys.Sites, "Locales y planos", "Site", ["dashboard", "sitios", "mapa", "planos", "locales"]),
        new(PageKeys.Racks, "Racks", "RpIconRack", ["armarios"]),
        new(PageKeys.Outlets, "Rosetas", "RpIconWallOutlet", ["tomas", "outlets"]),
        new(PageKeys.Endpoints, "Equipos finales", "RpIconEndpointPc", ["endpoints", "pc"]),
        new(PageKeys.Networks, "Redes LAN / VLAN", "Network", ["redes", "vlan", "lan"]),
        new(PageKeys.Wlan, "WLAN (Wi-Fi)", "RpIconEndpointAp", ["wifi", "ssid", "redes"]),
        new(PageKeys.PortAssignment, "Asignación de puertos", "RpIconPatchPanel", ["puertos", "ports", "redes"]),
        new(PageKeys.Resources, "Recursos", "Resources", ["inventario", "tabla"]),
        new(PageKeys.Activity, "Actividad / Logs", "Activity", ["logs", "historial", "auditoria"]),
        new(PageKeys.Library, "Librería de dispositivos", "Library", ["plantillas", "catalogo", "libreria"]),
        new(PageKeys.Projects, "Proyectos", "Projects", ["obras"]),
        new(PageKeys.Users, "Usuarios y permisos", "User", ["roles", "permisos", "usuarios"]),
        new(PageKeys.Settings, "Configuración", "Settings", ["ajustes", "settings", "preferencias"]),
        new(PageKeys.Billing, "Pagos y suscripciones", "Billing", ["facturacion", "plan"], Permission.ManageBilling),
        new(PageKeys.Organizations, "Organizaciones", "Organization", ["tenants", "empresas"]),
    ];

    /// <summary>Registra <see cref="ICommandPaletteService"/> y los proveedores de navegación, tema, organización, altas, exportación y sesión.</summary>
    /// <param name="services">Contenedor.</param>
    /// <returns>El mismo contenedor.</returns>
    public static IServiceCollection AddCommandPalette(this IServiceCollection services)
    {
        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
        {
            var navigation = sp.GetRequiredService<INavigationService>();
            return new NavigationActionProvider(NavigationTargets, key => key == navigation.CurrentPageKey || navigation.NavigateTo(key));
        });

        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
        {
            var theme = sp.GetRequiredService<IThemeService>();
            return new AppearanceActionProvider(
                () => theme.CurrentTheme == ElementTheme.Dark,
                dark => theme.SetTheme(dark ? ElementTheme.Dark : ElementTheme.Light));
        });

        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
        {
            var navigation = sp.GetRequiredService<INavigationService>();
            var organizations = sp.GetService<IOrganizationService>();
            var active = sp.GetService<IActiveOrganizationContext>();
            return organizations is null || active is null
                ? new StaticCommandPaletteProvider("org.", Array.Empty<CommandPaletteCommand>())
                : new OrganizationActionProvider(organizations, active, () => navigation.NavigateTo(PageKeys.Organizations));
        });

        services.AddSingleton<ICommandPaletteActionProvider>(sp => new CreateActionProvider(sp.GetRequiredService<INavigationService>()));
        services.AddSingleton<ICommandPaletteActionProvider>(sp => new ExportActionProvider(sp.GetRequiredService<INavigationService>()));

        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
        {
            var session = sp.GetService<ICurrentUserService>();
            return session is null
                ? new StaticCommandPaletteProvider("session.", Array.Empty<CommandPaletteCommand>())
                : new SessionActionProvider(session, afterSignOut: null, switchUser: _ => OpenLoginAsync());
        });

        services.AddSingleton(sp => new CommandPaletteService(
            sp.GetServices<ICommandPaletteActionProvider>(),
            sp.GetService<IPermissionService>()));
        services.AddSingleton<ICommandPaletteService>(sp => sp.GetRequiredService<CommandPaletteService>());
        return services;
    }

    /// <summary>Abre el diálogo real de inicio de sesión / cambio de usuario sobre la ventana principal.</summary>
    private static async Task OpenLoginAsync()
    {
        if (App.MainWindow?.Content is FrameworkElement owner)
        {
            await LoginDialog.ShowForAsync(owner);
        }
    }
}
