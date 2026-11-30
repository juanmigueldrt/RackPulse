using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-228: persona responsable en sitio/planta/sala/equipo con herencia desde la planta.</summary>
public sealed class P3ResponsiblePersonTests
{
    [Fact]
    public async Task Site_PersistsTrimmedResponsible_NullKeeps_BlankClears_AndLengthIsCapped()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var query = fx.Get<ISiteQueryService>();

        var created = await sites.CreateSiteAsync(new SiteDraft("Sede Responsable", "C/ 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7), ResponsiblePerson: "   Marta Ruiz  "));
        Assert.True(created.Succeeded, created.ToString());
        Assert.Equal("Marta Ruiz", created.Value!.ResponsiblePerson);
        var id = created.Value.Id;
        Assert.Equal("Marta Ruiz", (await query.GetSitesAsync()).Single(s => s.Id == id).ResponsiblePerson);

        // null = conservar.
        var kept = await sites.UpdateSiteAsync(id, new SiteDraft("Sede Responsable", "C/ 2", "Madrid", "Operativo", new GeoPoint(40.4, -3.7)));
        Assert.True(kept.Succeeded, kept.ToString());
        Assert.Equal("Marta Ruiz", kept.Value!.ResponsiblePerson);
        Assert.Equal("C/ 2", kept.Value.Address);

        // Longitud máxima: se recorta a 128.
        var longName = "  " + new string('a', ResponsiblePersonResolver.MaxLength + 40) + "  ";
        var capped = await sites.UpdateSiteAsync(id, new SiteDraft("Sede Responsable", "C/ 2", "Madrid", "Operativo", new GeoPoint(40.4, -3.7), ResponsiblePerson: longName));
        Assert.True(capped.Succeeded, capped.ToString());
        Assert.Equal(ResponsiblePersonResolver.MaxLength, capped.Value!.ResponsiblePerson!.Length);

        // Espacios = borrar.
        var cleared = await sites.UpdateSiteAsync(id, new SiteDraft("Sede Responsable", "C/ 2", "Madrid", "Operativo", new GeoPoint(40.4, -3.7), ResponsiblePerson: "   "));
        Assert.True(cleared.Succeeded, cleared.ToString());
        Assert.Null(cleared.Value!.ResponsiblePerson);
        await using var db = fx.CreateDbContext();
        Assert.Null((await db.Sites.AsNoTracking().SingleAsync(s => s.Id == id.Value)).ResponsiblePerson);
    }

    [Fact]
    public async Task Floor_PersistsResponsible_AndApplyEditSemanticsOnUpdate()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, _) = await fx.NewSiteWithFloorAsync("Sede Plantas");

        var floor = await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 800, 600, 20, ResponsiblePerson: " Luis Gil "));
        Assert.True(floor.Succeeded, floor.ToString());
        Assert.Equal("Luis Gil", floor.Value!.ResponsiblePerson);
        Assert.Equal("Luis Gil", (await fx.Get<ISiteQueryService>().GetFloorsAsync(site.Id)).Single(f => f.Id == floor.Value.Id).ResponsiblePerson);

        var kept = await sites.UpdateFloorAsync(floor.Value.Id, new FloorDraft(site.Id, "P1 bis", 1, 800, 600, 20));
        Assert.True(kept.Succeeded, kept.ToString());
        Assert.Equal("Luis Gil", kept.Value!.ResponsiblePerson);
        Assert.Equal("P1 bis", kept.Value.Name);

        var changed = await sites.UpdateFloorAsync(floor.Value.Id, new FloorDraft(site.Id, "P1 bis", 1, 800, 600, 20, ResponsiblePerson: "Eva  "));
        Assert.Equal("Eva", changed.Value!.ResponsiblePerson);

        var cleared = await sites.UpdateFloorAsync(floor.Value.Id, new FloorDraft(site.Id, "P1 bis", 1, 800, 600, 20, ResponsiblePerson: ""));
        Assert.Null(cleared.Value!.ResponsiblePerson);
        await using var db = fx.CreateDbContext();
        Assert.Null((await db.Floors.AsNoTracking().SingleAsync(f => f.Id == floor.Value.Id.Value)).ResponsiblePerson);

        // La fila de Recursos refleja lo persistido.
        Assert.Null((await fx.Get<IResourceQueryService>().GetFloorRowsAsync()).Single(f => f.Id == floor.Value.Id).ResponsiblePerson);
    }

    [Fact]
    public async Task Room_InheritsFloorResponsible_OwnOverrides_ClearingReturnsToInherited()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Salas");
        Assert.True((await sites.UpdateFloorAsync(floor.Id, new FloorDraft(site.Id, "P0", 0, 800, 600, 20, ResponsiblePerson: "Luis Gil"))).Succeeded);
        Assert.True((await sites.UpdateSiteAsync(site.Id, new SiteDraft("Sede Salas", "Calle Test 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7), ResponsiblePerson: "Directora Sitio"))).Succeeded);

        var outline = Rect(100, 100, 200, 150);
        var created = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "CPD", "Técnica", outline));
        Assert.True(created.Succeeded, created.ToString());
        var room = created.Value!;
        Assert.Null(room.ResponsiblePerson);
        Assert.Equal("Luis Gil", room.EffectiveResponsiblePerson);
        Assert.True(room.IsResponsibleInherited);
        await AssertRoomAsync(fx, floor.Id, room.Id, own: null, effective: "Luis Gil");

        // Propio → sobrescribe.
        var own = await sites.UpdateRoomAsync(room.Id, new RoomDraft(floor.Id, "CPD", "Técnica", outline, ResponsiblePerson: "  Ana Torres "));
        Assert.True(own.Succeeded, own.ToString());
        Assert.Equal("Ana Torres", own.Value!.ResponsiblePerson);
        Assert.Equal("Ana Torres", own.Value.EffectiveResponsiblePerson);
        Assert.False(own.Value.IsResponsibleInherited);
        await AssertRoomAsync(fx, floor.Id, room.Id, own: "Ana Torres", effective: "Ana Torres");

        // null en la edición conserva el propio.
        var kept = await sites.UpdateRoomAsync(room.Id, new RoomDraft(floor.Id, "CPD 2", "Técnica", outline));
        Assert.True(kept.Succeeded, kept.ToString());
        Assert.Equal("Ana Torres", kept.Value!.ResponsiblePerson);

        // Limpiar → vuelve a heredar de la planta.
        var cleared = await sites.UpdateRoomAsync(room.Id, new RoomDraft(floor.Id, "CPD 2", "Técnica", outline, ResponsiblePerson: " "));
        Assert.True(cleared.Succeeded, cleared.ToString());
        Assert.Null(cleared.Value!.ResponsiblePerson);
        Assert.Equal("Luis Gil", cleared.Value.EffectiveResponsiblePerson);
        await AssertRoomAsync(fx, floor.Id, room.Id, own: null, effective: "Luis Gil");

        // Planta sin responsable → sala sin responsable (no sube al sitio).
        Assert.True((await sites.UpdateFloorAsync(floor.Id, new FloorDraft(site.Id, "P0", 0, 800, 600, 20, ResponsiblePerson: ""))).Succeeded);
        await AssertRoomAsync(fx, floor.Id, room.Id, own: null, effective: null);
    }

    [Fact]
    public async Task Device_InheritsFromFloorOfItsRack_NotFromRoomOrSite_AndEditSemantics()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Equipos");
        Assert.True((await sites.UpdateSiteAsync(site.Id, new SiteDraft("Sede Equipos", "Calle Test 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7), ResponsiblePerson: "Directora Sitio"))).Succeeded);
        Assert.True((await sites.UpdateFloorAsync(floor.Id, new FloorDraft(site.Id, "P0", 0, 800, 600, 20, ResponsiblePerson: "Luis Gil"))).Succeeded);
        Assert.True((await sites.CreateRoomAsync(new RoomDraft(floor.Id, "CPD", "Técnica", Rect(50, 50, 300, 300), ResponsiblePerson: "Jefa de Sala"))).Succeeded);

        var placedRack = (await racks.CreateRackAsync(new CreateRackCommand("RACK-RESP", "P0", 24, floor.Id, new PlanPoint(100, 100)))).Value!;
        var looseRack = (await racks.CreateRackAsync(new CreateRackCommand("RACK-RESP-SUELTO", "Almacén", 12))).Value!;

        var inherited = await racks.CreateDeviceAsync(new CreateDeviceCommand(placedRack.Id, DeviceKind.Switch, 1, Name: "SW-RESP-01"));
        Assert.True(inherited.Succeeded, inherited.ToString());
        Assert.Null(inherited.Value!.ResponsiblePerson);
        Assert.Equal("Luis Gil", inherited.Value.EffectiveResponsiblePerson); // planta, no sala ni sitio
        Assert.True(inherited.Value.IsResponsibleInherited);

        var own = await racks.CreateDeviceAsync(new CreateDeviceCommand(placedRack.Id, DeviceKind.Server, 3, Name: "SRV-RESP-01", ResponsiblePerson: "  Pedro  "));
        Assert.True(own.Succeeded, own.ToString());
        Assert.Equal("Pedro", own.Value!.ResponsiblePerson);
        Assert.Equal("Pedro", own.Value.EffectiveResponsiblePerson);
        Assert.False(own.Value.IsResponsibleInherited);

        var loose = await racks.CreateDeviceAsync(new CreateDeviceCommand(looseRack.Id, DeviceKind.Switch, 1, Name: "SW-SUELTO-01"));
        Assert.True(loose.Succeeded, loose.ToString());
        Assert.Null(loose.Value!.EffectiveResponsiblePerson); // rack sin planta: no hereda
        Assert.False(loose.Value.IsResponsibleInherited);

        // DTOs de SqliteRackQueryService y SqliteResourceQueryService.
        var detail = (await fx.Get<IRackQueryService>().GetRackAsync(placedRack.Id))!;
        Assert.Equal((null, "Luis Gil", true), Triple(detail.Devices.Single(d => d.Name == "SW-RESP-01")));
        Assert.Equal(("Pedro", "Pedro", false), Triple(detail.Devices.Single(d => d.Name == "SRV-RESP-01")));
        Assert.Equal((null, null, false), Triple((await fx.Get<IRackQueryService>().GetRackAsync(looseRack.Id))!.Devices.Single()));
        var rows = await fx.Get<IResourceQueryService>().GetDeviceRowsAsync();
        Assert.Equal("Luis Gil", rows.Single(r => r.Name == "SW-RESP-01").EffectiveResponsiblePerson);
        Assert.Null(rows.Single(r => r.Name == "SW-RESP-01").ResponsiblePerson);
        Assert.Equal("Pedro", rows.Single(r => r.Name == "SRV-RESP-01").ResponsiblePerson);
        Assert.Null(rows.Single(r => r.Name == "SW-SUELTO-01").EffectiveResponsiblePerson);

        // Edición: null conserva, espacios borran (vuelve a heredar), texto se recorta.
        var device = own.Value;
        var kept = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(device.Id, device.Name, device.Model, device.PositionU, device.HeightU));
        Assert.True(kept.Succeeded, kept.ToString());
        Assert.Equal("Pedro", kept.Value!.ResponsiblePerson);
        var cleared = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(device.Id, device.Name, device.Model, device.PositionU, device.HeightU, ResponsiblePerson: "   "));
        Assert.True(cleared.Succeeded, cleared.ToString());
        Assert.Null(cleared.Value!.ResponsiblePerson);
        Assert.Equal("Luis Gil", cleared.Value.EffectiveResponsiblePerson);
        var renamed = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(device.Id, device.Name, device.Model, device.PositionU, device.HeightU, ResponsiblePerson: "\tMarta\t"));
        Assert.Equal("Marta", renamed.Value!.ResponsiblePerson);
        await using (var db = fx.CreateDbContext())
            Assert.Equal("Marta", (await db.Devices.AsNoTracking().SingleAsync(d => d.Id == device.Id.Value)).ResponsiblePerson);

        // Planta vacía → sin responsable (no sube al sitio aunque el sitio tenga uno).
        Assert.True((await fx.Get<ISiteCommandService>().UpdateFloorAsync(floor.Id, new FloorDraft(site.Id, "P0", 0, 800, 600, 20, ResponsiblePerson: ""))).Succeeded);
        var after = (await fx.Get<IRackQueryService>().GetRackAsync(placedRack.Id))!;
        Assert.Equal((null, null, false), Triple(after.Devices.Single(d => d.Name == "SW-RESP-01")));
        Assert.Null((await fx.Get<IResourceQueryService>().GetDeviceRowsAsync()).Single(r => r.Name == "SW-RESP-01").EffectiveResponsiblePerson);
    }

    [Fact]
    public async Task SiteQueryAndResourceRows_ExposeOwnAndEffectiveResponsibles()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede DTO");
        Assert.True((await sites.UpdateSiteAsync(site.Id, new SiteDraft("Sede DTO", "Calle Test 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7), ResponsiblePerson: "Sitio Resp"))).Succeeded);
        Assert.True((await sites.UpdateFloorAsync(floor.Id, new FloorDraft(site.Id, "P0", 0, 800, 600, 20, ResponsiblePerson: "Planta Resp"))).Succeeded);
        var heredada = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Heredada", "Oficina", Rect(0, 0, 100, 100)))).Value!;
        var propia = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Propia", "Oficina", Rect(200, 200, 100, 100), "Sala Resp"))).Value!;

        Assert.Equal("Sitio Resp", (await fx.Get<ISiteQueryService>().GetSitesAsync()).Single(s => s.Id == site.Id).ResponsiblePerson);
        Assert.Equal("Planta Resp", (await fx.Get<ISiteQueryService>().GetFloorsAsync(site.Id)).Single().ResponsiblePerson);

        var plan = (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!;
        var planHeredada = plan.Rooms.Single(r => r.Id == heredada.Id);
        Assert.True(planHeredada.IsResponsibleInherited);
        Assert.Equal("Planta Resp", planHeredada.EffectiveResponsiblePerson);
        Assert.Equal("Sala Resp", plan.Rooms.Single(r => r.Id == propia.Id).EffectiveResponsiblePerson);

        var floorRow = (await fx.Get<IResourceQueryService>().GetFloorRowsAsync()).Single(f => f.Id == floor.Id);
        Assert.Equal("Planta Resp", floorRow.ResponsiblePerson);
        var roomRows = await fx.Get<IResourceQueryService>().GetRoomRowsAsync();
        var rowHeredada = roomRows.Single(r => r.Id == heredada.Id);
        Assert.Null(rowHeredada.ResponsiblePerson);
        Assert.Equal("Planta Resp", rowHeredada.EffectiveResponsiblePerson);
        var rowPropia = roomRows.Single(r => r.Id == propia.Id);
        Assert.Equal(("Sala Resp", "Sala Resp"), (rowPropia.ResponsiblePerson, rowPropia.EffectiveResponsiblePerson));
    }

    private static (string? Own, string? Effective, bool Inherited) Triple(RackDeviceDto d)
        => (d.ResponsiblePerson, d.EffectiveResponsiblePerson, d.IsResponsibleInherited);

    private static async Task AssertRoomAsync(SqliteTestFixture fx, FloorId floor, RoomId room, string? own, string? effective)
    {
        await using (var db = fx.CreateDbContext())
            Assert.Equal(own, (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == room.Value)).ResponsiblePerson);
        var dto = (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor))!.Rooms.Single(r => r.Id == room);
        Assert.Equal(own, dto.ResponsiblePerson);
        Assert.Equal(effective, dto.EffectiveResponsiblePerson);
        Assert.Equal(own is null && effective is not null, dto.IsResponsibleInherited);
        var row = (await fx.Get<IResourceQueryService>().GetRoomRowsAsync()).Single(r => r.Id == room);
        Assert.Equal(own, row.ResponsiblePerson);
        Assert.Equal(effective, row.EffectiveResponsiblePerson);
    }
}
