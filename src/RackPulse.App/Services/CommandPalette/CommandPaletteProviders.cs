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

/// <summary>
/// Base de las listas fijas de la App cuyos títulos siguen al idioma activo (P3 · ORC-222): los comandos se construyen
/// en cada consulta con <see cref="CommandPaletteStrings.Pick"/>.
/// </summary>
public abstract class LocalizedCommandPaletteProvider : CommandPaletteProviderBase
{
    private readonly string _prefix;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="prefix">Prefijo de los ids.</param>
    protected LocalizedCommandPaletteProvider(string prefix) => _prefix = prefix;

    /// <inheritdoc />
    public override string IdPrefix => _prefix;

    /// <summary>Comandos en el idioma actual.</summary>
    /// <returns>Comandos.</returns>
    protected abstract IEnumerable<CommandPaletteCommand> Build();

    /// <inheritdoc />
    protected override Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct)
        => Task.FromResult<IReadOnlyList<CommandPaletteCommand>>(Build().ToList());
}

/// <summary>Altas rápidas: abren el diálogo real de la página correspondiente.</summary>
public sealed class CreateActionProvider : LocalizedCommandPaletteProvider
{
    private readonly INavigationService _navigation;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="navigation">Navegación.</param>
    public CreateActionProvider(INavigationService navigation)
        : base("create.")
        => _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));

    /// <inheritdoc />
    protected override IEnumerable<CommandPaletteCommand> Build() => Build(_navigation);

    private static IEnumerable<CommandPaletteCommand> Build(INavigationService navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        var section = CommandPaletteStrings.SectionLabel(CommandPaletteSection.Create);
        CommandPaletteCommand Route(string id, string title, string page, string icon, Permission permission, params string[] keywords)
            => CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(id, title, CommandPaletteSection.Create, section, icon, ["nuevo", "nueva", "crear", "alta", .. keywords], RequiredPermission: permission),
                () => navigation.NavigateTo(page, new CommandPaletteIntent(id)));

        var p = (Func<string, string, string>)CommandPaletteStrings.Pick;
        yield return Route(CommandPaletteActionIds.CreateSite, p("Nuevo local / sitio", "New site"), PageKeys.Resources, "Site", Permission.EditRacks, "local", "sitio", "site");
        yield return Route(CommandPaletteActionIds.CreateFloor, p("Nueva planta", "New floor"), PageKeys.Resources, "Floor", Permission.EditRacks, "planta", "piso", "floor");
        yield return Route(CommandPaletteActionIds.CreateRoom, p("Nueva sala", "New room"), PageKeys.Resources, "Room", Permission.EditRacks, "sala", "habitacion", "room");
        yield return Route(CommandPaletteActionIds.CreateRack, p("Nuevo rack", "New rack"), PageKeys.Racks, "RpIconRack", Permission.EditRacks, "rack", "armario");
        yield return Route(CommandPaletteActionIds.CreateDevice, p("Nuevo dispositivo", "New device"), PageKeys.Resources, "RpIconSwitch", Permission.EditRacks, "dispositivo", "equipo", "device");
        yield return Route(CommandPaletteActionIds.InviteUser, p("Invitar usuario", "Invite user"), PageKeys.Users, "User", Permission.ManageUsers, "usuario", "invitacion", "invite", "user");
        yield return Route(CommandPaletteActionIds.CreateOrganization, p("Nueva organización", "New organization"), PageKeys.Organizations, "Organization", Permission.ManageUsers, "organizacion", "org", "tenant", "organization");
    }
}

/// <summary>Exportaciones: abren el flujo real (selector de archivo incluido) de Recursos o Configuración.</summary>
public sealed class ExportActionProvider : LocalizedCommandPaletteProvider
{
    private readonly INavigationService _navigation;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="navigation">Navegación.</param>
    public ExportActionProvider(INavigationService navigation)
        : base("export.")
        => _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));

    /// <inheritdoc />
    protected override IEnumerable<CommandPaletteCommand> Build() => Build(_navigation);

    private static IEnumerable<CommandPaletteCommand> Build(INavigationService navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        CommandPaletteCommand Route(string id, string title, string subtitle, string page, string icon, params string[] keywords)
            => CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(id, title, CommandPaletteSection.Export, subtitle, icon, ["exportar", "export", "descargar", .. keywords], RequiredPermission: Permission.ImportExport),
                () => navigation.NavigateTo(page, new CommandPaletteIntent(id)));

        var p = (Func<string, string, string>)CommandPaletteStrings.Pick;
        var inventory = p("Inventario de recursos", "Resource inventory");
        yield return Route(CommandPaletteActionIds.ExportPdf, p("Exportar informe PDF", "Export PDF report"), inventory, PageKeys.Resources, "Pdf", "pdf", "informe", "report");
        yield return Route(CommandPaletteActionIds.ExportCsv, p("Exportar CSV", "Export CSV"), inventory, PageKeys.Resources, "Csv", "csv", "excel", "inventario", "inventory");
        yield return Route(CommandPaletteActionIds.ExportJson, p("Exportar backup JSON", "Export JSON backup"), p("Copia completa del espacio de trabajo", "Full workspace backup"), PageKeys.Settings, "Json", "json", "backup", "copia");
    }
}

/// <summary>Registro en DI de la paleta y de todos sus proveedores.</summary>
public static class CommandPaletteRegistration
{
    /// <summary>
    /// Módulos navegables desde la paleta (mismas secciones que el menú lateral de <c>ShellPage</c>). P3 · ORC-222: se
    /// recalcula en cada consulta para que los títulos sigan al idioma activo; las palabras clave valen en ambos idiomas.
    /// </summary>
    public static IReadOnlyList<CommandPaletteNavigationTarget> NavigationTargets
    {
        get
        {
            var p = (Func<string, string, string>)CommandPaletteStrings.Pick;
            return
            [
                new(PageKeys.Sites, p("Locales y planos", "Sites and plans"), "Site", ["dashboard", "sitios", "mapa", "planos", "locales", "sites", "map"]),
                new(PageKeys.Racks, "Racks", "RpIconRack", ["armarios"]),
                new(PageKeys.Outlets, p("Rosetas", "Wall outlets"), "RpIconWallOutlet", ["tomas", "outlets"]),
                new(PageKeys.Endpoints, p("Equipos finales", "End devices"), "RpIconEndpointPc", ["endpoints", "pc", "devices"]),
                new(PageKeys.Networks, p("Redes LAN / VLAN", "LAN / VLAN networks"), "Network", ["redes", "vlan", "lan", "networks"]),
                new(PageKeys.Wlan, "WLAN (Wi-Fi)", "RpIconEndpointAp", ["wifi", "ssid", "redes"]),
                new(PageKeys.PortAssignment, p("Asignación de puertos", "Port assignment"), "RpIconPatchPanel", ["puertos", "ports", "redes"]),
                new(PageKeys.DiscoveryProposals, p("Propuestas de descubrimiento", "Discovery proposals"), "Network", ["descubrimiento", "discovery", "arp", "propuestas"]),
                new(PageKeys.Resources, p("Recursos", "Resources"), "Resources", ["inventario", "tabla", "inventory"]),
                new(PageKeys.Activity, p("Actividad / Logs", "Activity / Logs"), "Activity", ["logs", "historial", "auditoria", "history"]),
                new(PageKeys.Library, p("Librería de dispositivos", "Device library"), "Library", ["plantillas", "catalogo", "libreria", "templates"]),
                new(PageKeys.Projects, p("Proyectos", "Projects"), "Projects", ["obras"]),
                new(PageKeys.Users, p("Usuarios y permisos", "Users and permissions"), "User", ["roles", "permisos", "usuarios", "users"]),
                new(PageKeys.Settings, p("Configuración", "Settings"), "Settings", ["ajustes", "settings", "preferencias", "idioma", "language"]),
                new(PageKeys.Billing, p("Pagos y suscripciones", "Payments and subscriptions"), "Billing", ["facturacion", "plan", "billing"], Permission.ManageBilling),
                new(PageKeys.Organizations, p("Organizaciones", "Organizations"), "Organization", ["tenants", "empresas"]),
            ];
        }
    }

    /// <summary>Registra <see cref="ICommandPaletteService"/> y los proveedores de navegación, tema, organización, altas, exportación y sesión.</summary>
    /// <param name="services">Contenedor.</param>
    /// <returns>El mismo contenedor.</returns>
    public static IServiceCollection AddCommandPalette(this IServiceCollection services)
    {
        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
        {
            var navigation = sp.GetRequiredService<INavigationService>();
            return new NavigationActionProvider(() => NavigationTargets, key => key == navigation.CurrentPageKey || navigation.NavigateTo(key));
        });

        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
        {
            var theme = sp.GetRequiredService<IThemeService>();
            return new AppearanceActionProvider(
                () => theme.CurrentTheme == ElementTheme.Dark,
                dark => theme.SetMode(dark ? RackPulse.Core.Appearance.ThemeMode.Dark : RackPulse.Core.Appearance.ThemeMode.Light));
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

        // ORC-259: sugerencias «#etiqueta» (elegir una rellena la caja de Ctrl+K con ese filtro).
        services.AddSingleton<ICommandPaletteActionProvider>(sp =>
            sp.GetService<RackPulse.Contracts.Tags.ITagService>() is { } tags
                ? new TagActionProvider(tags, text => (App.MainWindow as MainWindow)?.ApplySearchText(text))
                : new StaticCommandPaletteProvider("tag.", Array.Empty<CommandPaletteCommand>()));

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
