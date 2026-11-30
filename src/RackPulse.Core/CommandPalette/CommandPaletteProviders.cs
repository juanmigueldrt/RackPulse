using RackPulse.Contracts;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;

namespace RackPulse.Core.CommandPalette;

/// <summary>«Ir a …»: una acción por módulo navegable.</summary>
public sealed class NavigationActionProvider : CommandPaletteProviderBase
{
    /// <summary>Prefijo de los ids («nav.{PageKey}»).</summary>
    public const string Prefix = "nav.";

    private readonly Func<IEnumerable<CommandPaletteNavigationTarget>> _targets;
    private readonly Func<string, bool> _navigate;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="targets">Módulos.</param>
    /// <param name="navigate">Navegación por clave de página (devuelve verdadero si navegó).</param>
    public NavigationActionProvider(IEnumerable<CommandPaletteNavigationTarget> targets, Func<string, bool> navigate)
        : this(SnapshotOf(targets), navigate)
    {
    }

    /// <summary>
    /// Crea el proveedor con módulos calculados en cada consulta (P3 · ORC-222: los títulos siguen al idioma activo).
    /// </summary>
    /// <param name="targets">Módulos (se evalúa en cada consulta).</param>
    /// <param name="navigate">Navegación por clave de página (devuelve verdadero si navegó).</param>
    public NavigationActionProvider(Func<IEnumerable<CommandPaletteNavigationTarget>> targets, Func<string, bool> navigate)
    {
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _navigate = navigate ?? throw new ArgumentNullException(nameof(navigate));
    }

    private static Func<IEnumerable<CommandPaletteNavigationTarget>> SnapshotOf(IEnumerable<CommandPaletteNavigationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var list = targets.ToList();
        return () => list;
    }

    /// <inheritdoc />
    public override string IdPrefix => Prefix;

    /// <inheritdoc />
    protected override Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct)
    {
        var navigate = _navigate;
        IReadOnlyList<CommandPaletteCommand> commands = _targets()
            .Select(t => CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(
                    Prefix + t.PageKey,
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, CommandPaletteStrings.GoToFormat, t.Title),
                    CommandPaletteSection.Navigation,
                    CommandPaletteStrings.NavigationSubtitle,
                    t.IconKey,
                    t.Keywords,
                    RequiredPermission: t.RequiredPermission),
                () => navigate(t.PageKey)))
            .ToList();
        return Task.FromResult(commands);
    }
}

/// <summary>Tema Dark/Light (usa el servicio de tema real a través de delegados).</summary>
public sealed class AppearanceActionProvider : CommandPaletteProviderBase
{
    /// <summary>Alternar.</summary>
    public const string ToggleId = "theme.toggle";

    /// <summary>Oscuro.</summary>
    public const string DarkId = "theme.dark";

    /// <summary>Claro.</summary>
    public const string LightId = "theme.light";

    private readonly Func<bool> _isDark;
    private readonly Action<bool> _setDark;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="isDark">Indica si el tema actual es oscuro.</param>
    /// <param name="setDark">Aplica el tema (verdadero = oscuro).</param>
    public AppearanceActionProvider(Func<bool> isDark, Action<bool> setDark)
    {
        _isDark = isDark ?? throw new ArgumentNullException(nameof(isDark));
        _setDark = setDark ?? throw new ArgumentNullException(nameof(setDark));
    }

    /// <inheritdoc />
    public override string IdPrefix => "theme.";

    /// <inheritdoc />
    protected override Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct)
    {
        var dark = _isDark();
        string[] keywords = ["tema", "theme", "apariencia", "modo"];
        IReadOnlyList<CommandPaletteCommand> commands =
        [
            CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(ToggleId, CommandPaletteStrings.ThemeToggle, CommandPaletteSection.Appearance,
                    CommandPaletteStrings.SectionLabel(CommandPaletteSection.Appearance), "Theme", [.. keywords, "dark", "light"]),
                () => Apply(!_isDark())),
            CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(DarkId, CommandPaletteStrings.ThemeDark, CommandPaletteSection.Appearance,
                    dark ? CommandPaletteStrings.ThemeCurrent : CommandPaletteStrings.SectionLabel(CommandPaletteSection.Appearance),
                    "ThemeDark", [.. keywords, "dark", "noche"]),
                () => Apply(true)),
            CommandPaletteCommand.Sync(
                new CommandPaletteActionDto(LightId, CommandPaletteStrings.ThemeLight, CommandPaletteSection.Appearance,
                    dark ? CommandPaletteStrings.SectionLabel(CommandPaletteSection.Appearance) : CommandPaletteStrings.ThemeCurrent,
                    "ThemeLight", [.. keywords, "light", "dia"]),
                () => Apply(false)),
        ];
        return Task.FromResult(commands);
    }

    private bool Apply(bool dark)
    {
        _setDark(dark);
        return true;
    }
}

/// <summary>Cambio de organización activa (ORC-229) + «Gestionar organizaciones».</summary>
public sealed class OrganizationActionProvider : CommandPaletteProviderBase
{
    /// <summary>Prefijo de cambio («org.switch:{guid}»).</summary>
    public const string SwitchPrefix = "org.switch:";

    /// <summary>Gestionar.</summary>
    public const string ManageId = "org.manage";

    private readonly IOrganizationService _organizations;
    private readonly IActiveOrganizationContext _active;
    private readonly Func<bool> _openManagement;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="organizations">Servicio de organizaciones.</param>
    /// <param name="active">Organización activa.</param>
    /// <param name="openManagement">Abre la página de organizaciones.</param>
    public OrganizationActionProvider(IOrganizationService organizations, IActiveOrganizationContext active, Func<bool> openManagement)
    {
        _organizations = organizations ?? throw new ArgumentNullException(nameof(organizations));
        _active = active ?? throw new ArgumentNullException(nameof(active));
        _openManagement = openManagement ?? throw new ArgumentNullException(nameof(openManagement));
    }

    /// <inheritdoc />
    public override string IdPrefix => "org.";

    /// <inheritdoc />
    protected override async Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct)
    {
        var commands = new List<CommandPaletteCommand>();
        var all = await _organizations.GetOrganizationsAsync(ct).ConfigureAwait(true);
        var activeId = _active.CurrentId;
        foreach (var org in all.Where(o => o.Id != activeId))
        {
            var id = org.Id;
            commands.Add(new CommandPaletteCommand(
                new CommandPaletteActionDto(
                    SwitchPrefix + id.Value.ToString("D"),
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, CommandPaletteStrings.OrganizationSwitchFormat, org.Name),
                    CommandPaletteSection.Organization,
                    org.IsDefault ? CommandPaletteStrings.OrganizationDefault : (string.IsNullOrWhiteSpace(org.Description) ? org.Slug : org.Description),
                    "Organization",
                    ["organizacion", "org", "tenant", "cambiar", org.Slug]),
                async c =>
                {
                    var result = await _active.SwitchAsync(id, c).ConfigureAwait(true);
                    if (!result.Succeeded)
                    {
                        throw new CommandPaletteException(result.ErrorMessage ?? CommandPaletteStrings.ActionUnavailable);
                    }

                    return true;
                }));
        }

        commands.Add(CommandPaletteCommand.Sync(
            new CommandPaletteActionDto(ManageId, CommandPaletteStrings.OrganizationManage, CommandPaletteSection.Organization,
                _active.Current?.Name, "Organization", ["organizacion", "org", "tenant", "gestionar"], RequiredPermission: Permission.View),
            _openManagement));
        return commands;
    }
}

/// <summary>Sesión: cerrar sesión (y cambiar de usuario si la App lo aporta).</summary>
public sealed class SessionActionProvider : CommandPaletteProviderBase
{
    /// <summary>Cerrar sesión.</summary>
    public const string SignOutId = "session.signout";

    /// <summary>Cambiar de usuario.</summary>
    public const string SwitchUserId = "session.switch";

    private readonly ICurrentUserService _session;
    private readonly Func<CancellationToken, Task>? _afterSignOut;
    private readonly Func<CancellationToken, Task>? _switchUser;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="session">Sesión.</param>
    /// <param name="afterSignOut">Acción tras cerrar sesión (p. ej. abrir el inicio de sesión), o nula.</param>
    /// <param name="switchUser">Abre el cambio de usuario, o nula para no ofrecerlo.</param>
    public SessionActionProvider(ICurrentUserService session, Func<CancellationToken, Task>? afterSignOut = null, Func<CancellationToken, Task>? switchUser = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _afterSignOut = afterSignOut;
        _switchUser = switchUser;
    }

    /// <inheritdoc />
    public override string IdPrefix => "session.";

    /// <inheritdoc />
    protected override Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct)
    {
        var commands = new List<CommandPaletteCommand>();
        if (_session.IsAuthenticated)
        {
            commands.Add(new CommandPaletteCommand(
                new CommandPaletteActionDto(SignOutId, CommandPaletteStrings.SignOut, CommandPaletteSection.Session,
                    _session.CurrentUser?.Name, "SignOut", ["salir", "logout", "sign out", "sesion"]),
                async c =>
                {
                    await _session.SignOutAsync(c).ConfigureAwait(true);
                    if (_afterSignOut is not null)
                    {
                        await _afterSignOut(c).ConfigureAwait(true);
                    }

                    return true;
                }));
        }

        if (_switchUser is not null)
        {
            commands.Add(new CommandPaletteCommand(
                new CommandPaletteActionDto(SwitchUserId, CommandPaletteStrings.SwitchUser, CommandPaletteSection.Session,
                    _session.CurrentUser?.Name, "User", ["login", "usuario", "entrar", "sesion"]),
                async c =>
                {
                    await _switchUser(c).ConfigureAwait(true);
                    return true;
                }));
        }

        return Task.FromResult<IReadOnlyList<CommandPaletteCommand>>(commands);
    }
}
