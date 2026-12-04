using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-255 — exportación CSV/JSON ampliada, mover rack/equipo/roseta/proyecto y protecciones destructivas.</summary>
public sealed class Orc255BackendCrudMoveTests
{
    private static async Task<SqliteTestFixture> SignedInAsync()
    {
        var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        return fx;
    }

    private static async Task<RackSummaryDto> NewRackAsync(SqliteTestFixture fx, string name, int heightU = 12)
    {
        var r = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand(name, "Test", heightU));
        Assert.True(r.Succeeded, r.ToString());
        return r.Value!;
    }

    private static async Task<RackDeviceDto> NewDeviceAsync(SqliteTestFixture fx, RackId rack, int u, int h, string name)
    {
        var r = await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack, DeviceKind.Switch, u, h, name));
        Assert.True(r.Succeeded, r.ToString());
        return r.Value!;
    }

    // ------------------------------------------------------------------ CSV

    [Theory]
    [InlineData(CsvExportEntityKind.Endpoints)]
    [InlineData(CsvExportEntityKind.Outlets)]
    [InlineData(CsvExportEntityKind.Projects)]
    [InlineData(CsvExportEntityKind.Templates)]
    [InlineData(CsvExportEntityKind.Organizations)]
    [InlineData(CsvExportEntityKind.Sites)]
    public async Task Csv_NewKinds_ExportWithHeadersAndBom(CsvExportEntityKind kind)
    {
        await using var fx = await SignedInAsync();
        var result = await fx.Get<ICsvExportService>().ExportAsync(kind);
        Assert.Equal(Utf8Bom, result.Content.Take(3).ToArray());
        var rows = ParseCsv(result.Content);
        Assert.True(rows.Count >= 1);
        Assert.All(rows.Skip(1), r => Assert.Equal(rows[0].Count, r.Count));
        Assert.Equal(rows.Count - 1, result.RowCount);
    }

    [Fact]
    public async Task Csv_OutletsEndpointsProjects_RespectOrganizationScope()
    {
        await using var fx = await SignedInAsync();
        var org = await fx.NewOrganizationAsync("Org Aislada");
        var csv = fx.Get<ICsvExportService>();
        var demoOutlets = (await csv.ExportAsync(CsvExportEntityKind.Outlets)).RowCount;
        var demoEndpoints = (await csv.ExportAsync(CsvExportEntityKind.Endpoints)).RowCount;
        var demoProjects = (await csv.ExportAsync(CsvExportEntityKind.Projects)).RowCount;
        Assert.True(demoOutlets > 0 && demoProjects > 0);

        await fx.SwitchOrganizationAsync(org.Id);
        Assert.Equal(0, (await csv.ExportAsync(CsvExportEntityKind.Outlets)).RowCount);
        Assert.Equal(0, (await csv.ExportAsync(CsvExportEntityKind.Endpoints)).RowCount);
        Assert.Equal(0, (await csv.ExportAsync(CsvExportEntityKind.Projects)).RowCount);
        Assert.Equal(0, (await csv.ExportAsync(CsvExportEntityKind.Sites)).RowCount);
        // La librería de plantillas es común a todas las organizaciones.
        Assert.True((await csv.ExportAsync(CsvExportEntityKind.Templates)).RowCount > 0);

        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Org Aislada");
        var outlet = await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-ORG-1", "P0", FloorId: floor.Id));
        Assert.True(outlet.Succeeded, outlet.ToString());
        var rows = ParseCsv((await csv.ExportAsync(CsvExportEntityKind.Outlets)).Content);
        Assert.Equal("RJ-ORG-1", Assert.Single(rows.Skip(1))[0]);
        Assert.Equal(1, (await csv.ExportAsync(CsvExportEntityKind.Sites)).RowCount);
    }

    // ------------------------------------------------------------------ JSON

    [Fact]
    public async Task Json_Templates_RoundTrip_AndInvalidInputRejected()
    {
        await using var fx = await SignedInAsync();
        var json = fx.Get<IJsonExportService>();
        var library = fx.Get<IDeviceLibraryService>();
        var before = await library.GetTemplatesAsync();
        var original = before.First(t => t.Ports.Count > 0);

        var single = await json.ExportEntityAsync(JsonExportKind.Templates, original.Id.Value);
        Assert.NotNull(single);
        Assert.Equal(1, single!.ItemCount);

        // Borrar y volver a importar: reaparece con los mismos puertos.
        await library.DeleteTemplateAsync(original.Id);
        Assert.Null(await library.GetTemplateAsync(original.Id));
        var imported = await json.ImportTemplatesAsync(single.Content);
        Assert.True(imported.Succeeded, imported.ToString());
        Assert.Equal(1, imported.Value);
        var restored = (await library.GetTemplatesAsync()).Single(t => t.Vendor == original.Vendor && t.Model == original.Model);
        Assert.Equal(original.HeightU, restored.HeightU);
        Assert.Equal(original.Kind, restored.Kind);
        Assert.Equal(original.Ports.Count, restored.Ports.Count);

        // Reimportar el catálogo completo actualiza sin duplicar.
        var catalog = await json.ExportListAsync(JsonExportKind.Templates);
        var again = await json.ImportTemplatesAsync(catalog.Content);
        Assert.True(again.Succeeded, again.ToString());
        Assert.Equal((await library.GetTemplatesAsync()).Count, (await library.GetTemplatesAsync()).Select(t => (t.Vendor, t.Model)).Distinct().Count());
        Assert.Contains((await fx.ActivityMessagesAsync()), m => m.Contains("Plantillas importadas"));

        // Entrada inválida: no JSON, formato ajeno, altura fuera de rango, puertos repetidos.
        AssertFails(await json.ImportTemplatesAsync(Encoding.UTF8.GetBytes("no es json")), CommandErrorCode.InvalidInput);
        AssertFails(await json.ImportTemplatesAsync(Encoding.UTF8.GetBytes("{\"format\":\"otro\",\"version\":1,\"templates\":[]}")), CommandErrorCode.InvalidInput);
        const string bad = "{\"format\":\"rackpulse.templates\",\"version\":1,\"templates\":[{\"vendor\":\"V\",\"model\":\"M\",\"kind\":\"Switch\",\"heightU\":99,\"depthMm\":1,\"powerWatts\":1,\"ports\":[]}]}";
        AssertFails(await json.ImportTemplatesAsync(Encoding.UTF8.GetBytes(bad)), CommandErrorCode.InvalidInput);
        const string dup = "{\"format\":\"rackpulse.templates\",\"version\":1,\"templates\":[{\"vendor\":\"V\",\"model\":\"M\",\"kind\":\"Switch\",\"heightU\":1,\"depthMm\":1,\"powerWatts\":1,\"ports\":[{\"number\":1,\"medium\":\"Rj45\",\"face\":\"Front\"},{\"number\":1,\"medium\":\"Rj45\",\"face\":\"Front\"}]}]}";
        AssertFails(await json.ImportTemplatesAsync(Encoding.UTF8.GetBytes(dup)), CommandErrorCode.InvalidInput);
        Assert.DoesNotContain(await library.GetTemplatesAsync(), t => t.Vendor == "V");
    }

    [Fact]
    public async Task Json_UsersProjectsActivity_Export_WithoutSecrets()
    {
        await using var fx = await SignedInAsync();
        var json = fx.Get<IJsonExportService>();
        foreach (var kind in new[] { JsonExportKind.Users, JsonExportKind.Projects, JsonExportKind.ActivityLog })
        {
            var file = await json.ExportListAsync(kind);
            using var doc = JsonDocument.Parse(file.Content);
            Assert.Equal("rackpulse." + kind.ToString().ToLowerInvariant(), doc.RootElement.GetProperty("format").GetString());
            Assert.DoesNotContain("passwordHash", System.Text.Encoding.UTF8.GetString(file.Content), StringComparison.OrdinalIgnoreCase);
        }

        Assert.True((await json.ExportListAsync(JsonExportKind.Users)).ItemCount >= 1);
    }

    [Fact]
    public async Task Json_Entities_AreScopedByOrganization()
    {
        await using var fx = await SignedInAsync();
        var json = fx.Get<IJsonExportService>();
        var rack = await NewRackAsync(fx, "RACK-JSON");
        var file = await json.ExportEntityAsync(JsonExportKind.Racks, rack.Id.Value);
        Assert.NotNull(file);
        using (var doc = JsonDocument.Parse(file!.Content))
            Assert.Equal("RACK-JSON", doc.RootElement.GetProperty("items")[0].GetProperty("name").GetString());
        foreach (var kind in new[] { JsonExportKind.Sites, JsonExportKind.Floors, JsonExportKind.Outlets, JsonExportKind.Endpoints, JsonExportKind.Networks, JsonExportKind.Wlans, JsonExportKind.Organizations })
            JsonDocument.Parse((await json.ExportListAsync(kind)).Content).Dispose();

        var org = await fx.NewOrganizationAsync("Org JSON");
        await fx.SwitchOrganizationAsync(org.Id);
        Assert.Null(await json.ExportEntityAsync(JsonExportKind.Racks, rack.Id.Value));
        Assert.Equal(0, (await json.ExportListAsync(JsonExportKind.Sites)).ItemCount);
    }

    // ------------------------------------------------------------------ mover rack

    [Fact]
    public async Task MoveRack_SameFloor_KeepsPlanCoordinates_DifferentFloor_ClearsThem_CrossOrgRejected()
    {
        await using var fx = await SignedInAsync();
        var sites = fx.Get<ISiteCommandService>();
        var moves = fx.Get<IHierarchyMoveService>();
        var (site, p0) = await fx.NewSiteWithFloorAsync("Sede Mover Rack");
        var p1 = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 800, 600, 20))).Value!;
        var a = (await sites.CreateRoomAsync(new RoomDraft(p0.Id, "Sala A", "Técnica", Rect(0, 0, 300, 300)))).Value!;
        var b = (await sites.CreateRoomAsync(new RoomDraft(p0.Id, "Sala B", "Técnica", Rect(400, 0, 300, 300)))).Value!;
        var c = (await sites.CreateRoomAsync(new RoomDraft(p1.Id, "Sala C", "Técnica", Rect(0, 0, 300, 300)))).Value!;
        var rack = await NewRackAsync(fx, "RACK-MV");
        Assert.True((await sites.PlaceRackAsync(p0.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(100, 100), 0))).Succeeded);

        // Misma planta: RoomId cambia, coordenadas se conservan.
        var sameFloor = await moves.MoveRackToRoomAsync(rack.Id, b.Id);
        Assert.True(sameFloor.Succeeded, sameFloor.ToString());
        await using (var db = fx.CreateDbContext())
        {
            var r = await db.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value);
            Assert.Equal(b.Id.Value, r.RoomId);
            Assert.Equal(p0.Id.Value, r.FloorId);
            Assert.NotNull(r.PlanX);
        }
        Assert.Equal(HierarchyMoveErrorCode.SameParent, (await moves.MoveRackToRoomAsync(rack.Id, b.Id)).ErrorCode);

        // Otra planta: se limpia la posición del plano anterior.
        var otherFloor = await moves.MoveRackToRoomAsync(rack.Id, c.Id);
        Assert.True(otherFloor.Succeeded, otherFloor.ToString());
        await using (var db = fx.CreateDbContext())
        {
            var r = await db.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value);
            Assert.Equal(p1.Id.Value, r.FloorId);
            Assert.Equal(c.Id.Value, r.RoomId);
            Assert.Null(r.PlanX);
            Assert.Null(r.PlanY);
        }
        Assert.Contains(await fx.ActivityMessagesAsync(), m => m.Contains("Rack movido"));

        // Otra organización: rechazado, sin cambios.
        var org = await fx.NewOrganizationAsync("Org Destino");
        await fx.SwitchOrganizationAsync(org.Id);
        var (_, foreignFloor) = await fx.NewSiteWithFloorAsync("Sede Ajena");
        var foreignRoom = (await sites.CreateRoomAsync(new RoomDraft(foreignFloor.Id, "Sala X", "Técnica", Rect(0, 0, 100, 100)))).Value!;
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        AssertFails(await moves.MoveRackToRoomAsync(rack.Id, foreignRoom.Id), HierarchyMoveErrorCode.CrossOrganization);
        AssertFails(await moves.MoveRackToRoomAsync(rack.Id, new RoomId(Guid.NewGuid())), CommandErrorCode.NotFound);
        await using var check = fx.CreateDbContext();
        Assert.Equal(c.Id.Value, (await check.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value)).RoomId);
    }

    [Fact]
    public async Task MoveOutlet_OtherFloor_ClearsPlanPosition()
    {
        await using var fx = await SignedInAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, p0) = await fx.NewSiteWithFloorAsync("Sede Mover Roseta");
        var p1 = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 800, 600, 20))).Value!;
        var room = (await sites.CreateRoomAsync(new RoomDraft(p1.Id, "Oficina", "Oficina", Rect(0, 0, 300, 300)))).Value!;
        var outlet = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-MV-1", "P0"))).Value!;
        Assert.True((await sites.PlaceOutletAsync(p0.Id, outlet.Id, new PlanPoint(100, 100))).Succeeded);

        var moved = await fx.Get<IHierarchyMoveService>().MoveOutletToRoomAsync(outlet.Id, room.Id);
        Assert.True(moved.Succeeded, moved.ToString());
        await using var db = fx.CreateDbContext();
        var o = await db.Outlets.AsNoTracking().SingleAsync(x => x.Id == outlet.Id.Value);
        Assert.Equal(p1.Id.Value, o.FloorId);
        Assert.Equal(room.Id.Value, o.RoomId);
        Assert.Null(o.PlanX);
    }

    // ------------------------------------------------------------------ mover equipo

    [Fact]
    public async Task MoveDevice_FreeU_Ok_Collision_OutOfRange_CrossOrg_Rejected()
    {
        await using var fx = await SignedInAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        var src = await NewRackAsync(fx, "RACK-SRC", 10);
        var dst = await NewRackAsync(fx, "RACK-DST", 6);
        var dev = await NewDeviceAsync(fx, src.Id, 1, 2, "SW-MOVE");
        await NewDeviceAsync(fx, dst.Id, 3, 2, "SW-FIJO"); // ocupa U3–U4 en destino
        int portCount;
        await using (var pdb = fx.CreateDbContext()) portCount = await pdb.Ports.CountAsync(p => p.DeviceId == dev.Id.Value);
        Assert.True(portCount > 0);

        // Colisión (U2–U3 pisa U3).
        AssertFails(await moves.MoveDeviceToRackAsync(dev.Id, dst.Id, 2), CommandErrorCode.Conflict);
        // Fuera de rango (U5–U6 cabe; U6–U7 no) y U0.
        AssertFails(await moves.MoveDeviceToRackAsync(dev.Id, dst.Id, 6), HierarchyMoveErrorCode.OutOfRackRange);
        AssertFails(await moves.MoveDeviceToRackAsync(dev.Id, dst.Id, 0), HierarchyMoveErrorCode.OutOfRackRange);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(src.Id.Value, (await db.Devices.AsNoTracking().SingleAsync(d => d.Id == dev.Id.Value)).RackId);

        // U libre: OK; puertos intactos.
        var ok = await moves.MoveDeviceToRackAsync(dev.Id, dst.Id, 5);
        Assert.True(ok.Succeeded, ok.ToString());
        await using (var db = fx.CreateDbContext())
        {
            var d = await db.Devices.AsNoTracking().SingleAsync(x => x.Id == dev.Id.Value);
            Assert.Equal(dst.Id.Value, d.RackId);
            Assert.Equal(5, d.PositionU);
            Assert.Equal(portCount, await db.Ports.CountAsync(p => p.DeviceId == d.Id));
        }
        Assert.Equal(HierarchyMoveErrorCode.SameParent, (await moves.MoveDeviceToRackAsync(dev.Id, dst.Id, 5)).ErrorCode);

        // Otra organización.
        var org = await fx.NewOrganizationAsync("Org Equipos");
        await fx.SwitchOrganizationAsync(org.Id);
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Equipos");
        var foreign = await NewRackAsync(fx, "RACK-AJENO");
        var place = await fx.Get<ISiteCommandService>().PlaceRackAsync(floor.Id, new RackPlacementDto(foreign.Id, foreign.Name, new PlanPoint(50, 50), 0));
        Assert.True(place.Succeeded, place.ToString());
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        AssertFails(await moves.MoveDeviceToRackAsync(dev.Id, foreign.Id, 1), HierarchyMoveErrorCode.CrossOrganization);
    }

    [Fact]
    public async Task MoveProject_ToOtherOrganization_UnlinksForeignSites()
    {
        await using var fx = await SignedInAsync();
        var projects = fx.Get<IProjectCommandService>();
        var (site, _) = await fx.NewSiteWithFloorAsync("Sede Proyecto");
        var saved = (await projects.SaveProjectAsync(new ProjectDto(new ProjectId(Guid.Empty), "", "Proyecto Mover", "Cliente", new[] { site.Id },
            Array.Empty<RackId>(), new DateOnly(2026, 12, 3), "Borrador"))).Value!;
        var org = await fx.NewOrganizationAsync("Org Proyecto");
        var moves = fx.Get<IHierarchyMoveService>();

        AssertFails(await moves.MoveProjectToOrganizationAsync(saved.Id, OrganizationDefaults.DefaultOrganizationId), HierarchyMoveErrorCode.SameParent);
        var moved = await moves.MoveProjectToOrganizationAsync(saved.Id, org.Id);
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal(1, moved.Value!.ElementsUnplaced); // el local sigue en la organización de origen
        await using var db = fx.CreateDbContext();
        var p = await db.Projects.AsNoTracking().Include(x => x.Sites).SingleAsync(x => x.Id == saved.Id.Value);
        Assert.Equal(org.Id.Value, p.OrganizationId);
        Assert.Empty(p.Sites);
    }

    // ------------------------------------------------------------------ protecciones destructivas

    [Fact]
    public async Task DestructiveProtections_DefaultOrganization_ActiveOrganization_DefaultRoom_LastAdmin()
    {
        await using var fx = await SignedInAsync();
        var orgs = fx.Get<IOrganizationService>();
        AssertFails(await orgs.DeleteOrganizationAsync(OrganizationDefaults.DefaultOrganizationId), CommandErrorCode.InvalidInput);
        var beta = await fx.NewOrganizationAsync("Org Activa");
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.True((await orgs.DeleteOrganizationAsync(beta.Id)).Succeeded); // ORC-269: se permite borrar la org activa

        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede DEFAULT");
        var sites = fx.Get<ISiteCommandService>();
        var def = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!;
        Assert.Equal(CommandErrorCode.InUse, (await sites.DeleteRoomAsync(def.Id)).ErrorCode);

        var users = fx.Get<IUserCommandService>();
        var directory = fx.Get<IUserDirectoryService>();
        foreach (var u in (await directory.GetUsersAsync()).Where(u => u.Active && u.Role is UserRole.Owner or UserRole.Admin))
            _ = await users.DeactivateUserAsync(u.Id);
        Assert.Contains(await directory.GetUsersAsync(), u => u.Active && u.Role is UserRole.Owner or UserRole.Admin);
    }
}
