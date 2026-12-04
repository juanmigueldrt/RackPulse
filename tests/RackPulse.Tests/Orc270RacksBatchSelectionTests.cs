using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Selection;
using RackPulse.Contracts.Services;
using RackPulse.Core.Tags;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-270 · Selección múltiple y acciones en lote en Rosetas/Equipos y Equipos.</summary>
public sealed class Orc270RacksBatchSelectionTests
{
    // =========================================================================
    // SelectionModel<T> — tests de puro modelo (sin BD)
    // =========================================================================

    [Fact]
    public void SelectionModel_Toggle_AddsAndRemovesId()
    {
        var m = new SelectionModel<int>();
        m.Toggle(1);
        Assert.True(m.HasSelection);
        Assert.Contains(1, m.SelectedIds);
        m.Toggle(1);
        Assert.False(m.HasSelection);
    }

    [Fact]
    public void SelectionModel_SelectRange_Forward_SelectsFromAnchorToTarget()
    {
        var m = new SelectionModel<int>();
        var visible = new[] { 1, 2, 3, 4, 5 };
        m.SelectSingle(2); // ancla = 2
        m.SelectRange(visible, 4);
        Assert.Equal(new[] { 2, 3, 4 }.ToHashSet(), m.SelectedIds.ToHashSet());
    }

    [Fact]
    public void SelectionModel_SelectRange_Backward_SelectsFromTargetToAnchor()
    {
        var m = new SelectionModel<int>();
        var visible = new[] { 1, 2, 3, 4, 5 };
        m.SelectSingle(4); // ancla = 4
        m.SelectRange(visible, 2);
        Assert.Equal(new[] { 2, 3, 4 }.ToHashSet(), m.SelectedIds.ToHashSet());
    }

    [Fact]
    public void SelectionModel_SelectAll_And_Clear_Work()
    {
        var m = new SelectionModel<int>();
        var visible = new[] { 1, 2, 3 };
        m.SelectAll(visible);
        Assert.Equal(3, m.Count);
        m.Clear();
        Assert.Equal(0, m.Count);
        Assert.False(m.HasSelection);
    }

    [Fact]
    public void SelectionModel_Prune_RemovesInvalidIds()
    {
        var m = new SelectionModel<int>();
        m.SelectAll(new[] { 1, 2, 3, 4 });
        m.Prune(new[] { 2, 4 });
        Assert.Equal(new[] { 2, 4 }.ToHashSet(), m.SelectedIds.ToHashSet());
    }

    [Fact]
    public void SelectionModel_SelectionChanged_FiresOnChange()
    {
        var m = new SelectionModel<int>();
        int fired = 0;
        m.SelectionChanged += (_, _) => fired++;
        m.Toggle(1);
        m.Clear();
        Assert.Equal(2, fired);
    }

    // =========================================================================
    // DeleteDevicesBatchAsync
    // =========================================================================

    [Fact]
    public async Task DeleteDevicesBatchAsync_DeletesDevicesAtomically_FkCheckZero()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var rackR = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-BATCH-DEL", "CPD", 24));
        Assert.True(rackR.Succeeded, rackR.ToString());
        var rack = rackR.Value!;
        var d1R = await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.PatchPanel, 1, 1, "PP-BATCH-01", PortProfile: DevicePortProfile.PatchPanel24));
        Assert.True(d1R.Succeeded, d1R.ToString());
        var d2R = await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.PatchPanel, 2, 1, "PP-BATCH-02", PortProfile: DevicePortProfile.PatchPanel24));
        Assert.True(d2R.Succeeded, d2R.ToString());
        var d1 = d1R.Value!; var d2 = d2R.Value!;

        var svc = fx.Get<IBatchInfraCommandService>();
        var result = await svc.DeleteDevicesBatchAsync(new[] { d1.Id, d2.Id });

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(2, result.Value!.DeletedCount);

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Devices.AnyAsync(d => d.Id == d1.Id.Value || d.Id == d2.Id.Value));
        var fk = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync();
        Assert.Equal(0, fk);

        var acts = await fx.ActivityMessagesAsync();
        Assert.Contains(acts, m => m.Contains("lote"));
    }

    [Fact]
    public async Task DeleteDevicesBatchAsync_NotFound_RollsBackAndFails()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var rackR = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-BATCH-RB", "CPD", 24));
        Assert.True(rackR.Succeeded, rackR.ToString());
        var dR = await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rackR.Value!.Id, DeviceKind.PatchPanel, 1, 1, "PP-RB-01", PortProfile: DevicePortProfile.PatchPanel24));
        Assert.True(dR.Succeeded, dR.ToString());
        var d1 = dR.Value!;

        var svc = fx.Get<IBatchInfraCommandService>();
        var result = await svc.DeleteDevicesBatchAsync(new[] { d1.Id, new DeviceId(Guid.NewGuid()) });

        AssertFails(result, CommandErrorCode.NotFound);

        await using var db = fx.CreateDbContext();
        // El dispositivo real sigue existiendo (rollback implícito por fallo antes del DELETE).
        Assert.True(await db.Devices.AnyAsync(d => d.Id == d1.Id.Value));
    }

    [Fact]
    public async Task DeleteDevicesBatchAsync_EmptyCollection_ReturnsSuccessZero()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var result = await fx.Get<IBatchInfraCommandService>().DeleteDevicesBatchAsync(Array.Empty<DeviceId>());
        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Value!.DeletedCount);
    }

    // =========================================================================
    // DeleteOutletsBatchAsync
    // =========================================================================

    [Fact]
    public async Task DeleteOutletsBatchAsync_DeletesOutletsAtomically_FkCheckZero()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var o1 = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-BATCH-01", "P0"))).Value!;
        var o2 = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-BATCH-02", "P0"))).Value!;

        var result = await fx.Get<IBatchInfraCommandService>().DeleteOutletsBatchAsync(new[] { o1.Id, o2.Id });

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(2, result.Value!.DeletedCount);

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Outlets.AnyAsync(o => o.Id == o1.Id.Value || o.Id == o2.Id.Value));
        var fk = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync();
        Assert.Equal(0, fk);
    }

    [Fact]
    public async Task DeleteOutletsBatchAsync_NotFound_Fails()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var o1 = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-NF-01", "P0"))).Value!;
        var result = await fx.Get<IBatchInfraCommandService>().DeleteOutletsBatchAsync(new[] { o1.Id, new OutletId(Guid.NewGuid()) });
        AssertFails(result, CommandErrorCode.NotFound);
        await using var db = fx.CreateDbContext();
        Assert.True(await db.Outlets.AnyAsync(o => o.Id == o1.Id.Value));
    }

    // =========================================================================
    // DeleteEndpointsBatchAsync
    // =========================================================================

    [Fact]
    public async Task DeleteEndpointsBatchAsync_DeletesEndpointsAtomically_FkCheckZero()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var e1 = (await fx.Get<IOutletEndpointCommandService>().CreateEndpointAsync(new EndpointDraft("PC-BATCH-01", EndpointKind.Pc))).Value!;
        var e2 = (await fx.Get<IOutletEndpointCommandService>().CreateEndpointAsync(new EndpointDraft("PC-BATCH-02", EndpointKind.Pc))).Value!;

        var result = await fx.Get<IBatchInfraCommandService>().DeleteEndpointsBatchAsync(new[] { e1.Id, e2.Id });

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(2, result.Value!.DeletedCount);

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Endpoints.AnyAsync(e => e.Id == e1.Id.Value || e.Id == e2.Id.Value));
        var fk = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync();
        Assert.Equal(0, fk);
    }

    // =========================================================================
    // MoveDevicesToRackBatchAsync
    // =========================================================================

    [Fact]
    public async Task MoveDevicesToRackBatchAsync_MovesDevices_AssignsPositions_ActivityRecorded()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var src = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-SRC", "CPD", 42))).Value!;
        var dst = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-DST", "CPD", 42))).Value!;

        var d1 = (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(src.Id, DeviceKind.Server, 1, 1, "SRV-MOVE-01", PortProfile: DevicePortProfile.Server))).Value!;
        var d2 = (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(src.Id, DeviceKind.Server, 2, 1, "SRV-MOVE-02", PortProfile: DevicePortProfile.Server))).Value!;

        var result = await fx.Get<IBatchInfraCommandService>().MoveDevicesToRackBatchAsync(new[] { d1.Id, d2.Id }, dst.Id);

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(2, result.Value!.MovedCount);

        await using var db = fx.CreateDbContext();
        var movedIds = new[] { d1.Id.Value, d2.Id.Value };
        var moved = await db.Devices.Where(d => movedIds.Contains(d.Id)).ToListAsync();
        Assert.All(moved, d => Assert.Equal(dst.Id.Value, d.RackId));
        // Posiciones no solapadas.
        var us = moved.Select(d => Enumerable.Range(d.PositionU, d.HeightU)).ToList();
        var allU = us.SelectMany(x => x).ToList();
        Assert.Equal(allU.Distinct().Count(), allU.Count);

        var acts = await fx.ActivityMessagesAsync();
        Assert.Contains(acts, m => m.Contains("movido") || m.Contains("lote"));
    }

    [Fact]
    public async Task MoveDevicesToRackBatchAsync_NoSpace_Fails()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var src = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-SRC-NS", "CPD", 10))).Value!;
        // Rack destino de solo 1U para un equipo de 1U; mover 2 debería fallar.
        var dst = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-DST-NS", "CPD", 1))).Value!;

        var d1 = (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(src.Id, DeviceKind.Server, 1, 1, "SRV-NS-01", PortProfile: DevicePortProfile.Server))).Value!;
        var d2 = (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(src.Id, DeviceKind.Server, 2, 1, "SRV-NS-02", PortProfile: DevicePortProfile.Server))).Value!;

        var result = await fx.Get<IBatchInfraCommandService>().MoveDevicesToRackBatchAsync(new[] { d1.Id, d2.Id }, dst.Id);

        AssertFails(result, CommandErrorCode.InvalidInput);
    }

    // =========================================================================
    // MoveOutletsBatchAsync
    // =========================================================================

    [Fact]
    public async Task MoveOutletsBatchAsync_MovesOutlets_ClearsCoordinates_ActivityRecorded()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var sites = fx.Get<ISiteCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-270 MoveOutlet");
        var room1 = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala A", "Técnica", Rect(0, 0, 100, 100)))).Value!;
        var room2 = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala B", "Técnica", Rect(200, 0, 100, 100)))).Value!;

        var o1 = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-MV-01", "P0", RoomId: room1.Id))).Value!;
        var o2 = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-MV-02", "P0", RoomId: room1.Id))).Value!;

        var result = await fx.Get<IBatchInfraCommandService>().MoveOutletsBatchAsync(new[] { o1.Id, o2.Id }, room2.Id);

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(2, result.Value!.MovedCount);

        await using var db = fx.CreateDbContext();
        var outletIds = new[] { o1.Id.Value, o2.Id.Value };
        var outlets = await db.Outlets.Where(o => outletIds.Contains(o.Id)).ToListAsync();
        Assert.All(outlets, o =>
        {
            Assert.Equal(room2.Id.Value, o.RoomId);
            Assert.Null(o.PlanX);
            Assert.Null(o.PlanY);
        });

        var acts = await fx.ActivityMessagesAsync();
        Assert.Contains(acts, m => m.Contains("movida") || m.Contains("lote"));
    }

    // =========================================================================
    // SetDeviceTagsBatchAsync
    // =========================================================================

    [Fact]
    public async Task SetDeviceTagsBatchAsync_AssignsTagsToNDevices_NoDuplicates()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-TAG", "CPD", 10))).Value!;
        var d1 = (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Server, 1, 1, "SRV-TAG-01"))).Value!;
        var d2 = (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Server, 2, 1, "SRV-TAG-02"))).Value!;

        var tags = fx.Get<ITagService>();
        var tagA = (await tags.SaveTagAsync(null, new TagDraft("produccion", TagColorTokens.Default))).Value!;
        var tagB = (await tags.SaveTagAsync(null, new TagDraft("servidores", TagColorTokens.Default))).Value!;

        var result = await tags.SetDeviceTagsBatchAsync(new[] { d1.Id, d2.Id }, new[] { tagA.Id, tagB.Id });

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(2, result.Value);

        await using var db = fx.CreateDbContext();
        var d1Tags = await db.DeviceTags.Where(x => x.DeviceId == d1.Id.Value).CountAsync();
        var d2Tags = await db.DeviceTags.Where(x => x.DeviceId == d2.Id.Value).CountAsync();
        Assert.Equal(2, d1Tags);
        Assert.Equal(2, d2Tags);

        // Idempotente: ejecutar de nuevo no duplica etiquetas.
        var r2 = await tags.SetDeviceTagsBatchAsync(new[] { d1.Id, d2.Id }, new[] { tagA.Id, tagB.Id });
        Assert.True(r2.Succeeded);
        await using var db2 = fx.CreateDbContext();
        Assert.Equal(2, await db2.DeviceTags.Where(x => x.DeviceId == d1.Id.Value).CountAsync());
    }

    [Fact]
    public async Task SetDeviceTagsBatchAsync_DeviceNotFound_Fails()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var tags = fx.Get<ITagService>();
        var tagA = (await tags.SaveTagAsync(null, new TagDraft("test", TagColorTokens.Default))).Value!;
        var result = await tags.SetDeviceTagsBatchAsync(new[] { new DeviceId(Guid.NewGuid()) }, new[] { tagA.Id });
        AssertFails(result, CommandErrorCode.NotFound);
    }
}
