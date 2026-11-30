using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Core.CommandPalette;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-226 — Paleta de comandos ejecutable en Ctrl+K (consulta «&gt;», puntuación, permisos y ejecución).</summary>
public sealed class P3CommandPaletteTests
{
    // ------------------------------------------------------------ CommandPaletteQuery

    [Theory]
    [InlineData(">", "", true)]
    [InlineData("> tema", "tema", true)]
    [InlineData("   >pdf  ", "pdf", true)]
    [InlineData(">>org", ">org", true)]
    [InlineData("rack 12", "rack 12", false)]
    [InlineData("  ", "", false)]
    [InlineData(null, "", false)]
    [InlineData("a>b", "a>b", false)]
    public void Parse_DetectsActionPrefix(string? input, string term, bool actionsOnly)
    {
        var parsed = CommandPaletteQuery.Parse(input);
        Assert.Equal(term, parsed.Term);
        Assert.Equal(actionsOnly, parsed.ActionsOnly);
    }

    [Fact]
    public void Score_RanksPrefixOverWordOverContainsOverKeyword()
    {
        var a = Action("a", "Exportar informe PDF", keywords: ["report"]);
        Assert.Equal(300, CommandPaletteQuery.Score(a, "export"));
        Assert.Equal(200, CommandPaletteQuery.Score(a, "inf"));
        Assert.Equal(100, CommandPaletteQuery.Score(a, "orme"));
        Assert.Equal(50, CommandPaletteQuery.Score(a, "report"));
        Assert.Equal(0, CommandPaletteQuery.Score(a, "zzz"));
        Assert.Equal(1, CommandPaletteQuery.Score(a, ""));

        // Sin mayúsculas ni diacríticos.
        var org = Action("o", "Nueva organización");
        Assert.Equal(200, CommandPaletteQuery.Score(org, "ORGANIZACION"));
    }

    [Fact]
    public void Filter_OrdersByScoreThenSectionThenTitle_AndRespectsMax()
    {
        var actions = new[]
        {
            Action("1", "Ir a Racks", CommandPaletteSection.Navigation),
            Action("2", "Nuevo rack", CommandPaletteSection.Create),
            Action("3", "Rack backup", CommandPaletteSection.Export),
            Action("4", "Alternar tema", CommandPaletteSection.Appearance),
        };

        var result = CommandPaletteQuery.Filter(actions, "rack");
        Assert.Equal(["3", "1", "2"], result.Select(a => a.Id)); // 300, luego 200 por sección (Navigation < Create)
        Assert.Single(CommandPaletteQuery.Filter(actions, "rack", max: 1));
        Assert.Equal(4, CommandPaletteQuery.Filter(actions, "").Count);
    }

    // ------------------------------------------------------------ Servicio: consulta

    [Fact]
    public async Task Query_PrefixAlone_ListsAllVisibleActions_WithoutMaxLimit()
    {
        var commands = Enumerable.Range(0, 30).Select(i => Cmd($"x.{i:00}", $"Acción {i:00}")).ToList();
        var service = new CommandPaletteService([new StaticCommandPaletteProvider("x.", commands)]);

        Assert.Equal(30, (await service.QueryAsync(">", max: 5)).Count);
        Assert.Equal(5, (await service.QueryAsync("accion", max: 5)).Count);
    }

    [Fact]
    public async Task Query_WithoutPrefix_EmptyTermReturnsNothing_ButMatchingTermReturnsActions()
    {
        var service = new CommandPaletteService([Theme(out _)]);
        Assert.Empty(await service.QueryAsync(""));
        Assert.Empty(await service.QueryAsync("   "));

        var matches = await service.QueryAsync("tema");
        Assert.Equal(3, matches.Count);
        Assert.All(matches, a => Assert.Equal(CommandPaletteSection.Appearance, a.Section));

        Assert.Empty(await service.QueryAsync("> zzzz"));
    }

    [Fact]
    public async Task Query_BrokenProvider_IsSkipped()
    {
        var service = new CommandPaletteService([new ThrowingProvider(), Theme(out _)]);
        Assert.Equal(3, (await service.QueryAsync(">")).Count);
    }

    // ------------------------------------------------------------ Permisos

    [Fact]
    public async Task Query_HidesWriteActions_WhenUserLacksPermission_ButKeepsReadActions()
    {
        var permissions = new FakePermissions(Permission.View);
        var provider = new StaticCommandPaletteProvider("p.",
        [
            Cmd("p.nav", "Ir a Racks", permission: Permission.View),
            Cmd("p.rack", "Nuevo rack", CommandPaletteSection.Create, permission: Permission.EditRacks),
            Cmd("p.invite", "Invitar usuario", CommandPaletteSection.Create, permission: Permission.ManageUsers),
            Cmd("p.pdf", "Exportar informe PDF", CommandPaletteSection.Export, permission: Permission.ImportExport),
            Cmd("p.theme", "Alternar tema"),
        ]);
        var service = new CommandPaletteService([provider], permissions);

        var ids = (await service.QueryAsync(">")).Select(a => a.Id).ToHashSet();
        Assert.Equal(new HashSet<string> { "p.nav", "p.theme" }, ids);

        permissions.Granted = Permission.View | Permission.EditRacks | Permission.ImportExport;
        ids = (await service.QueryAsync(">")).Select(a => a.Id).ToHashSet();
        Assert.Equal(new HashSet<string> { "p.nav", "p.rack", "p.pdf", "p.theme" }, ids);
    }

    [Fact]
    public async Task Execute_DeniedPermission_DoesNotRun_AndReportsFailure()
    {
        var ran = false;
        var permissions = new FakePermissions(Permission.View);
        var provider = new StaticCommandPaletteProvider("p.",
            [CommandPaletteCommand.Sync(Action("p.rack", "Nuevo rack", CommandPaletteSection.Create, permission: Permission.EditRacks), () => ran = true)]);
        var service = new CommandPaletteService([provider], permissions);
        CommandPaletteFailure? failure = null;
        service.ActionFailed += (_, f) => failure = f;

        Assert.False(await service.ExecuteAsync("p.rack"));
        Assert.False(ran);
        Assert.NotNull(failure);
        Assert.Equal(CommandPaletteStrings.PermissionDenied, failure!.Message);
        Assert.Equal("Nuevo rack", failure.Title);
    }

    // ------------------------------------------------------------ Ejecución

    [Fact]
    public async Task Execute_Navigation_CallsNavigateWithPageKey()
    {
        var visited = new List<string>();
        var nav = new NavigationActionProvider(
            [new CommandPaletteNavigationTarget("Racks", "Racks"), new CommandPaletteNavigationTarget("Billing", "Pagos", RequiredPermission: Permission.ManageBilling)],
            key => { visited.Add(key); return true; });
        var service = new CommandPaletteService([nav], new FakePermissions(Permission.View));

        var actions = await service.QueryAsync("> ir a");
        Assert.Equal(["nav.Racks"], actions.Select(a => a.Id)); // Pagos oculto sin ManageBilling
        Assert.Equal("Ir a Racks", actions[0].Title);

        var executed = new List<string>();
        service.ActionExecuted += (_, id) => executed.Add(id);
        Assert.True(await service.ExecuteAsync("nav.Racks"));
        Assert.Equal(["Racks"], visited);
        Assert.Equal(["nav.Racks"], executed);
        Assert.Null(service.LastFailure);
    }

    [Fact]
    public async Task Execute_Theme_TogglesAndSetsExplicitTheme()
    {
        var provider = Theme(out var state);
        var service = new CommandPaletteService([provider]);

        Assert.True(await service.ExecuteAsync(AppearanceActionProvider.ToggleId));
        Assert.False(state.Dark);
        Assert.True(await service.ExecuteAsync(AppearanceActionProvider.ToggleId));
        Assert.True(state.Dark);
        Assert.True(await service.ExecuteAsync(AppearanceActionProvider.LightId));
        Assert.False(state.Dark);
        Assert.True(await service.ExecuteAsync(AppearanceActionProvider.DarkId));
        Assert.True(state.Dark);

        var dark = (await service.QueryAsync("> oscuro")).Single(a => a.Id == AppearanceActionProvider.DarkId);
        Assert.Equal(CommandPaletteStrings.ThemeCurrent, dark.Subtitle);
    }

    [Fact]
    public async Task Execute_OrganizationSwitch_ChangesActiveOrganization_AndExcludesActiveOne()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();
        var active = fx.Get<IActiveOrganizationContext>();
        await active.InitializeAsync();
        var created = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Beta Logistics"));
        Assert.True(created.Succeeded, created.ErrorMessage);

        var manageOpened = 0;
        var provider = new OrganizationActionProvider(orgs, active, () => { manageOpened++; return true; });
        var service = new CommandPaletteService([provider]);

        var actions = await service.QueryAsync("> org");
        var switchBeta = Assert.Single(actions, a => a.Id.StartsWith(OrganizationActionProvider.SwitchPrefix, StringComparison.Ordinal));
        Assert.Equal("Cambiar a organización: Beta Logistics", switchBeta.Title);
        Assert.Contains(actions, a => a.Id == OrganizationActionProvider.ManageId);

        Assert.True(await service.ExecuteAsync(switchBeta.Id));
        Assert.Equal(created.Value!.Id, active.CurrentId);

        // Ahora la activa es Beta: se ofrece volver a la por defecto y no Beta.
        var after = await service.QueryAsync("> cambiar a");
        Assert.DoesNotContain(after, a => a.Id == switchBeta.Id);
        Assert.Contains(after, a => a.Id == OrganizationActionProvider.SwitchPrefix + OrganizationDefaults.DefaultOrganizationId.Value.ToString("D"));

        Assert.True(await service.ExecuteAsync(OrganizationActionProvider.ManageId));
        Assert.Equal(1, manageOpened);

        // Organización que ya no existe → fallo legible, sin excepción.
        Assert.False(await service.ExecuteAsync(OrganizationActionProvider.SwitchPrefix + Guid.NewGuid().ToString("D")));
        Assert.NotNull(service.LastFailure);
    }

    [Fact]
    public async Task Execute_SignOut_UsesSessionService_AndHidesWhenSignedOut()
    {
        var session = new FakeSession();
        var afterCalls = 0;
        var provider = new SessionActionProvider(session, _ => { afterCalls++; return Task.CompletedTask; });
        var service = new CommandPaletteService([provider]);

        var signOut = Assert.Single(await service.QueryAsync("> cerrar sesion"));
        Assert.Equal(SessionActionProvider.SignOutId, signOut.Id);
        Assert.True(await service.ExecuteAsync(SessionActionProvider.SignOutId));
        Assert.False(session.IsAuthenticated);
        Assert.Equal(1, afterCalls);
        Assert.Empty(await service.QueryAsync("> cerrar sesion"));
    }

    [Fact]
    public async Task Execute_CallbackThrowing_ReturnsFalse_WithReadableMessage()
    {
        var provider = new StaticCommandPaletteProvider("x.",
        [
            new CommandPaletteCommand(Action("x.boom", "Exportar CSV"), _ => throw new InvalidOperationException("disco lleno")),
            new CommandPaletteCommand(Action("x.domain", "Nueva sala"), _ => throw new CommandPaletteException("No hay plantas")),
            CommandPaletteCommand.Sync(Action("x.ok", "Correcta"), () => true),
            CommandPaletteCommand.Sync(Action("x.no", "Sin efecto"), () => false),
        ]);
        var service = new CommandPaletteService([provider]);

        Assert.False(await service.ExecuteAsync("x.boom"));
        Assert.Equal("disco lleno", service.LastFailure!.Message);
        Assert.False(await service.ExecuteAsync("x.domain"));
        Assert.Equal("No hay plantas", service.LastFailure!.Message);
        Assert.False(await service.ExecuteAsync("x.no"));
        Assert.Equal(CommandPaletteStrings.ActionUnavailable, service.LastFailure!.Message);
        Assert.True(await service.ExecuteAsync("x.ok"));
        Assert.Null(service.LastFailure);

        Assert.False(await service.ExecuteAsync("desconocida.id"));
        Assert.False(await service.ExecuteAsync(""));
        Assert.False(await service.ExecuteAsync("x.inexistente"));
    }

    [Fact]
    public async Task Execute_DisabledAction_IsHiddenAndNotExecuted()
    {
        var ran = false;
        var provider = new StaticCommandPaletteProvider("x.",
            [CommandPaletteCommand.Sync(Action("x.off", "Desactivada") with { IsEnabled = false }, () => ran = true)]);
        var service = new CommandPaletteService([provider]);

        Assert.Empty(await service.QueryAsync(">"));
        Assert.False(await service.ExecuteAsync("x.off"));
        Assert.False(ran);
    }

    [Fact]
    public void StaticProvider_RejectsIdsOutsideItsPrefix()
        => Assert.Throws<ArgumentException>(() => new StaticCommandPaletteProvider("a.", [Cmd("b.x", "X")]));

    // ------------------------------------------------------------ Ayudantes

    private static CommandPaletteActionDto Action(
        string id,
        string title,
        CommandPaletteSection section = CommandPaletteSection.Navigation,
        IReadOnlyList<string>? keywords = null,
        Permission? permission = null)
        => new(id, title, section, Keywords: keywords, RequiredPermission: permission);

    private static CommandPaletteCommand Cmd(string id, string title, CommandPaletteSection section = CommandPaletteSection.Navigation, Permission? permission = null)
        => CommandPaletteCommand.Sync(Action(id, title, section, permission: permission), () => true);

    private static AppearanceActionProvider Theme(out ThemeState state)
    {
        var s = new ThemeState { Dark = true };
        state = s;
        return new AppearanceActionProvider(() => s.Dark, dark => s.Dark = dark);
    }

    private sealed class ThemeState
    {
        public bool Dark { get; set; }
    }

    private sealed class ThrowingProvider : ICommandPaletteActionProvider
    {
        public Task<IReadOnlyList<CommandPaletteActionDto>> GetActionsAsync(CancellationToken ct = default) => throw new InvalidOperationException("roto");

        public bool CanExecute(string actionId) => false;

        public Task<bool> ExecuteAsync(string actionId, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FakePermissions(Permission granted) : IPermissionService
    {
        public Permission Granted { get; set; } = granted;

        public Task<bool> CanAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default)
            => Task.FromResult((Granted & required) == required);

        public Task<CommandResult> EnsureAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default)
            => Task.FromResult((Granted & required) == required ? CommandResult.Ok() : CommandResult.Fail(PermissionErrorCode.Forbidden, "denegado"));

        public Task<IReadOnlyList<ResourceScopeTarget>> ResolveAncestryAsync(ResourceScopeTarget target, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ResourceScopeTarget>>(Array.Empty<ResourceScopeTarget>());
    }

    private sealed class FakeSession : ICurrentUserService
    {
        public UserDto? CurrentUser { get; private set; }

        public bool IsAuthenticated { get; private set; } = true;

        public bool IsExplicitlySignedOut => !IsAuthenticated;

        public event EventHandler<CurrentUserChangedEventArgs>? CurrentUserChanged;

        public Task<UserDto?> EnsureDefaultSessionAsync(CancellationToken ct = default) => Task.FromResult(CurrentUser);

        public Task<CommandResult<UserDto>> SignInAsync(string emailOrName, string password, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<UserDto>> SwitchUserAsync(UserId userId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task SignOutAsync(CancellationToken ct = default)
        {
            IsAuthenticated = false;
            CurrentUser = null;
            CurrentUserChanged?.Invoke(this, new CurrentUserChangedEventArgs(null, null));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<UserDto>> GetAvailableUsersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<UserDto>>(Array.Empty<UserDto>());

        public Task<CommandResult> SetPasswordAsync(UserId userId, string newPassword, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
