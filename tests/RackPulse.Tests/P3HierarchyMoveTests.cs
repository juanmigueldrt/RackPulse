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

    [Fact]
    public async Task MoveRoom_ScaleToTargetPlan_InvalidatesGraphOnlyWhenApplied_AndRecordsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var moves = fx.Get<IHierarchyMoveService>();
        var graph = fx.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>();
        var (site, p0) = await fx.NewSiteWithFloorAsync("Sede Escala");
        var p1 = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 400, 300, 20))).Value!;
        var room = (await sites.CreateRoomAsync(new RoomDraft(p0.Id, "Sala Escala", "Técnica", Rect(400, 300, 300, 200)))).Value!;
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-ESCALA", "P0", 24))).Value!;
        Assert.Equal(room.Id, (await sites.PlaceRackAsync(p0.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(600, 450), 0))).Value!.RoomId);

        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;
        var versionBefore = graph.Version;

        var dry = await moves.MoveRoomToFloorAsync(room.Id, p1.Id, new HierarchyMoveOptions(PlanElementPolicy.ScaleToTargetPlan, DryRun: true));
        Assert.True(dry.Succeeded, dry.ToString());
        Assert.Equal(0, invalidations);
        Assert.Equal(versionBefore, graph.Version);

        var before = await ActivityCountAsync(fx);
        var moved = await moves.MoveRoomToFloorAsync(room.Id, p1.Id, new HierarchyMoveOptions(PlanElementPolicy.ScaleToTargetPlan));
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal((HierarchyMoveKind.RoomToFloor, room.Id.Value, p0.Id.Value, p1.Id.Value), (moved.Value!.Kind, moved.Value.MovedId, moved.Value.FromParentId, moved.Value.ToParentId));
        Assert.Equal(1, invalidations);
        Assert.Equal(before + 1, await ActivityCountAsync(fx));

        await using var db = fx.CreateDbContext();
        var r = await db.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value);
        Assert.Equal(p1.Id.Value, r.FloorId);
        Assert.Equal(room.Id.Value, r.RoomId);
        Assert.Equal(300, r.PlanX!.Value, 3); // 600 × 400/800
        Assert.Equal(225, r.PlanY!.Value, 3); // 450 × 300/600
        var outline = (await db.Rooms.AsNoTracking().SingleAsync(x => x.Id == room.Id.Value)).Outline;
        Assert.Equal(200, outline.Min(v => v.X), 3);
        Assert.Equal(350, outline.Max(v => v.X), 3);
        Assert.Contains(await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync(), m => m.StartsWith("Sala movida: Sala Escala · P0 → P1", StringComparison.Ordinal));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync());
    }

    [Fact]
    public async Task MoveFloor_DryRunPersistsNothing_AppliedRecordsActivityAndInvalidatesGraph()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        var graph = fx.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>();
        var (a, floorA) = await fx.NewSiteWithFloorAsync("Sede Origen");
        var (b, _) = await fx.NewSiteWithFloorAsync("Sede Destino");
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-PLANTA", "P0", 24))).Value!;
        Assert.True((await fx.Get<ISiteCommandService>().PlaceRackAsync(floorA.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(50, 50), 0))).Succeeded);
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var dry = await moves.MoveFloorToSiteAsync(floorA.Id, b.Id, new HierarchyMoveOptions(DryRun: true, Rename: "P0 Origen", NewLevel: 3));
        Assert.True(dry.Succeeded, dry.ToString());
        Assert.False(dry.Value!.Applied);
        Assert.Equal(1, dry.Value.RacksAffected);
        Assert.Equal(0, invalidations);
        await using (var db = fx.CreateDbContext())
        {
            var f = await db.Floors.AsNoTracking().SingleAsync(x => x.Id == floorA.Id.Value);
            Assert.Equal((a.Id.Value, 0), (f.SiteId, f.Level));
        }

        var moved = await moves.MoveFloorToSiteAsync(floorA.Id, b.Id, new HierarchyMoveOptions(Rename: "P0 Origen", NewLevel: 3));
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal(1, invalidations);
        await using (var db = fx.CreateDbContext())
        {
            var f = await db.Floors.AsNoTracking().SingleAsync(x => x.Id == floorA.Id.Value);
            Assert.Equal((b.Id.Value, 3, "P0 Origen"), (f.SiteId, f.Level, f.Name));
            Assert.Equal(floorA.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(x => x.Id == rack.Id.Value)).FloorId); // el rack viaja con su planta
            Assert.Contains(await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync(), m => m.StartsWith("Planta movida: P0 · Sede Origen → Sede Destino (renombrada a 'P0 Origen') (nivel 3)", StringComparison.Ordinal));
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync());
        }
        Assert.Equal(HierarchyMoveErrorCode.SameParent, (await moves.MoveFloorToSiteAsync(floorA.Id, b.Id)).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await moves.MoveFloorToSiteAsync(floorA.Id, new SiteId(Guid.NewGuid()))).ErrorCode);
    }

    [Fact]
    public async Task MoveSite_PropagatesOrganizationToRacksAndExclusiveProjects_KeepsSharedProjects_AndRespectsScope()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        var graph = fx.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>();
        await fx.Get<IActiveOrganizationContext>().InitializeAsync();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Viajera");
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-VIAJERO", "P0", 24))).Value!;
        Assert.True((await fx.Get<ISiteCommandService>().PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(50, 50), 0))).Succeeded);
        var hq = await fx.SiteAsync(HqSiteName);
        var exclusive = Guid.NewGuid();
        var shared = Guid.NewGuid();
        var unassigned = Guid.NewGuid();
        await using (var db = fx.CreateDbContext())
        {
            // El rack se creó suelto en Acme (OrganizationId = Acme) y luego se colocó: conserva esa organización.
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == rack.Id.Value)).OrganizationId);
            db.Projects.Add(Project(exclusive, "PRJ-EXCL", OrganizationDefaults.DefaultOrganizationGuid, site.Id.Value));
            db.Projects.Add(Project(shared, "PRJ-SHARED", OrganizationDefaults.DefaultOrganizationGuid, site.Id.Value, hq.Value));
            db.Projects.Add(Project(unassigned, "PRJ-NULL", null, site.Id.Value));
            await db.SaveChangesAsync();
        }
        var beta = await fx.Get<IOrganizationService>().CreateOrganizationAsync(new CreateOrganizationRequest("Beta Viajera"));
        Assert.True(beta.Succeeded, beta.ToString());
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var dry = await moves.MoveSiteToOrganizationAsync(site.Id, beta.Value!.Id, new HierarchyMoveOptions(DryRun: true));
        Assert.True(dry.Succeeded, dry.ToString());
        Assert.False(dry.Value!.Applied);
        Assert.Equal(0, invalidations);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Sites.AsNoTracking().SingleAsync(s => s.Id == site.Id.Value)).OrganizationId);

        var moved = await moves.MoveSiteToOrganizationAsync(site.Id, beta.Value.Id);
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal((HierarchyMoveKind.SiteToOrganization, 1), (moved.Value!.Kind, moved.Value.RacksAffected));
        Assert.Equal(1, invalidations);
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(beta.Value.Id.Value, (await db.Sites.AsNoTracking().SingleAsync(s => s.Id == site.Id.Value)).OrganizationId);
            Assert.Equal(beta.Value.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == rack.Id.Value)).OrganizationId);
            Assert.Equal(beta.Value.Id.Value, (await db.Projects.AsNoTracking().SingleAsync(p => p.Id == exclusive)).OrganizationId);
            Assert.Equal(beta.Value.Id.Value, (await db.Projects.AsNoTracking().SingleAsync(p => p.Id == unassigned)).OrganizationId);
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Projects.AsNoTracking().SingleAsync(p => p.Id == shared)).OrganizationId);
            Assert.Contains(await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync(),
                m => m == "Sitio movido de organización: Sede Viajera · Acme Industrial S.L. → Beta Viajera (1 planta(s), 1 rack(s), 2 proyecto(s) movido(s)).");
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM pragma_foreign_key_check").SingleAsync());
        }

        // El ámbito sigue al sitio: en Acme ya no aparece; en Beta sí (con su rack y su proyecto exclusivo).
        Assert.DoesNotContain(await fx.Get<ISiteQueryService>().GetSitesAsync(), s => s.Id == site.Id);
        Assert.DoesNotContain(await fx.Get<IRackQueryService>().GetRacksAsync(), r => r.Id == rack.Id);
        Assert.Contains(await fx.Get<IProjectService>().GetProjectsAsync(), p => p.Id.Value == shared);
        Assert.True((await fx.Get<IActiveOrganizationContext>().SwitchAsync(beta.Value.Id)).Succeeded);
        Assert.Contains(await fx.Get<ISiteQueryService>().GetSitesAsync(), s => s.Id == site.Id);
        Assert.Contains(await fx.Get<IRackQueryService>().GetRacksAsync(), r => r.Id == rack.Id);
        Assert.Equal(new[] { exclusive, unassigned }.OrderBy(g => g), (await fx.Get<IProjectService>().GetProjectsAsync()).Select(p => p.Id.Value).OrderBy(g => g));
    }

    [Fact]
    public async Task PermissionGate_DeniesReadOnlyAndOutOfScopeMoves_WithoutWriting()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        var sites = fx.Get<ISiteCommandService>();
        var hq = await fx.SiteAsync(HqSiteName);
        var bcn = await fx.SiteAsync(BcnSiteName);
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);
        var hqP1 = await fx.FloorAsync(HqSiteName, HqP1Name);
        var bcnP0 = await fx.FloorAsync(BcnSiteName, HqP0Name);
        var room = (await sites.CreateRoomAsync(new RoomDraft(hqP0, "Sala Permisos", "Técnica", Rect(10, 10, 50, 50)))).Value!;
        var beta = await fx.Get<IOrganizationService>().CreateOrganizationAsync(new CreateOrganizationRequest("Beta Permisos Mover"));
        Assert.True(beta.Succeeded, beta.ToString());

        // Lector: todo rechazado y sin Actividad.
        await fx.SwitchToAsync("Sara Benítez");
        var before = await ActivityCountAsync(fx);
        AssertDenied(await moves.MoveRoomToFloorAsync(room.Id, hqP1));
        AssertDenied(await moves.MoveFloorToSiteAsync(hqP1, bcn, new HierarchyMoveOptions(NewLevel: 9)));
        AssertDenied(await moves.MoveSiteToOrganizationAsync(hq, beta.Value!.Id));
        Assert.Equal(before, await ActivityCountAsync(fx));

        // Técnico con ámbito HQ: dentro de HQ sí; hacia Barcelona o entre organizaciones no.
        await fx.SwitchToAsync("Carlos Méndez");
        AssertDenied(await moves.MoveRoomToFloorAsync(room.Id, bcnP0));
        AssertDenied(await moves.MoveSiteToOrganizationAsync(hq, beta.Value.Id));
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(hqP0.Value, (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == room.Id.Value)).FloorId);
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Sites.AsNoTracking().SingleAsync(s => s.Id == hq.Value)).OrganizationId);
        }
        var inScope = await moves.MoveRoomToFloorAsync(room.Id, hqP1);
        Assert.True(inScope.Succeeded, inScope.ToString());
        await using (var db = fx.CreateDbContext())
        {
            var entry = await db.ActivityEntries.AsNoTracking().Where(e => e.Message.StartsWith("Sala movida: Sala Permisos")).SingleAsync();
            Assert.Equal("Carlos Méndez", entry.UserName);
        }
    }

    private static RackPulse.Data.Entities.ProjectEntity Project(Guid id, string code, Guid? org, params Guid[] siteIds) => new()
    {
        Id = id,
        Code = code,
        Name = code,
        Customer = "Cliente",
        Status = "Activo",
        Created = new DateOnly(2026, 11, 30),
        OrganizationId = org,
        Sites = siteIds.Select((s, i) => new RackPulse.Data.Entities.ProjectSiteEntity { ProjectId = id, SiteId = s, SortOrder = i }).ToList(),
    };

    private static async Task<int> ActivityCountAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.ActivityEntries.CountAsync();
    }
}
