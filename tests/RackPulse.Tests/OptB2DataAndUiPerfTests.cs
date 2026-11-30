using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using RackPulse.Core.Traceability;
using RackPulse.Data;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Persistence;
using RackPulse.Data.Seeding;
using RackPulse.Data.Traceability;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// OPT-B2 (ORC-240) · B4 caché de la búsqueda <c>Ctrl+K</c> por snapshot, B6 invalidación selectiva del grafo de
/// trazabilidad y B9 lecturas sin seguimiento en las escrituras. Deterministas: cuentan comandos SQL y cargas del grafo,
/// nunca milisegundos.
/// </summary>
/// <remarks>
/// <see cref="WorkspaceDataVersion"/> es global al proceso y otros tests en paralelo pueden subirlo: aquí solo se
/// afirma lo que una subida «de más» no puede romper (que tras escribir se vea el dato nuevo, o que un acierto de caché
/// ejecute como mucho las consultas del camino caliente cuando no hay escrituras propias).
/// <para>OPT-B3: desde que toda escritura por <c>WriteAsync</c> sube la versión, las subidas de otros tests son tan
/// frecuentes que los reintentos no bastan; la clase corre en la colección sin paralelismo de los benchmarks OPT-B.</para>
/// </remarks>
[Collection(OptBPerfCollection.Name)]
public sealed class OptB2DataAndUiPerfTests
{
    // =====================================================================================================
    // B4 · Caché por snapshot de SqliteGlobalSearchService
    // =====================================================================================================

    [Fact]
    public async Task Search_WarmCacheHit_RunsOnlyThePortPrefilter_AndReturnsSameResults()
    {
        await using var fx = await OptB2Fixture.CreateAsync();
        var search = fx.Get<IGlobalSearchService>();

        fx.Counter.Reset();
        var cold = await search.SearchAsync("sw core");
        var coldSql = fx.Counter.Count;
        Assert.NotEmpty(cold);

        // Reintentos acotados: una subida de WorkspaceDataVersion por otro test en paralelo fuerza una recarga legítima.
        var warmSql = int.MaxValue;
        IReadOnlyList<GlobalSearchGroupDto> warm = Array.Empty<GlobalSearchGroupDto>();
        for (var attempt = 0; attempt < 5 && warmSql > 1; attempt++)
        {
            fx.Counter.Reset();
            warm = await search.SearchAsync("sw core");
            warmSql = fx.Counter.Count;
        }

        Assert.True(coldSql >= 8, $"En frío se esperaban las consultas de catálogo + puertos; hubo {coldSql}.");
        Assert.Equal(1, warmSql); // 8 SQL → 1 SQL: solo el prefiltro LIKE de puertos
        Assert.Equal(Flatten(cold), Flatten(warm));
    }

    [Fact]
    public async Task Search_CacheIsInvalidated_ByWorkspaceDataVersionBump_AndByGraphInvalidation()
    {
        await using var fx = await OptB2Fixture.CreateAsync();
        var search = fx.Get<IGlobalSearchService>();
        var graph = fx.Get<ITraceabilityGraphService>();
        await search.SearchAsync("rack");

        WorkspaceDataVersion.Bump();
        fx.Counter.Reset();
        await search.SearchAsync("rack");
        Assert.True(fx.Counter.Count > 1, "Tras WorkspaceDataVersion.Bump() el catálogo debe recargarse.");

        graph.Invalidate();
        fx.Counter.Reset();
        await search.SearchAsync("rack");
        Assert.True(fx.Counter.Count > 1, "Tras ITraceabilityGraphService.Invalidate() el catálogo debe recargarse.");
    }

    [Fact]
    public async Task Search_SeesWritesMadeThroughCommands_EvenWhenTheGraphIsNotInvalidated()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var search = fx.Get<IGlobalSearchService>();
        var sites = fx.Get<ISiteCommandService>();
        var graph = fx.Get<ITraceabilityGraphService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Qoptb Alfa");

        Assert.Contains(Titles(await search.SearchAsync("qoptb")), t => t == "Sede Qoptb Alfa");

        // Renombrar el local NO toca el grafo (B6) pero sí la búsqueda (B4: WorkspaceDataVersion.Bump()).
        var version = graph.Version;
        var renamed = await sites.UpdateSiteAsync(site.Id, new SiteDraft("Sede Qoptb Beta", "Calle Test 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7)));
        Assert.True(renamed.Succeeded, renamed.ToString());
        Assert.Equal(version, graph.Version);
        var titles = Titles(await search.SearchAsync("qoptb"));
        Assert.Contains("Sede Qoptb Beta", titles);
        Assert.DoesNotContain("Sede Qoptb Alfa", titles);

        // Sala nueva: tampoco invalida el grafo, pero aparece en la búsqueda.
        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala Qoptb Gamma", "Técnica", Rect(50, 50, 100, 100)));
        Assert.True(room.Succeeded, room.ToString());
        Assert.Equal(version, graph.Version);
        Assert.Contains("Sala Qoptb Gamma", Titles(await search.SearchAsync("qoptb gamma")));

        // Rack creado por comando (invalida el grafo): visible en la siguiente búsqueda.
        var rack = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-QOPTB-01", "P0", 24));
        Assert.True(rack.Succeeded, rack.ToString());
        Assert.Contains("RACK-QOPTB-01", Titles(await search.SearchAsync("qoptb")));
    }

    [Fact]
    public async Task Search_CacheNeverMixesOrganizations()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var search = fx.Get<IGlobalSearchService>();
        await fx.Get<IActiveOrganizationContext>().InitializeAsync();

        // Org por defecto: la demo. La caché queda poblada con su catálogo.
        Assert.Contains(Titles(await search.SearchAsync("RACK-CPD")), t => t.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Titles(await search.SearchAsync("RACK-CPD")), t => t.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));

        // Org Beta: nunca ve el catálogo cacheado de la por defecto, y lo suyo sí.
        var beta = await fx.NewOrganizationAsync("Beta Qoptb");
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.DoesNotContain(Titles(await search.SearchAsync("RACK-CPD")), t => t.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));
        var (_, betaFloor) = await fx.NewSiteWithFloorAsync("Sede Zqoptb Beta");
        var betaRack = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-ZQOPTB", "Beta", 24, betaFloor.Id, new PlanPoint(100, 100)));
        Assert.True(betaRack.Succeeded, betaRack.ToString());
        Assert.Contains("RACK-ZQOPTB", Titles(await search.SearchAsync("zqoptb")));
        Assert.Contains("RACK-ZQOPTB", Titles(await search.SearchAsync("zqoptb"))); // acierto de caché de Beta
        Assert.DoesNotContain(Titles(await search.SearchAsync("RACK-CPD")), t => t.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));

        // De vuelta a la por defecto: nada de Beta (ni catálogo ni puertos), lo suyo intacto.
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        Assert.Empty(await search.SearchAsync("zqoptb"));
        Assert.Contains(Titles(await search.SearchAsync("RACK-CPD")), t => t.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));

        // Y otra vez a Beta (la entrada de caché de la por defecto no se reutiliza).
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.Contains("RACK-ZQOPTB", Titles(await search.SearchAsync("zqoptb")));
        Assert.DoesNotContain(Titles(await search.SearchAsync("RACK-CPD")), t => t.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));
    }

    // =====================================================================================================
    // B6 · Invalidación selectiva del grafo de trazabilidad
    // =====================================================================================================

    [Fact]
    public async Task Graph_GeometryOnlyEdits_DoNotReloadTheGraph()
    {
        await using var fx = await OptB2Fixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Optb2 Geo");
        var sites = fx.Get<ISiteCommandService>();
        var graph = fx.Get<ITraceabilityGraphService>();
        await graph.GetIndexAsync();
        var loads = fx.CountingSource.LoadCount;
        var version = graph.Version;

        // 1) Contorno ampliado que sigue conteniendo rack y roseta (con reasignación pedida, sin cambios de RoomId).
        var geometry = await sites.UpdateRoomGeometryAsync(s.Room.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(90, 90, 230, 130)));
        Assert.True(geometry.Succeeded, geometry.ToString());
        Assert.Equal(0, geometry.Value!.Reassignment!.RacksReassigned + geometry.Value.Reassignment.OutletsReassigned);

        // 2) Arrastrar el rack y la roseta dentro de la misma sala.
        var rack = await sites.PlaceRackAsync(s.Floor.Id, s.Rack with { Position = new PlanPoint(170, 130) });
        Assert.True(rack.Succeeded, rack.ToString());
        Assert.Equal(s.Room.Id, rack.Value!.RoomId);
        var outlet = await sites.PlaceOutletAsync(s.Floor.Id, s.Outlet.OutletId, new PlanPoint(250, 160));
        Assert.True(outlet.Succeeded, outlet.ToString());
        Assert.Equal(s.Room.Id, outlet.Value!.RoomId);

        // 3) Girar una sala vacía.
        var empty = await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Sala Vacía Optb2", "Almacén", Rect(400, 300, 100, 80)));
        Assert.True(empty.Succeeded, empty.ToString());
        var rotated = await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { empty.Value!.Id }, 90));
        Assert.True(rotated.Succeeded, rotated.ToString());

        // 4) Deshacer un movimiento puramente geométrico.
        var before = await CaptureAsync(fx, s.Floor.Id);
        Assert.True((await sites.PlaceRackAsync(s.Floor.Id, s.Rack with { Position = new PlanPoint(200, 140) })).Succeeded);
        var after = await CaptureAsync(fx, s.Floor.Id);
        var undo = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, before, FloorPlanSnapshotHasher.Compute(after), "Deshacer (OPT-B2)");
        Assert.True(undo.Succeeded, undo.ToString());

        Assert.Equal(version, graph.Version);
        Assert.True(graph.IsLoaded);
        await graph.GetIndexAsync();
        Assert.Equal(loads, fx.CountingSource.LoadCount);
    }

    [Fact]
    public async Task Graph_ReassignmentRenameAndTopologyChanges_DoReloadTheGraph()
    {
        await using var fx = await OptB2Fixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Optb2 Topo");
        var sites = fx.Get<ISiteCommandService>();
        var graph = fx.Get<ITraceabilityGraphService>();

        async Task AssertReloadsAsync(string because, Func<Task> act)
        {
            await graph.GetIndexAsync();
            var loads = fx.CountingSource.LoadCount;
            var version = graph.Version;
            await act();
            Assert.True(graph.Version > version, $"{because}: debía invalidar el grafo.");
            Assert.False(graph.IsLoaded);
            await graph.GetIndexAsync();
            Assert.Equal(loads + 1, fx.CountingSource.LoadCount);
        }

        // Contorno que deja fuera la roseta → su RoomId pasa a la DEFAULT (lo lee el grafo).
        await AssertReloadsAsync("Reasignar una roseta", async () =>
        {
            var r = await sites.UpdateRoomGeometryAsync(s.Room.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(100, 100, 100, 100)));
            Assert.True(r.Succeeded, r.ToString());
            Assert.Equal(1, r.Value!.Reassignment!.OutletsReassigned);
        });

        // Renombrar la sala (criterio conservador: el nombre puede mostrarse en trazas).
        await AssertReloadsAsync("Renombrar la sala", async () =>
        {
            var r = await sites.UpdateRoomAsync(s.Room.Id, new RoomDraft(s.Floor.Id, "Sala Optb2 Renombrada", "Técnica", Rect(100, 100, 100, 100)));
            Assert.True(r.Succeeded, r.ToString());
        });

        // Sacar el rack de la sala (cambia Rack.RoomId).
        await AssertReloadsAsync("Mover el rack a otra sala", async () =>
        {
            var r = await sites.PlaceRackAsync(s.Floor.Id, s.Rack with { Position = new PlanPoint(600, 500) });
            Assert.True(r.Succeeded, r.ToString());
            Assert.NotEqual(s.Room.Id, r.Value!.RoomId);
        });

        // Cables del plano (CableRuns).
        await AssertReloadsAsync("Borrar un tendido", async () =>
        {
            var r = await sites.DeleteCableRunAsync(s.Floor.Id, s.Cable.Id);
            Assert.True(r.Succeeded, r.ToString());
        });

        // Borrar una sala con elementos (sus racks pasan a la DEFAULT). El rack vuelve antes a la sala, fuera de la medida.
        Assert.True((await sites.PlaceRackAsync(s.Floor.Id, s.Rack with { Position = new PlanPoint(150, 130) })).Succeeded);
        await AssertReloadsAsync("Borrar una sala con elementos", async () =>
        {
            var r = await sites.DeleteRoomAsync(s.Room.Id);
            Assert.True(r.Succeeded, r.ToString());
        });
    }

    [Fact]
    public async Task Graph_DeletingAnEmptyRoom_DoesNotReloadTheGraph()
    {
        await using var fx = await OptB2Fixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Optb2 Vacía");
        var sites = fx.Get<ISiteCommandService>();
        var graph = fx.Get<ITraceabilityGraphService>();
        var empty = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Sala Optb2 Sin Nada", "Almacén", Rect(400, 300, 100, 80)))).Value!;
        await graph.GetIndexAsync();
        var version = graph.Version;

        var deleted = await sites.DeleteRoomAsync(empty.Id);

        Assert.True(deleted.Succeeded, deleted.ToString());
        Assert.Equal(version, graph.Version);
        Assert.True(graph.IsLoaded);
    }

    // =====================================================================================================
    // B9 · AsNoTracking / proyecciones dentro de WriteAsync (regresión funcional)
    // =====================================================================================================

    [Fact]
    public async Task RoomAssignment_Reassign_PersistsOnlyChangedElements()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Optb2 Reasigna");
        var s = await AddRoomWithElementsAsync(fx, floor, "R", new PlanRect(100, 100, 200, 100));
        var sites = fx.Get<ISiteCommandService>();

        // Mover la roseta fuera de la sala directamente en la BD (estado «obsoleto»).
        await using (var db = fx.CreateDbContext())
        {
            var outlet = await db.Outlets.SingleAsync(o => o.Id == s.Outlet.OutletId.Value);
            outlet.PlanX = 700;
            outlet.PlanY = 500;
            await db.SaveChangesAsync();
        }

        var result = await sites.ReassignRoomElementsAsync(floor.Id);

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal((0, 1), (result.Value!.RacksReassigned, result.Value.OutletsReassigned));
        await using (var db = fx.CreateDbContext())
        {
            var defaultRoom = await db.Rooms.AsNoTracking().SingleAsync(r => r.FloorId == floor.Id.Value && r.IsDefault);
            Assert.Equal(defaultRoom.Id, (await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == s.Outlet.OutletId.Value)).RoomId);
            Assert.Equal(s.Room.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == s.Rack.RackId.Value)).RoomId);
        }

        // Idempotente: una segunda pasada no cambia nada.
        var again = await sites.ReassignRoomElementsAsync(floor.Id);
        Assert.Equal((0, 0), (again.Value!.RacksReassigned, again.Value.OutletsReassigned));
    }

    [Fact]
    public async Task DeleteRoom_MovesRacksAndOutletsToDefault()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Optb2 Borra");
        var s = await AddRoomWithElementsAsync(fx, floor, "D", new PlanRect(100, 100, 200, 100));

        var deleted = await fx.Get<ISiteCommandService>().DeleteRoomAsync(s.Room.Id);

        Assert.True(deleted.Succeeded, deleted.ToString());
        await using var db = fx.CreateDbContext();
        var defaultRoom = await db.Rooms.AsNoTracking().SingleAsync(r => r.FloorId == floor.Id.Value && r.IsDefault);
        Assert.False(await db.Rooms.AnyAsync(r => r.Id == s.Room.Id.Value));
        Assert.Equal(defaultRoom.Id, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == s.Rack.RackId.Value)).RoomId);
        Assert.Equal(defaultRoom.Id, (await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == s.Outlet.OutletId.Value)).RoomId);
    }

    [Fact]
    public async Task HierarchyMove_FloorAndSite_CountRacksInSql_AndAlignOnlyMisalignedOrganizations()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var moves = fx.Get<IHierarchyMoveService>();
        var (siteA, floorA) = await fx.NewSiteWithFloorAsync("Sede Optb2 Origen");
        var a = await AddRoomWithElementsAsync(fx, floorA, "H", new PlanRect(100, 100, 200, 100));
        var b = await AddRoomWithElementsAsync(fx, floorA, "I", new PlanRect(400, 100, 200, 100));
        var other = await fx.NewOrganizationAsync("Otra Optb2");
        await using (var db = fx.CreateDbContext())
        {
            (await db.Racks.SingleAsync(r => r.Id == a.Rack.RackId.Value)).OrganizationId = other.Id.Value; // desalineado
            (await db.Racks.SingleAsync(r => r.Id == b.Rack.RackId.Value)).OrganizationId = null;           // hereda del sitio
            await db.SaveChangesAsync();
        }

        // Planta → sitio de la misma organización: 2 racks contados en SQL; ninguna organización se toca.
        var (siteC, _) = await fx.NewSiteWithFloorAsync("Sede Optb2 Destino");
        var floorMove = await moves.MoveFloorToSiteAsync(floorA.Id, siteC.Id, new HierarchyMoveOptions(NewLevel: 7, Rename: "P7 Optb2"));
        Assert.True(floorMove.Succeeded, floorMove.ToString());
        Assert.Equal(2, floorMove.Value!.RacksAffected);
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(other.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == a.Rack.RackId.Value)).OrganizationId);
            Assert.Null((await db.Racks.AsNoTracking().SingleAsync(r => r.Id == b.Rack.RackId.Value)).OrganizationId);
        }

        // Sitio → organización: 2 racks afectados; solo el desalineado (no nulo) se alinea. La simulación no cambia nada.
        var beta = await fx.NewOrganizationAsync("Beta Optb2");
        var dry = await moves.MoveSiteToOrganizationAsync(siteC.Id, beta.Id, new HierarchyMoveOptions(DryRun: true));
        Assert.True(dry.Succeeded, dry.ToString());
        Assert.Equal(2, dry.Value!.RacksAffected);
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(other.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == a.Rack.RackId.Value)).OrganizationId);
        }

        var moved = await moves.MoveSiteToOrganizationAsync(siteC.Id, beta.Id);
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal(2, moved.Value!.RacksAffected);
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(beta.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == a.Rack.RackId.Value)).OrganizationId);
            Assert.Null((await db.Racks.AsNoTracking().SingleAsync(r => r.Id == b.Rack.RackId.Value)).OrganizationId);
        }

        _ = siteA;
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private sealed record Scene(FloorDto Floor, RoomDto Room, RackPlacementDto Rack, OutletPlacementDto Outlet, CableRunDto Cable);

    private static string[] Flatten(IReadOnlyList<GlobalSearchGroupDto> groups) =>
        groups.SelectMany(g => g.Items.Select(i => $"{g.Category}|{i.EntityId}|{i.Title}|{i.Subtitle}|{i.TargetPortId}")).ToArray();

    private static string[] Titles(IReadOnlyList<GlobalSearchGroupDto> groups) =>
        groups.SelectMany(g => g.Items).Select(i => i.Title).ToArray();

    private static async Task<FloorPlanSnapshotDto> CaptureAsync(OptB2Fixture fx, FloorId floor)
    {
        var r = await fx.Get<ISiteCommandService>().CaptureFloorPlanSnapshotAsync(floor);
        Assert.True(r.Succeeded, r.ToString());
        return r.Value!;
    }

    private static async Task<Scene> SceneAsync(OptB2Fixture fx, string siteName)
    {
        var sites = fx.Get<ISiteCommandService>();
        var site = await sites.CreateSiteAsync(new SiteDraft(siteName, "Calle Test 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7)));
        Assert.True(site.Succeeded, site.ToString());
        var floor = await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0", 0, 800, 600, 20));
        Assert.True(floor.Succeeded, floor.ToString());
        return await AddRoomWithElementsAsync(fx.Get<ISiteCommandService>(), fx.Get<IRackCommandService>(), fx.Get<IOutletEndpointCommandService>(),
            floor.Value!, "G", new PlanRect(100, 100, 200, 100));
    }

    private static Task<Scene> AddRoomWithElementsAsync(SqliteTestFixture fx, FloorDto floor, string suffix, PlanRect rect) =>
        AddRoomWithElementsAsync(fx.Get<ISiteCommandService>(), fx.Get<IRackCommandService>(), fx.Get<IOutletEndpointCommandService>(), floor, suffix, rect);

    /// <summary>Sala con un rack, una roseta y un cable rack → roseta (como en <c>RoomRotationCommandTests</c>).</summary>
    private static async Task<Scene> AddRoomWithElementsAsync(
        ISiteCommandService sites, IRackCommandService racks, IOutletEndpointCommandService outlets, FloorDto floor, string suffix, PlanRect rect)
    {
        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Id, $"Sala Optb2 {suffix}", "Técnica", RoomGeometryHelper.RectToPolygon(rect)));
        Assert.True(room.Succeeded, room.ToString());
        var rackDto = (await racks.CreateRackAsync(new CreateRackCommand($"RACK-OB2-{suffix}-{Guid.NewGuid():N}"[..20], "P0", 24))).Value!;
        var rackPos = new PlanPoint(rect.X + rect.Width * 0.25, rect.Y + rect.Height * 0.3);
        var rack = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rackDto.Id, rackDto.Name, rackPos, 0));
        Assert.True(rack.Succeeded, rack.ToString());
        Assert.Equal(room.Value!.Id, rack.Value!.RoomId);
        var outletDto = (await outlets.CreateOutletAsync(new OutletDraft($"RJ-OB2-{suffix}-{Guid.NewGuid():N}"[..16], "P0"))).Value!;
        var outlet = await sites.PlaceOutletAsync(floor.Id, outletDto.Id, new PlanPoint(rect.X + rect.Width * 0.8, rect.Y + rect.Height * 0.7));
        Assert.True(outlet.Succeeded, outlet.ToString());
        Assert.Equal(room.Value.Id, outlet.Value!.RoomId);
        var cable = await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, outletDto.Id, rackPos, outlet.Value.Position, CableBendOrder.HorizontalFirst, $"UTP-{suffix}"));
        Assert.True(cable.Succeeded, cable.ToString());
        return new Scene(floor, room.Value, rack.Value, outlet.Value, cable.Value!);
    }
}

/// <summary>
/// Base SQLite en memoria con la semilla demo (sin RACK-PERF-42U), un <see cref="SqlCommandCountingInterceptor"/> en
/// todos los contextos y la fuente del grafo contada (<see cref="CountingTraceabilityGraphSource"/>).
/// </summary>
internal sealed class OptB2Fixture : IAsyncDisposable
{
    private OptB2Fixture(SqliteConnection connection, ServiceProvider services, SqlCommandCountingInterceptor counter, CountingTraceabilityGraphSource source)
    {
        Connection = connection;
        Services = services;
        Counter = counter;
        CountingSource = source;
    }

    public SqliteConnection Connection { get; }

    public ServiceProvider Services { get; }

    public SqlCommandCountingInterceptor Counter { get; }

    public CountingTraceabilityGraphSource CountingSource { get; }

    public static async Task<OptB2Fixture> CreateAsync()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"rackpulse-optb2-{Guid.NewGuid():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        var counter = new SqlCommandCountingInterceptor();
        var services = new ServiceCollection();
        services.AddSingleton(new RackPulseSeedOptions { IncludePerfRack = false });
        services.AddSingleton<CountingTraceabilityGraphSource>(sp =>
            new CountingTraceabilityGraphSource(new SqliteTraceabilityGraphSource(sp.GetRequiredService<IDbContextFactory<RackPulseDbContext>>())));
        services.AddSingleton<ITraceabilityGraphSource>(sp => sp.GetRequiredService<CountingTraceabilityGraphSource>());
        services.AddSqliteData(options => options
            .UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(typeof(RackPulseDbContext).Assembly.GetName().Name))
            .AddInterceptors(counter));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true });

        await using (var db = provider.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContext())
        {
            await db.Database.MigrateAsync();
            await provider.GetRequiredService<IRackPulseDbSeeder>().SeedAsync(db);
        }

        return new OptB2Fixture(connection, provider, counter, provider.GetRequiredService<CountingTraceabilityGraphSource>());
    }

    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Connection.CloseAsync();
        await Connection.DisposeAsync();
    }
}
