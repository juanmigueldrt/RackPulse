using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-223: mover sala → otra planta, planta → otro local y local → otra organización.</summary>
public sealed class P3HierarchyMoveTests
{
    [Fact]
    public async Task MoveRoom_ToOtherFloor_ReparentsRacksAndOutlets_KeepsDefaultsAndNoDanglingRefs()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var moves = fx.Get<IHierarchyMoveService>();
        var (site, p0) = await fx.NewSiteWithFloorAsync("Sede Mover Sala");
        var p1 = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 400, 300, 20))).Value!;
        var cpd = (await sites.CreateRoomAsync(new RoomDraft(p0.Id, "CPD", "Técnica", Rect(500, 400, 200, 150)))).Value!;

        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-MOVE", "P0", 24))).Value!;
        var outlet = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-MOVE-1", "P0"))).Value!;
        Assert.Equal(cpd.Id, (await sites.PlaceRackAsync(p0.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(600, 450), 0))).Value!.RoomId);
        Assert.Equal(cpd.Id, (await sites.PlaceOutletAsync(p0.Id, outlet.Id, new PlanPoint(650, 500))).Value!.RoomId);

        // Validaciones: DEFAULT protegida, mismo padre, destino inexistente.
        var defaultId = (await sites.EnsureDefaultRoomAsync(p0.Id)).Value!.Id;
        Assert.Equal(HierarchyMoveErrorCode.ReservedDefaultRoom, (await moves.MoveRoomToFloorAsync(defaultId, p1.Id)).ErrorCode);
        Assert.Equal(HierarchyMoveErrorCode.SameParent, (await moves.MoveRoomToFloorAsync(cpd.Id, p0.Id)).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await moves.MoveRoomToFloorAsync(cpd.Id, new FloorId(Guid.NewGuid()))).ErrorCode);

        // En seco no persiste nada.
        var dry = await moves.MoveRoomToFloorAsync(cpd.Id, p1.Id, new HierarchyMoveOptions(DryRun: true));
        Assert.True(dry.Succeeded, dry.ToString());
        Assert.False(dry.Value!.Applied);
        Assert.Equal(1, dry.Value.RacksAffected);
        Assert.Equal(1, dry.Value.OutletsAffected);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(p0.Id.Value, (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == cpd.Id.Value)).FloorId);

        // Mover conservando coordenadas (recortadas al plano 400×300 de P1).
        var moved = await moves.MoveRoomToFloorAsync(cpd.Id, p1.Id);
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.True(moved.Value!.Applied);
        await using (var db = fx.CreateDbContext())
        {
            var room = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == cpd.Id.Value);
            Assert.Equal(p1.Id.Value, room.FloorId);
            Assert.All(room.Outline, v => Assert.True(v.X <= 400 && v.Y <= 300));
            var r = await db.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value);
            Assert.Equal(p1.Id.Value, r.FloorId);
            Assert.InRange(r.PlanX!.Value, 0, 400);
            Assert.InRange(r.PlanY!.Value, 0, 300);
            var o = await db.Outlets.AsNoTracking().SingleAsync(x => x.Id == outlet.Id.Value);
            Assert.Equal(p1.Id.Value, o.FloorId);

            // Ambas plantas conservan su DEFAULT.
            Assert.True(await db.Rooms.AnyAsync(x => x.FloorId == p0.Id.Value && x.IsDefault));
            Assert.True(await db.Rooms.AnyAsync(x => x.FloorId == p1.Id.Value && x.IsDefault));

            // Ninguna sala colgada de otra planta.
            Assert.False(await db.Racks.AnyAsync(x => x.RoomId != null && x.FloorId != null
                && !db.Rooms.Any(rm => rm.Id == x.RoomId && rm.FloorId == x.FloorId)));
            Assert.False(await db.Outlets.AnyAsync(x => x.RoomId != null && x.FloorId != null
                && !db.Rooms.Any(rm => rm.Id == x.RoomId && rm.FloorId == x.FloorId)));

            var fk = await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync();
            Assert.Equal(0, fk);
        }
    }

    [Fact]
    public async Task MoveRoom_NameConflict_RequiresRename_AndUnplacePolicyRemovesFromPlan()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var moves = fx.Get<IHierarchyMoveService>();
        var (site, p0) = await fx.NewSiteWithFloorAsync("Sede Conflicto");
        var p1 = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 800, 600, 20))).Value!;
        var a = (await sites.CreateRoomAsync(new RoomDraft(p0.Id, "Almacén", "Oficina", Rect(0, 0, 200, 200)))).Value!;
        Assert.True((await sites.CreateRoomAsync(new RoomDraft(p1.Id, "Almacén", "Oficina", Rect(0, 0, 200, 200)))).Succeeded);
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-UNPLACE", "P0", 24))).Value!;
        Assert.True((await sites.PlaceRackAsync(p0.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(100, 100), 0))).Succeeded);

        Assert.Equal(CommandErrorCode.Conflict, (await moves.MoveRoomToFloorAsync(a.Id, p1.Id)).ErrorCode);
        Assert.True((await moves.MoveRoomToFloorAsync(a.Id, p1.Id, new HierarchyMoveOptions(Rename: "DEFAULT"))).Failed);

        var moved = await moves.MoveRoomToFloorAsync(a.Id, p1.Id, new HierarchyMoveOptions(PlanElementPolicy.Unplace, Rename: "Almacén 2"));
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal(1, moved.Value!.ElementsUnplaced);
        await using var db = fx.CreateDbContext();
        Assert.Equal("Almacén 2", (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == a.Id.Value)).Name);
        var r = await db.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value);
        Assert.Null(r.FloorId);
        Assert.Null(r.RoomId);
        Assert.Null(r.PlanX);
        Assert.NotNull(r.OrganizationId);
    }

    [Fact]
    public async Task MoveFloor_ToOtherSite_ValidatesLevel_AndMovesWholeFloor()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        var (a, floorA) = await fx.NewSiteWithFloorAsync("Sede A");
        var (b, _) = await fx.NewSiteWithFloorAsync("Sede B");

        Assert.Equal(HierarchyMoveErrorCode.SameParent, (await moves.MoveFloorToSiteAsync(floorA.Id, a.Id)).ErrorCode);
        Assert.Equal(CommandErrorCode.Conflict, (await moves.MoveFloorToSiteAsync(floorA.Id, b.Id)).ErrorCode); // nivel 0 ocupado

        var moved = await moves.MoveFloorToSiteAsync(floorA.Id, b.Id, new HierarchyMoveOptions(NewLevel: 1, Rename: "P1 (de A)"));
        Assert.True(moved.Succeeded, moved.ToString());
        var floorsB = await fx.Get<ISiteQueryService>().GetFloorsAsync(b.Id);
        Assert.Contains(floorsB, f => f.Id == floorA.Id && f.Level == 1 && f.Name == "P1 (de A)");
        Assert.Empty(await fx.Get<ISiteQueryService>().GetFloorsAsync(a.Id));
    }

    [Fact]
    public async Task MoveSite_ToOtherOrganization_MovesSiteAndExclusiveProjects()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        await fx.Get<IActiveOrganizationContext>().InitializeAsync();
        var (site, _) = await fx.NewSiteWithFloorAsync("Sede Org");
        var beta = await fx.Get<IOrganizationService>().CreateOrganizationAsync(new CreateOrganizationRequest("Beta Move"));
        Assert.True(beta.Succeeded, beta.ErrorMessage);

        Assert.Equal(CommandErrorCode.NotFound, (await moves.MoveSiteToOrganizationAsync(site.Id, new OrganizationId(Guid.NewGuid()))).ErrorCode);
        Assert.Equal(HierarchyMoveErrorCode.SameParent, (await moves.MoveSiteToOrganizationAsync(site.Id, OrganizationDefaults.DefaultOrganizationId)).ErrorCode);

        var moved = await moves.MoveSiteToOrganizationAsync(site.Id, beta.Value!.Id);
        Assert.True(moved.Succeeded, moved.ToString());
        await using var db = fx.CreateDbContext();
        Assert.Equal(beta.Value.Id.Value, (await db.Sites.AsNoTracking().SingleAsync(s => s.Id == site.Id.Value)).OrganizationId);
        Assert.Contains(await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync(), m => m.StartsWith("Sitio movido de organización", StringComparison.Ordinal));
    }
}
