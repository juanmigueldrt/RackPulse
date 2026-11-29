using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>P1 · ORC-210: sesión local, contraseñas y permisos reales en cascada aplicados por los comandos de escritura.</summary>
public sealed class P1PermissionsTests
{
    // =====================================================================================================
    // Sesión
    // =====================================================================================================

    [Theory]
    [InlineData("laura.gomez@acme-industrial.es", "admin")]
    [InlineData("LAURA.GOMEZ@ACME-INDUSTRIAL.ES", "admin")]
    [InlineData("Laura Gómez", "admin")]
    [InlineData("laura.gomez", "admin")]
    [InlineData("carlos.mendez@acme-industrial.es", "editor")]
    [InlineData("Carlos Méndez", "editor")]
    [InlineData("carlos.mendez", "editor")]
    [InlineData("sara.benitez", "viewer")]
    public async Task SignIn_ByEmailFullNameOrAlias_WithCorrectPassword_Succeeds(string login, string password)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        var result = await session.SignInAsync(login, password);
        Assert.True(result.Succeeded, result.ToString());
        Assert.True(session.IsAuthenticated);
        Assert.Equal(result.Value!.Id, session.CurrentUser!.Id);
    }

    [Theory]
    [InlineData("laura.gomez@acme-industrial.es", "wrong")]
    [InlineData("Laura Gómez", "editor")]
    [InlineData("laura.gomez", "")]
    [InlineData("nadie@acme-industrial.es", "admin")]
    [InlineData("nuria.pena@acme-industrial.es", "viewer")] // inactiva, contraseña correcta
    [InlineData("Nuria Peña", "viewer")]
    public async Task SignIn_WithWrongPasswordUnknownOrInactiveUser_Fails(string login, string password)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        var result = await session.SignInAsync(login, password);
        Assert.True(result.Failed);
        Assert.False(session.IsAuthenticated);
    }

    [Fact]
    public async Task SignOut_LeavesSessionUnauthenticated_AndWriteCommandsFailWithNotAuthenticated()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        // Como en la app, los servicios de escritura (singleton) se resuelven antes de abrir/cerrar sesión: su
        // PermissionGate se suscribe a la sesión al construirse y así distingue «nunca abierta» de «cerrada».
        var sites = fx.Get<ISiteCommandService>();
        _ = fx.Get<IRackCommandService>();
        Assert.True((await session.SignInAsync("laura.gomez", "admin")).Succeeded);
        await session.SignOutAsync();
        Assert.False(session.IsAuthenticated);
        Assert.Null(session.CurrentUser);

        AssertDenied(await sites.CreateSiteAsync(new SiteDraft("Sede Anónima", "C/ 1", "Madrid", "Operativo", new GeoPoint(40, -3))), PermissionErrorCode.NotAuthenticated);
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);
        AssertDenied(await sites.CreateRoomAsync(new RoomDraft(hqP0, "Sala anónima", "x", Rect(0, 0, 10, 10))), PermissionErrorCode.NotAuthenticated);
        AssertDenied(await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-ANON", "x", 12)), PermissionErrorCode.NotAuthenticated);
        Assert.Equal(PermissionErrorCode.NotAuthenticated, (await fx.Get<IPermissionService>().EnsureAsync(Permission.View)).ErrorCode);

        // Tras el cierre explícito la sesión no se reabre sola.
        Assert.False(session.IsAuthenticated);
        await using var db = fx.CreateDbContext();
        Assert.False(await db.Sites.AnyAsync(s => s.Name == "Sede Anónima"));
        Assert.False(await db.Racks.AnyAsync(r => r.Name == "RACK-ANON"));
    }

    [Fact]
    public async Task SignOut_BeforeResolvingWriteServices_DoesNotSilentlyReopenAdminSession()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        // Regresión: SignOutAsync primero y DESPUÉS se instancian los servicios de escritura. Antes, su PermissionGate no
        // había visto la sesión y la reabría en silencio con el administrador por defecto.
        await session.SignOutAsync();
        Assert.False(session.IsAuthenticated);
        Assert.True(session.IsExplicitlySignedOut);

        var sites = fx.Get<ISiteCommandService>();
        AssertDenied(await sites.CreateSiteAsync(new SiteDraft("Sede Fantasma", "C/ 2", "Madrid", "Operativo", new GeoPoint(40, -3))), PermissionErrorCode.NotAuthenticated);
        AssertDenied(await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-FANTASMA", "x", 12)), PermissionErrorCode.NotAuthenticated);
        Assert.Null(await session.EnsureDefaultSessionAsync());
        Assert.False(session.IsAuthenticated);
        Assert.Null(session.CurrentUser);

        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await db.Sites.AnyAsync(s => s.Name == "Sede Fantasma"));
            Assert.False(await db.Racks.AnyAsync(r => r.Name == "RACK-FANTASMA"));
        }

        // Un inicio de sesión explícito vuelve a habilitar las escrituras.
        Assert.True((await session.SignInAsync("laura.gomez", "admin")).Succeeded);
        Assert.False(session.IsExplicitlySignedOut);
        Assert.True((await sites.CreateSiteAsync(new SiteDraft("Sede Fantasma", "C/ 2", "Madrid", "Operativo", new GeoPoint(40, -3)))).Succeeded);
    }

    [Fact]
    public async Task SetPassword_OwnUserOrAdmin_Succeeds_NonAdminOnOtherUser_IsForbidden()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        var users = await session.GetAvailableUsersAsync();
        var carlos = users.Single(u => u.Name == "Carlos Méndez");
        var sara = users.Single(u => u.Name == "Sara Benítez");
        var hugo = users.Single(u => u.Name == "Hugo Medina");

        // Propio usuario (no administrador).
        await fx.SwitchToAsync("Carlos Méndez");
        Assert.True((await session.SetPasswordAsync(carlos.Id, "carlos-nueva")).Succeeded);
        // No administrador sobre otro usuario → Forbidden y la contraseña no cambia.
        AssertDenied(await session.SetPasswordAsync(sara.Id, "hackeada"));
        Assert.True((await session.SignInAsync("sara.benitez", "viewer")).Succeeded);
        Assert.True((await session.SignInAsync("sara.benitez", "hackeada")).Failed);

        // Administrador sobre otro usuario.
        await fx.SwitchToAsync("Laura Gómez");
        Assert.True((await session.SetPasswordAsync(hugo.Id, "hugo-nueva")).Succeeded);
        // Propietario sobre otro usuario.
        await fx.SwitchToAsync("Ana Torres");
        Assert.True((await session.SetPasswordAsync(sara.Id, "sara-nueva")).Succeeded);
        // Contraseña demasiado corta.
        Assert.Equal(CommandErrorCode.InvalidInput, (await session.SetPasswordAsync(sara.Id, "abc")).ErrorCode);

        Assert.True((await session.SignInAsync("carlos.mendez", "carlos-nueva")).Succeeded);
        Assert.True((await session.SignInAsync("carlos.mendez", "editor")).Failed);
        Assert.True((await session.SignInAsync("hugo.medina@acme-industrial.es", "hugo-nueva")).Succeeded);
        Assert.True((await session.SignInAsync("Sara Benítez", "sara-nueva")).Succeeded);
    }

    // =====================================================================================================
    // Cascada real Organization → Site → Floor → Room → Rack/Device
    // =====================================================================================================

    [Fact]
    public async Task Admin_Organization_CanWriteAnywhere_AndManageUsers()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var sites = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackCommandService>();

        var site = await sites.CreateSiteAsync(new SiteDraft("Sede Admin", "C/ Admin 1", "Toledo", "Operativo", new GeoPoint(39.86, -4.02)));
        Assert.True(site.Succeeded, site.ToString());
        var bcnP0 = await fx.FloorAsync(BcnSiteName, HqP0Name);
        var hqP2 = await fx.FloorAsync(HqSiteName, HqP2Name);
        Assert.True((await sites.CreateFloorAsync(new FloorDraft(await fx.SiteAsync(BcnSiteName), "P5", 5, 800, 600, 20))).Succeeded);
        Assert.True((await sites.UpdateFloorScaleAsync(bcnP0, 30)).Succeeded);
        Assert.True((await sites.UpdateFloorScaleAsync(hqP2, 30)).Succeeded);
        Assert.True((await sites.UpdateRoomAsync(await fx.RoomAsync(bcnP0, "Recepción"), new RoomDraft(bcnP0, "Recepción BCN", "Atención", Rect(180, 0, 300, 220)))).Succeeded);
        Assert.True((await racks.CreateRackAsync(new CreateRackCommand("RACK-ADMIN-BCN", "BCN", 24, bcnP0, new PlanPoint(100, 100)))).Succeeded);

        var cpdSwitch = await fx.SwitchOfRackAsync("RACK-CPD-01");
        Assert.True((await racks.UpdateDeviceAsync(new UpdateDeviceCommand(cpdSwitch.Id, cpdSwitch.Name, "Editado por admin", cpdSwitch.PositionU, cpdSwitch.HeightU))).Succeeded);

        var users = fx.Get<IUserCommandService>();
        var javier = (await fx.Get<ICurrentUserService>().GetAvailableUsersAsync()).Single(u => u.Name == "Javier Ruiz");
        var updated = await users.UpdateUserAsync(javier with { Scope = "Lectura actualizada por admin" });
        Assert.True(updated.Succeeded, updated.ToString());
    }

    [Fact]
    public async Task SiteScopedEditor_CanWriteInsideHq_IsForbiddenOutsideAndOnOrganizationActions()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        // Preparación como admin: rack en Barcelona.
        await fx.SwitchToAsync("Laura Gómez");
        var bcnP0 = await fx.FloorAsync(BcnSiteName, HqP0Name);
        var bcnRack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-BCN-X", "BCN", 24, bcnP0, new PlanPoint(100, 100)))).Value!;

        var carlos = await fx.SwitchToAsync("Carlos Méndez");
        Assert.Equal(ScopeLevel.Site, carlos.ScopeLevel);
        var sites = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackCommandService>();
        var hq = await fx.SiteAsync(HqSiteName);
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);
        var hqP1 = await fx.FloorAsync(HqSiteName, HqP1Name);

        // Dentro de HQ: plantas, salas, racks, equipos y cables.
        var floor = await sites.CreateFloorAsync(new FloorDraft(hq, "P7 · Carlos", 7, 800, 600, 20));
        Assert.True(floor.Succeeded, floor.ToString());
        Assert.True((await sites.CreateRoomAsync(new RoomDraft(floor.Value!.Id, "Sala Carlos", "Oficina", Rect(0, 0, 200, 200)))).Succeeded);
        Assert.True((await sites.UpdateFloorScaleAsync(hqP1, 22)).Succeeded);
        var rack = await racks.CreateRackAsync(new CreateRackCommand("RACK-CARLOS", "HQ P0", 24, hqP0, new PlanPoint(120, 120)));
        Assert.True(rack.Succeeded, rack.ToString());
        var device = await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Value!.Id, DeviceKind.Switch, 1, 1, "SW-CARLOS", "Modelo", PortProfile: DevicePortProfile.Switch24));
        Assert.True(device.Succeeded, device.ToString());
        var p1Switch = await fx.SwitchOfRackAsync("RACK-P1-01");
        Assert.True((await racks.UpdateDeviceAsync(new UpdateDeviceCommand(p1Switch.Id, p1Switch.Name, "Editado por Carlos", p1Switch.PositionU, p1Switch.HeightU))).Succeeded);
        var cable = await sites.CreateCableRunAsync(hqP0, new CableRunDraft(null, null, new PlanPoint(50, 50), new PlanPoint(150, 150), CableBendOrder.HorizontalFirst, "CAB-CARLOS"));
        Assert.True(cable.Succeeded, cable.ToString());

        // Fuera de HQ: Forbidden.
        AssertDenied(await sites.UpdateFloorScaleAsync(bcnP0, 22));
        AssertDenied(await sites.CreateRoomAsync(new RoomDraft(bcnP0, "Intrusa", "x", Rect(0, 0, 10, 10))));
        AssertDenied(await sites.CreateFloorAsync(new FloorDraft(await fx.SiteAsync(BcnSiteName), "P9", 9, 800, 600, 20)));
        AssertDenied(await racks.CreateRackAsync(new CreateRackCommand("RACK-CARLOS-BCN", "BCN", 24, bcnP0, new PlanPoint(200, 200))));
        AssertDenied(await racks.CreateDeviceAsync(new CreateDeviceCommand(bcnRack.Id, DeviceKind.Switch, 1, 1, "SW-INTRUSO")));
        AssertDenied(await sites.CreateCableRunAsync(bcnP0, new CableRunDraft(null, null, new PlanPoint(50, 50), new PlanPoint(150, 150), CableBendOrder.HorizontalFirst, "CAB-X")));

        // Acciones de organización: crear locales, gestionar usuarios y configuración.
        AssertDenied(await sites.CreateSiteAsync(new SiteDraft("Sede Carlos", "C/ 1", "Madrid", "Operativo", new GeoPoint(40, -3))));
        AssertDenied(await sites.UpdateSiteAsync(await fx.SiteAsync(BcnSiteName), new SiteDraft("BCN renombrada", "C/ 1", "Barcelona", "Operativo", new GeoPoint(41, 2))));
        var sara = (await fx.Get<ICurrentUserService>().GetAvailableUsersAsync()).Single(u => u.Name == "Sara Benítez");
        AssertDenied(await fx.Get<IUserCommandService>().UpdateUserAsync(sara with { Scope = "x" }));
        AssertDenied(await fx.Get<IUserCommandService>().DeactivateUserAsync(sara.Id));
        var mapSettings = await fx.Get<IAppSettingsService>().GetMapSettingsAsync();
        AssertDenied(await fx.Get<ISettingsCommandService>().SaveMapSettingsAsync(mapSettings));

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Racks.AnyAsync(r => r.Name == "RACK-CARLOS-BCN"));
        Assert.False(await db.Devices.AnyAsync(d => d.Name == "SW-INTRUSO"));
        Assert.Equal(20, (await db.Floors.SingleAsync(f => f.Id == bcnP0.Value)).PxPerMeter);
    }

    [Fact]
    public async Task FloorScopedEditor_CanWriteInsideHqP1_IsForbiddenOnOtherFloorsAndSites()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var hugo = await fx.SwitchToAsync("Hugo Medina");
        Assert.Equal(ScopeLevel.Floor, hugo.ScopeLevel);
        var sites = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackCommandService>();
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);
        var hqP1 = await fx.FloorAsync(HqSiteName, HqP1Name);
        var bcnP0 = await fx.FloorAsync(BcnSiteName, HqP0Name);

        // Dentro de HQ · P1.
        var reception = await fx.RoomAsync(hqP1, "Recepción");
        Assert.True((await sites.UpdateRoomAsync(reception, new RoomDraft(hqP1, "Recepción P1", "Atención", Rect(180, 0, 240, 200)))).Succeeded);
        var p1Switch = await fx.SwitchOfRackAsync("RACK-P1-01");
        Assert.True((await racks.UpdateDeviceAsync(new UpdateDeviceCommand(p1Switch.Id, p1Switch.Name, "Editado por Hugo", p1Switch.PositionU, p1Switch.HeightU))).Succeeded);
        var p1Rack = await fx.RackAsync("RACK-P1-01");
        Assert.True((await racks.CreateDeviceAsync(new CreateDeviceCommand(p1Rack, DeviceKind.Switch, 10, 1, "SW-HUGO", "Modelo", PortProfile: DevicePortProfile.Switch24))).Succeeded);
        Assert.True((await racks.CreateRackAsync(new CreateRackCommand("RACK-HUGO", "HQ P1", 12, hqP1, new PlanPoint(300, 400)))).Succeeded);

        // Otra planta del mismo local.
        var cpdSwitch = await fx.SwitchOfRackAsync("RACK-CPD-01");
        AssertDenied(await racks.UpdateDeviceAsync(new UpdateDeviceCommand(cpdSwitch.Id, cpdSwitch.Name, "Hugo no", cpdSwitch.PositionU, cpdSwitch.HeightU)));
        AssertDenied(await sites.UpdateFloorScaleAsync(hqP0, 99));
        AssertDenied(await sites.CreateRoomAsync(new RoomDraft(hqP0, "Intrusa", "x", Rect(0, 0, 10, 10))));
        AssertDenied(await sites.UpdateRoomAsync(await fx.RoomAsync(hqP0, "Recepción"), new RoomDraft(hqP0, "Recepción Hugo", "x", Rect(200, 0, 215, 225))));
        AssertDenied(await racks.CreateRackAsync(new CreateRackCommand("RACK-HUGO-P0", "HQ P0", 12, hqP0, new PlanPoint(300, 400))));
        // Planta padre (local) y otro local.
        AssertDenied(await sites.CreateFloorAsync(new FloorDraft(await fx.SiteAsync(HqSiteName), "P8", 8, 800, 600, 20)));
        AssertDenied(await sites.UpdateFloorScaleAsync(bcnP0, 99));
        AssertDenied(await sites.CreateSiteAsync(new SiteDraft("Sede Hugo", "C/ 1", "Madrid", "Operativo", new GeoPoint(40, -3))));

        await using var db = fx.CreateDbContext();
        Assert.Equal("Recepción", (await db.Rooms.SingleAsync(r => r.FloorId == hqP0.Value && r.Name.StartsWith("Recepción"))).Name);
        Assert.NotEqual("Hugo no", (await db.Devices.SingleAsync(d => d.Id == cpdSwitch.Id.Value)).Model);
    }

    [Fact]
    public async Task Viewer_IsForbiddenOnEveryWriteCommand()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var json = await fx.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync(); // sesión por defecto (admin)
        await fx.SwitchToAsync("Sara Benítez");
        var sites = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackCommandService>();
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);

        AssertDenied(await sites.CreateSiteAsync(new SiteDraft("Sede Sara", "C/ 1", "Madrid", "Operativo", new GeoPoint(40, -3))));
        AssertDenied(await sites.CreateRoomAsync(new RoomDraft(hqP0, "Sala Sara", "x", Rect(0, 0, 10, 10))));
        var cpdSwitch = await fx.SwitchOfRackAsync("RACK-CPD-01");
        AssertDenied(await racks.UpdateDeviceAsync(new UpdateDeviceCommand(cpdSwitch.Id, cpdSwitch.Name, "Sara no", cpdSwitch.PositionU, cpdSwitch.HeightU)));
        var switchPort = cpdSwitch.Ports.First().Id;
        var panel = (await fx.Get<IRackQueryService>().GetRackAsync(await fx.RackAsync("RACK-CPD-01")))!.Devices.First(d => d.Kind == DeviceKind.PatchPanel);
        AssertDenied(await fx.Get<IConnectionCommandService>().ConnectSwitchToPatchPanelAsync(switchPort, panel.Ports.Last().Id));
        AssertDenied(await fx.Get<IConnectionCommandService>().FreePortAsync(switchPort));

        var import = await fx.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.False(import.Succeeded);
        Assert.Contains("Permiso denegado", import.ErrorMessage);

        await using var db = fx.CreateDbContext();
        Assert.NotEqual("Sara no", (await db.Devices.SingleAsync(d => d.Id == cpdSwitch.Id.Value)).Model);
        Assert.False(await db.Sites.AnyAsync(s => s.Name == "Sede Sara"));
    }

    // =====================================================================================================
    // Actividad firmada por el usuario activo
    // =====================================================================================================

    [Fact]
    public async Task ActivityRecorder_SignsEntriesWithTheCurrentUser_AfterSwitchAndSignIn()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var hqP1 = await fx.FloorAsync(HqSiteName, HqP1Name);

        await fx.SwitchToAsync("Carlos Méndez");
        Assert.True((await sites.UpdateFloorScaleAsync(hqP1, 21)).Succeeded);
        Assert.Equal("Carlos Méndez", await LastActivityUserAsync(fx, "21 px/m"));

        Assert.True((await fx.Get<ICurrentUserService>().SignInAsync("hugo.medina", "editor")).Succeeded);
        Assert.True((await sites.UpdateFloorScaleAsync(hqP1, 23)).Succeeded);
        Assert.Equal("Hugo Medina", await LastActivityUserAsync(fx, "23 px/m"));

        await fx.SwitchToAsync("Ana Torres");
        var site = await sites.CreateSiteAsync(new SiteDraft("Sede Firmada", "C/ 1", "Madrid", "Operativo", new GeoPoint(40, -3)));
        Assert.True(site.Succeeded, site.ToString());
        await using var db = fx.CreateDbContext();
        var entries = await db.ActivityEntries.AsNoTracking().Where(e => e.Message.Contains("Sede Firmada") || e.Target == "Sede Firmada").ToListAsync();
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal("Ana Torres", e.UserName));
        Assert.DoesNotContain(await db.ActivityEntries.AsNoTracking().Where(e => e.Message.Contains("px/m")).Select(e => e.UserName).ToListAsync(), n => n == "Laura Gómez");
    }

    private static async Task<string> LastActivityUserAsync(SqliteTestFixture fx, string messageFragment)
    {
        await using var db = fx.CreateDbContext();
        var entries = await db.ActivityEntries.AsNoTracking().Where(e => e.Message.Contains(messageFragment)).ToListAsync();
        return entries.OrderByDescending(e => e.At).First().UserName;
    }
}
