using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;

namespace RackPulse.Tests;

/// <summary>P1 · ORC-211 (inventario de equipos) y ORC-207 (alta de Sitio / Planta / Sala).</summary>
public sealed class P1InventoryAndSitesTests
{
    private static readonly DeviceInventoryDto FullInventory =
        new("Ubiquiti", "UBNT-SN-0042", new DateOnly(2024, 3, 10), new DateOnly(2024, 4, 2));

    // =====================================================================================================
    // ORC-211 · Inventario
    // =====================================================================================================

    [Fact]
    public async Task CreateDevice_WithInventory_PersistsInSqlite_AndIsReadInRackDetailAndResources()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var rackId = await fx.RackAsync("RACK-CPD-01");

        var created = await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 5, 1,
            "SW-ORC211-A", "USW-Pro-24", PortProfile: DevicePortProfile.Switch24, Inventory: FullInventory));
        Assert.True(created.Succeeded, created.ToString());

        // Bug de Fabricante corregido: no se concatena en el modelo.
        Assert.Equal("USW-Pro-24", created.Value!.Model);
        Assert.Equal(FullInventory, created.Value.Inventory);

        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == created.Value.Id.Value);
            Assert.Equal("USW-Pro-24", row.Model);
            Assert.Equal("Ubiquiti", row.Manufacturer);
            Assert.Equal("UBNT-SN-0042", row.SerialNumber);
            Assert.Equal(new DateOnly(2024, 3, 10), row.PurchaseDate);
            Assert.Equal(new DateOnly(2024, 4, 2), row.CommissionDate);
        }

        var detail = await fx.Get<IRackQueryService>().GetRackAsync(rackId);
        var device = Assert.Single(detail!.Devices, d => d.Id == created.Value.Id);
        Assert.Equal(FullInventory, device.Inventory);
        Assert.Equal("USW-Pro-24", device.Model);

        var resource = Assert.Single(await fx.Get<IResourceQueryService>().GetDeviceRowsAsync(), r => r.Id == created.Value.Id);
        Assert.Equal("Ubiquiti", resource.Manufacturer);
        Assert.Equal("UBNT-SN-0042", resource.SerialNumber);
        Assert.Equal(new DateOnly(2024, 3, 10), resource.PurchaseDate);
        Assert.Equal(new DateOnly(2024, 4, 2), resource.CommissionDate);
        Assert.Equal("USW-Pro-24", resource.Model);
        Assert.Equal("RACK-CPD-01", resource.RackName);
    }

    [Fact]
    public async Task CreateDevice_FromTemplateWithoutInventory_InheritsVendor_AndExplicitManufacturerWins()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var racks = fx.Get<IRackCommandService>();
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var template = (await fx.Get<IDeviceLibraryService>().GetTemplatesAsync()).First(t => t.Kind == DeviceKind.Switch && t.HeightU == 1);

        var inherited = await racks.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 6, 1, "SW-TPL-INH", TemplateId: template.Id, Inventory: null));
        Assert.True(inherited.Succeeded, inherited.ToString());
        Assert.Equal(template.Vendor, inherited.Value!.Inventory!.Manufacturer);
        Assert.Null(inherited.Value.Inventory.SerialNumber);

        // Plantilla + fabricante y modelo explícitos: el modelo se guarda tal cual, el fabricante en su columna.
        var explicitMaker = await racks.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 7, 1, "SW-TPL-EXP", "Modelo Propio",
            TemplateId: template.Id, Inventory: new DeviceInventoryDto("Fabricante Propio")));
        Assert.True(explicitMaker.Succeeded, explicitMaker.ToString());
        Assert.Equal("Modelo Propio", explicitMaker.Value!.Model);
        Assert.DoesNotContain("Fabricante Propio", explicitMaker.Value.Model);

        await using var db = fx.CreateDbContext();
        var rows = await db.Devices.AsNoTracking().Where(d => d.Name.StartsWith("SW-TPL-")).ToDictionaryAsync(d => d.Name);
        Assert.Equal(template.Vendor, rows["SW-TPL-INH"].Manufacturer);
        Assert.Equal("Fabricante Propio", rows["SW-TPL-EXP"].Manufacturer);
        Assert.Equal("Modelo Propio", rows["SW-TPL-EXP"].Model);
    }

    [Fact]
    public async Task UpdateDevice_WithInventoryReplacesAllFourFields_WithoutInventoryKeepsThem()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var racks = fx.Get<IRackCommandService>();
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var created = (await racks.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 5, 1, "SW-UPD-INV", "Modelo A",
            PortProfile: DevicePortProfile.Switch24, Inventory: FullInventory))).Value!;

        // Inventory == null: se conservan los 4 campos aunque cambien nombre y modelo.
        var kept = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(created.Id, "SW-UPD-INV-2", "Modelo B", 5, 1, Inventory: null));
        Assert.True(kept.Succeeded, kept.ToString());
        Assert.Equal("Modelo B", kept.Value!.Model);
        Assert.Equal(FullInventory, kept.Value.Inventory);

        // Inventory != null: se sustituyen los 4 (incluido limpiar fechas a null).
        var replacement = new DeviceInventoryDto("HPE Aruba", "CN-ARUBA-77", null, null);
        var replaced = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(created.Id, "SW-UPD-INV-2", "Modelo B", 5, 1, Inventory: replacement));
        Assert.True(replaced.Succeeded, replaced.ToString());
        Assert.Equal(replacement, replaced.Value!.Inventory);

        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == created.Id.Value);
            Assert.Equal("HPE Aruba", row.Manufacturer);
            Assert.Equal("CN-ARUBA-77", row.SerialNumber);
            Assert.Null(row.PurchaseDate);
            Assert.Null(row.CommissionDate);
        }

        // Nuevas fechas tras haberlas limpiado.
        var redated = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(created.Id, "SW-UPD-INV-2", "Modelo B", 5, 1,
            Inventory: replacement with { PurchaseDate = new DateOnly(2026, 1, 1), CommissionDate = new DateOnly(2026, 2, 1) }));
        Assert.Equal(new DateOnly(2026, 2, 1), redated.Value!.Inventory!.CommissionDate);
        var resource = Assert.Single(await fx.Get<IResourceQueryService>().GetDeviceRowsAsync(), r => r.Id == created.Id);
        Assert.Equal(new DateOnly(2026, 1, 1), resource.PurchaseDate);
    }

    [Fact]
    public async Task JsonRoundTrip_PreservesDeviceInventory()
    {
        await using var source = await SqliteTestFixture.CreateAsync();
        var rackId = await source.RackAsync("RACK-CPD-01");
        var created = (await source.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 5, 1,
            "SW-JSON-INV", "Modelo JSON", PortProfile: DevicePortProfile.Switch24, Inventory: FullInventory))).Value!;
        var noDates = (await source.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 6, 1,
            "SW-JSON-NODATES", "Modelo JSON", PortProfile: DevicePortProfile.Switch24, Inventory: new DeviceInventoryDto("Netgear")))).Value!;

        var json = await source.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();
        Assert.Contains("UBNT-SN-0042", json);

        await using var target = await SqliteTestFixture.CreateAsync(seed: false);
        var applied = await target.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(applied.Succeeded, applied.ErrorMessage);

        await using var db = target.CreateDbContext();
        var row = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == created.Id.Value);
        Assert.Equal("Modelo JSON", row.Model);
        Assert.Equal("Ubiquiti", row.Manufacturer);
        Assert.Equal("UBNT-SN-0042", row.SerialNumber);
        Assert.Equal(new DateOnly(2024, 3, 10), row.PurchaseDate);
        Assert.Equal(new DateOnly(2024, 4, 2), row.CommissionDate);

        var bare = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == noDates.Id.Value);
        Assert.Equal("Netgear", bare.Manufacturer);
        Assert.Null(bare.SerialNumber);
        Assert.Null(bare.PurchaseDate);
        Assert.Null(bare.CommissionDate);

        // Re-exportar desde el destino produce el mismo inventario.
        var reexported = await target.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();
        Assert.Contains("UBNT-SN-0042", reexported);
        Assert.Contains("2024-04-02", reexported);
    }

    // =====================================================================================================
    // ORC-207 · Alta de Sitio / Planta / Sala
    // =====================================================================================================

    [Fact]
    public async Task CreateSite_And_CreateFloor_PersistAndCreateDefaultRoomAccessibleFromPlan()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var query = fx.Get<ISiteQueryService>();

        var site = await sites.CreateSiteAsync(new SiteDraft("Sede Cádiz", "Avenida del Puerto 3", "Cádiz", "Operativo", new GeoPoint(36.53, -6.29), "Nota"));
        Assert.True(site.Succeeded, site.ToString());
        var listed = Assert.Single(await query.GetSitesAsync(), s => s.Id == site.Value!.Id);
        Assert.Equal("Cádiz", listed.City);
        Assert.Equal(0, listed.FloorCount);

        var p0 = await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0 · Muelle", 0, 1000, 700, 25));
        var p1 = await sites.CreateFloorAsync(new FloorDraft(site.Value.Id, "P1 · Oficinas", 1, 1000, 700, 25));
        Assert.True(p0.Succeeded, p0.ToString());
        Assert.True(p1.Succeeded, p1.ToString());
        Assert.True((await sites.CreateFloorAsync(new FloorDraft(site.Value.Id, "Repetida", 0, 1000, 700, 25))).Failed); // nivel duplicado
        Assert.True((await sites.CreateFloorAsync(new FloorDraft(site.Value.Id, " ", 5, 1000, 700, 25))).Failed);       // sin nombre

        Assert.Equal(new[] { "P0 · Muelle", "P1 · Oficinas" }, (await query.GetFloorsAsync(site.Value.Id)).OrderBy(f => f.Level).Select(f => f.Name));
        Assert.Equal(2, (await query.GetSitesAsync()).Single(s => s.Id == site.Value.Id).FloorCount);

        foreach (var floor in new[] { p0.Value!, p1.Value! })
        {
            var plan = await query.GetFloorPlanAsync(floor.Id);
            Assert.NotNull(plan!.DefaultRoomId);
            Assert.DoesNotContain(plan.Rooms, r => !r.IsDefault);
            await using var db = fx.CreateDbContext();
            var def = await db.Rooms.AsNoTracking().SingleAsync(r => r.FloorId == floor.Id.Value && r.IsDefault);
            Assert.Equal(plan.DefaultRoomId!.Value.Value, def.Id);
            Assert.Equal("DEFAULT", def.Name);
        }
    }

    [Fact]
    public async Task CreateRoom_ValidatesName_RejectsReservedDefault_AndIsReadImmediately()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Salas");

        var empty = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "  ", "Oficina", P1TestHelpers.Rect(0, 0, 100, 100)));
        Assert.True(empty.Failed);
        var reserved = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "DEFAULT", "Oficina", P1TestHelpers.Rect(0, 0, 100, 100)));
        Assert.True(reserved.Failed, "El nombre reservado DEFAULT debe rechazarse.");
        Assert.Equal(CommandErrorCode.InvalidInput, reserved.ErrorCode); // validación explícita, no un Conflict por duplicado
        Assert.Contains("reservado", reserved.ErrorMessage);
        var reservedVariant = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "  default ", "Oficina", P1TestHelpers.Rect(0, 0, 100, 100)));
        Assert.Equal(CommandErrorCode.InvalidInput, reservedVariant.ErrorCode);
        var tooFewVertices = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Línea", "Oficina", new[] { new PlanPoint(0, 0), new PlanPoint(10, 0) }));
        Assert.True(tooFewVertices.Failed);

        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Almacén Ñandú", "Almacén", P1TestHelpers.Rect(0, 0, 200, 100)));
        Assert.True(room.Succeeded, room.ToString());
        Assert.Equal(RoomShapeKind.Rectangle, room.Value!.ShapeKind);
        Assert.False(room.Value.IsDefault);
        Assert.True((await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Almacén Ñandú", "Almacén", P1TestHelpers.Rect(300, 0, 50, 50)))).Failed); // duplicado

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        var read = Assert.Single(plan!.Rooms, r => !r.IsDefault);
        Assert.Equal("Almacén Ñandú", read.Name);
        Assert.Equal(new PlanRect(0, 0, 200, 100), read.Bounds);

        await using var db = fx.CreateDbContext();
        Assert.Equal(2, await db.Rooms.CountAsync(r => r.FloorId == floor.Id.Value));
        Assert.Equal(1, await db.Rooms.CountAsync(r => r.FloorId == floor.Id.Value && r.IsDefault));
    }
}
