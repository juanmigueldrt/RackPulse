using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Repositories;
using RackPulse.Data.Seeding;
using RackPulse.Mock;

namespace RackPulse.Tests;

/// <summary>Migraciones EF Core, persistencia en disco, idempotencia de la semilla, repositorios y servicios de lectura.</summary>
public sealed class SqliteMigrationsAndRepositoriesTests
{
    private const int ExpectedTableCount = 39; // 27 hasta P1 + Organizations, UserInvitations, NamingSchemeRules (P3) + DiscoveryScanRuns, DiscoveryProposals (ORC-257) + SnmpProfiles (ORC-258) + Tags, DeviceTags, SiteTags, NetworkTags (ORC-259) + FloorFurniture (ORC-268) + FloorPlanWalls (editor de planos v2)

    // =====================================================================================================
    // Migraciones
    // =====================================================================================================

    [Fact]
    public async Task Migrate_EmptyInMemoryDatabase_AppliesInitialCreateAndLeavesNothingPending()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        await using var db = fx.CreateDbContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        // InitialCreate + migraciones incrementales (P1SchemaUpdate, P3SchemaUpdate, UxSiteCategory · ORC-236,
        // OutletPinAngle · giro manual de chinchetas, SiteLocationOptional · ORC-251), en orden.
        Assert.Equal(12, applied.Length);
        Assert.EndsWith("_InitialCreate", applied[0]);
        Assert.EndsWith("_P1SchemaUpdate", applied[1]);
        Assert.EndsWith("_P3SchemaUpdate", applied[2]);
        Assert.EndsWith("_UxSiteCategory", applied[3]);
        Assert.EndsWith("_OutletPinAngle", applied[4]);
        Assert.EndsWith("_SiteLocationOptional", applied[5]);
        Assert.EndsWith("_FloorSettings", applied[6]); // ORC-252
        Assert.EndsWith("_Orc257NetworkDiscovery", applied[7]); // ORC-257
        Assert.EndsWith("_Orc258SnmpTopology", applied[8]); // ORC-258
        Assert.EndsWith("_Orc259Tags", applied[9]); // ORC-259
        Assert.EndsWith("_Orc268FloorPlanFurniture", applied[10]); // ORC-268
        Assert.EndsWith("_FloorPlanWalls", applied[11]); // editor de planos v2
        Assert.Equal(db.Database.GetMigrations(), applied);

        var tables = await ListTablesAsync(fx.Connection);
        Assert.Equal(ExpectedTableCount, tables.Count);
        foreach (var name in new[] { "Racks", "Devices", "Ports", "Outlets", "Endpoints", "Connections", "SeedHistory", "ActivityEntries" })
            Assert.Contains(name, tables);

        // Cada tabla del modelo existe y se puede consultar (el modelo coincide con el esquema migrado).
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            Assert.NotNull(table);
            Assert.Contains(table!, tables);
        }
        Assert.Equal(0, await db.Racks.CountAsync());
        Assert.Equal(0, await db.Connections.CountAsync());
        Assert.Equal(0, await db.ActivityEntries.CountAsync());
        Assert.Equal(0, await db.Invoices.CountAsync());

        // Migrar de nuevo es inocuo.
        await db.Database.MigrateAsync();
        Assert.Equal(ExpectedTableCount, (await ListTablesAsync(fx.Connection)).Count);
    }

    [Fact]
    public async Task Migrate_TempFileOnDisk_PersistsDataAcrossIndependentContexts()
    {
        var path = Path.GetTempFileName();
        try
        {
            bool seeded;
            Guid newRackId;
            await using (var services = new ServiceCollection()
                .AddSingleton(new RackPulseSeedOptions { IncludePerfRack = false })
                .AddSqliteData(path)
                .BuildServiceProvider())
            {
                seeded = await services.InitializeRackPulseDatabaseAsync();
                await using var db = await services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContextAsync();
                newRackId = Guid.NewGuid();
                db.Racks.Add(new RackEntity { Id = newRackId, Name = "RACK-DISCO", Location = "Persistencia", HeightU = 12 });
                await db.SaveChangesAsync();
            }

            Assert.True(seeded);
            Assert.True(new FileInfo(path).Length > 0, "El archivo SQLite debería existir y tener contenido");

            // Segunda sesión: contexto independiente sobre el mismo archivo.
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var second = new RackPulseDbContext(options))
            {
                Assert.Empty(await second.Database.GetPendingMigrationsAsync());
                Assert.Equal(3, await second.Racks.CountAsync());
                Assert.True(await second.Racks.AnyAsync(r => r.Id == newRackId && r.Name == "RACK-DISCO"));
                Assert.True(await second.SeedHistory.AnyAsync(s => s.Id == RackPulseDbSeeder.Phase1DemoSeedId));
                Assert.False(await new RackPulseDbSeeder().SeedAsync(second)); // ya sembrada
            }

            await using (var third = new RackPulseDbContext(options))
            {
                Assert.Equal(3, await third.Racks.CountAsync());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    // =====================================================================================================
    // Semilla
    // =====================================================================================================

    [Fact]
    public async Task Seed_RunTwice_IsIdempotent()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var seeder = fx.Get<IRackPulseDbSeeder>();

        await using (var db = fx.CreateDbContext()) Assert.True(await seeder.SeedAsync(db));
        var first = await CountsAsync(fx);
        await using (var db = fx.CreateDbContext()) Assert.False(await seeder.SeedAsync(db));
        var second = await CountsAsync(fx);
        await using (var db = fx.CreateDbContext()) Assert.False(await seeder.SeedAsync(db));
        var third = await CountsAsync(fx);

        Assert.Equal(first, second);
        Assert.Equal(first, third);

        Assert.Equal(2, first["Racks"]);
        Assert.Equal(106, first["Outlets"]);
        Assert.True(first["Devices"] >= 10);
        Assert.True(first["Ports"] > 300);
        Assert.True(first["Endpoints"] > 50);
        Assert.True(first["Connections"] > first["Outlets"]);
        Assert.Equal(1, first["SeedHistory"]);

        // Los 10 módulos de la app tienen datos.
        foreach (var module in new[] { "Sites", "Networks", "PortAssignments", "DeviceTemplates", "Users", "Projects", "Plans", "Invoices", "ActivityEntries", "AppSettings" })
            Assert.True(first[module] > 0, $"El módulo {module} no tiene datos en la semilla");
    }

    [Fact]
    public async Task Seed_NoDuplicateCodesNamesOrIds()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var db = fx.CreateDbContext();

        var outletCodes = await db.Outlets.Select(o => o.Code).ToListAsync();
        Assert.Equal(outletCodes.Count, outletCodes.Distinct().Count());
        var endpointNames = await db.Endpoints.Select(e => e.Name).ToListAsync();
        Assert.Equal(endpointNames.Count, endpointNames.Distinct().Count());
        var portKeys = await db.Ports.Select(p => new { p.DeviceId, p.Face, p.Number }).ToListAsync();
        Assert.Equal(portKeys.Count, portKeys.Distinct().Count());
    }

    [Fact]
    public async Task Seed_WithPerfRack_AddsRackPerf42U()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(includePerfRack: true);
        var racks = await fx.Get<IRackQueryService>().GetRacksAsync();

        Assert.Equal(3, racks.Count);
        var perf = Assert.Single(racks, r => r.Name == "RACK-PERF-42U");
        Assert.Equal(42, perf.HeightU);
        Assert.Equal(34, perf.DeviceCount);
        Assert.Equal(1616, perf.TotalPorts);

        var detail = await fx.Get<IRackQueryService>().GetRackAsync(perf.Id);
        Assert.NotNull(detail);
        Assert.Equal(34, detail!.Devices.Count);
        Assert.Equal(1616, detail.Devices.Sum(d => d.Ports.Count));
        Assert.Equal(detail.Devices.OrderByDescending(d => d.PositionU).Select(d => d.Id), detail.Devices.Select(d => d.Id));

        var traces = await fx.Get<IPortTraceTooltipService>().GetTracesForRackAsync(perf.Id);
        Assert.Equal(1616, traces.Count);
        Assert.Contains(traces.Values, t => t.Completeness == TraceCompleteness.Complete);
        Assert.Contains(traces.Values, t => t.Completeness == TraceCompleteness.MissingPatchCord);
        Assert.Contains(traces.Values, t => t.Completeness == TraceCompleteness.NoWallOutlet);
        Assert.Contains(traces.Values, t => t.Completeness == TraceCompleteness.NoEndpoint);
        Assert.Contains(traces.Values, t => t.Completeness == TraceCompleteness.Free);
    }

    // =====================================================================================================
    // Repositorios
    // =====================================================================================================

    [Fact]
    public async Task RackRepository_CrudAndQueries()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var racks = fx.Get<IRackRepository>();

        var list = await racks.ListAsync();
        Assert.Equal(new[] { "RACK-CPD-01", "RACK-P1-01" }, list.Select(r => r.Name));

        var cpdId = (await fx.RackAsync("RACK-CPD-01")).Value;
        Assert.Equal(42, (await racks.FindAsync(cpdId))!.HeightU);
        Assert.Null(await racks.FindAsync(Guid.NewGuid()));

        var withFront = await racks.GetWithDevicesAsync(cpdId, RackFace.Front);
        Assert.NotNull(withFront);
        Assert.Equal(7, withFront!.Devices.Count);
        Assert.All(withFront.Devices.SelectMany(d => d.Ports), p => Assert.Equal(RackFace.Front, p.Face));
        Assert.Equal(withFront.Devices.OrderByDescending(d => d.PositionU).Select(d => d.Name), withFront.Devices.Select(d => d.Name));
        var withBack = await racks.GetWithDevicesAsync(cpdId, RackFace.Back);
        Assert.Equal(24 + 24 + 48, withBack!.Devices.Sum(d => d.Ports.Count)); // regletas traseras de PP-01/02/03

        var usage = await racks.GetUsageAsync();
        Assert.Equal(7, usage[cpdId].DeviceCount);
        Assert.True(usage[cpdId].UsedPorts > 0 && usage[cpdId].UsedPorts < usage[cpdId].TotalPorts);

        var rack = new RackEntity { Id = Guid.NewGuid(), Name = "RACK-REPO", Location = "Pruebas", HeightU = 12 };
        await racks.AddAsync(rack);
        rack.Location = "Pruebas editado";
        Assert.True(await racks.UpdateAsync(rack));
        Assert.Equal("Pruebas editado", (await racks.FindAsync(rack.Id))!.Location);
        Assert.True(await racks.DeleteAsync(rack.Id));
        Assert.Null(await racks.FindAsync(rack.Id));
        Assert.False(await racks.DeleteAsync(rack.Id));
    }

    [Fact]
    public async Task DeviceAndPortRepositories_Queries()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var devices = fx.Get<IDeviceRepository>();
        var ports = fx.Get<IPortRepository>();
        var cpdId = (await fx.RackAsync("RACK-CPD-01")).Value;

        var inRack = await devices.ListByRackAsync(cpdId);
        Assert.Equal(7, inRack.Count);
        var sw = inRack.Single(d => d.Name == "SW-Core-01");
        Assert.Equal(DeviceKind.Switch, sw.Kind);
        Assert.Equal(38, sw.PositionU);

        var withPorts = await devices.FindAsync(sw.Id, includePorts: true);
        Assert.Equal(52, withPorts!.Ports.Count);
        Assert.Null(await devices.FindAsync(Guid.NewGuid()));

        var pp = inRack.Single(d => d.Name == "PP-01");
        Assert.Equal(24, (await ports.ListByDeviceAsync(pp.Id, RackFace.Front)).Count);
        Assert.Equal(24, (await ports.ListByDeviceAsync(pp.Id, RackFace.Back)).Count);
        Assert.Equal(48, (await ports.ListByDeviceAsync(pp.Id)).Count);

        var detailed = await ports.ListDetailedAsync(RackFace.Front);
        var p14 = Assert.Single(detailed, d => d.DeviceName == "SW-Core-01" && d.Port.Number == 14);
        Assert.Equal("RACK-CPD-01", p14.RackName);
        Assert.Equal(PortLinkState.Up, p14.Port.State);

        var port = p14.Port;
        port.Label = "ETIQUETA-TEST";
        Assert.True(await ports.UpdateAsync(port));
        var labels = await ports.GetLabelsAsync();
        Assert.True(labels.ContainsKey(port.Id));

        // Mover a una U libre.
        Assert.True(await devices.MoveAsync(sw.Id, 10));
        Assert.Equal(10, (await devices.FindAsync(sw.Id))!.PositionU);
    }

    [Fact]
    public async Task OutletEndpointAndConnectionRepositories_Queries()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var outlets = fx.Get<IOutletRepository>();
        var endpoints = fx.Get<IEndpointRepository>();
        var connections = fx.Get<IConnectionRepository>();

        Assert.Equal(106, (await outlets.ListAsync()).Count);
        var r114 = (await fx.OutletAsync("R-114")).Value;
        Assert.Equal("R-114", (await outlets.FindAsync(r114))!.Code);

        var all = await endpoints.ListAsync();
        Assert.NotEmpty(all);
        var pc = (await fx.EndpointAsync("PC-REC-002")).Value;
        Assert.Equal(EndpointKind.Pc, (await endpoints.FindAsync(pc))!.Kind);

        var links = await connections.GetOutletLinksAsync();
        var link = links[r114];
        Assert.Equal("PP-01", link.PanelName);
        Assert.Equal(14, link.PanelPortNumber);
        Assert.Equal(pc, link.EndpointId);
        Assert.Equal("PC-REC-002", link.EndpointName);
        Assert.Null(links[(await fx.OutletAsync("R-120")).Value].EndpointId);

        var sw14 = (await fx.PortAsync("SW-Core-01", 14)).Value;
        var cord = await connections.FindByPortAsync(sw14);
        Assert.NotNull(cord);
        Assert.Equal(ConnectionKind.PatchCable, cord!.Kind);
        Assert.Null(await connections.FindByPortAsync((await fx.PortAsync("SW-Core-01", 29)).Value));

        var structured = await connections.ListAsync(ConnectionKind.StructuredCabling);
        Assert.Equal(106, structured.Count);
        var drops = await connections.ListAsync(ConnectionKind.UserDrop);
        Assert.Equal(all.Count, drops.Count);
        Assert.Equal((await connections.ListAsync()).Count, structured.Count + drops.Count + (await connections.ListAsync(ConnectionKind.PatchCable)).Count);

        // Alta, edición y baja.
        var outlet = new OutletEntity { Id = Guid.NewGuid(), Code = "R-999", Location = "Pruebas" };
        await outlets.AddAsync(outlet);
        outlet.Location = "Pruebas 2";
        Assert.True(await outlets.UpdateAsync(outlet));
        var endpoint = new EndpointEntity { Id = Guid.NewGuid(), Name = "PC-REPO", Kind = EndpointKind.Pc, Ip = "10.99.0.1" };
        await endpoints.AddAsync(endpoint);
        var drop = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.UserDrop, FromOutletId = outlet.Id, ToEndpointId = endpoint.Id };
        await connections.AddAsync(drop);
        Assert.Equal(endpoint.Id, (await connections.GetOutletLinksAsync())[outlet.Id].EndpointId);

        Assert.True(await connections.DeleteAsync(drop.Id));
        endpoint.Ip = "10.99.0.2";
        Assert.True(await endpoints.UpdateAsync(endpoint));
        Assert.Equal("10.99.0.2", (await endpoints.FindAsync(endpoint.Id))!.Ip);
        Assert.True(await endpoints.DeleteAsync(endpoint.Id));
        Assert.True(await outlets.DeleteAsync(outlet.Id));
        Assert.Null(await outlets.FindAsync(outlet.Id));
        Assert.Null(await endpoints.FindAsync(endpoint.Id));
    }

    // =====================================================================================================
    // Servicios de lectura
    // =====================================================================================================

    [Fact]
    public async Task RackQueryService_MatchesMockForSeededRacks()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sqlite = fx.Get<IRackQueryService>();
        var mock = new MockNetworkDataService();

        var expected = await mock.GetRacksAsync();
        var actual = await sqlite.GetRacksAsync();
        // La ubicación legible procede de MockWorkspaceStore (locales/plantas), no del mock de red: se compara el resto.
        Assert.Equal(expected.Select(r => r with { Location = "" }), actual.Select(r => r with { Location = "" }));
        Assert.All(actual, r => Assert.False(string.IsNullOrWhiteSpace(r.Location)));

        foreach (var summary in expected)
        {
            var e = (await mock.GetRackAsync(summary.Id))!;
            var a = (await sqlite.GetRackAsync(summary.Id))!;
            Assert.Equal((e.Id, e.Name, e.HeightU), (a.Id, a.Name, a.HeightU));
            Assert.Equal(e.Devices.Select(d => (d.Id, d.Name, d.Kind, d.PositionU, d.HeightU)), a.Devices.Select(d => (d.Id, d.Name, d.Kind, d.PositionU, d.HeightU)));
            // ORC-218: SQLite proyecta además el cable de cada puerto (el mock de red no lo modela): se compara el resto.
            Assert.Equal(e.Devices.SelectMany(d => d.Ports), a.Devices.SelectMany(d => d.Ports).Select(p => p with { Cable = null }));
            Assert.Contains(a.Devices.SelectMany(d => d.Ports), p => p.Cable is not null);
        }

        Assert.Null(await sqlite.GetRackAsync(new RackId(Guid.NewGuid())));
        Assert.Equal((await mock.GetWallOutletsAsync()).Count, (await sqlite.GetWallOutletsAsync()).Count);
        Assert.Equal((await mock.GetEndpointsAsync()).Count, (await sqlite.GetEndpointsAsync()).Count);
    }

    [Fact]
    public async Task GlobalSearch_FindsOutletIpAndMacInAnyFormat()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var search = fx.Get<IGlobalSearchService>();

        var outlet = await search.SearchAsync("R-108");
        var outletGroup = Assert.Single(outlet, g => g.Category == GlobalSearchCategory.Outlet);
        Assert.Equal((await fx.OutletAsync("R-108")).Value, outletGroup.Items[0].EntityId);
        Assert.Equal("Rosetas", outletGroup.Header);

        EndpointEntity target;
        await using (var db = fx.CreateDbContext())
            target = await db.Endpoints.AsNoTracking().SingleAsync(e => e.Ip == "10.1.20.14");

        var byIp = await search.SearchAsync("10.1.20.14");
        Assert.Contains(byIp.Where(g => g.Category == GlobalSearchCategory.Endpoint).SelectMany(g => g.Items), i => i.EntityId == target.Id);

        var mac = target.Mac!;
        foreach (var query in new[] { mac, mac.Replace(":", ""), mac.Replace(':', '-').ToLowerInvariant() })
        {
            var byMac = await search.SearchAsync(query);
            var hit = byMac.Where(g => g.Category == GlobalSearchCategory.Endpoint).SelectMany(g => g.Items).FirstOrDefault();
            Assert.True(hit is not null, $"La búsqueda por MAC '{query}' no encontró equipos finales");
            Assert.Equal(target.Id, hit!.EntityId);
        }

        Assert.Empty(await search.SearchAsync("zzz-no-existe-zzz"));
        var rack = await search.SearchAsync("RACK-CPD");
        Assert.Contains(rack, g => g.Category == GlobalSearchCategory.Rack);
    }

    [Fact]
    public async Task GraphSource_LoadsSeedSnapshotWithoutBuildIssues()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var snapshot = await fx.Get<ITraceabilityGraphSource>().LoadSnapshotAsync();
        var index = GraphIndex.Build(snapshot);

        Assert.Empty(index.BuildIssues);
        await using var db = fx.CreateDbContext();
        var backPanelPorts = await db.Ports.CountAsync(p => p.Face == RackFace.Back && p.Device!.Kind == DeviceKind.PatchPanel);
        Assert.Equal(await db.Ports.CountAsync() - backPanelPorts + await db.Outlets.CountAsync() + await db.Endpoints.CountAsync(), index.NodeCount);
        Assert.Equal(await db.Connections.CountAsync(c => c.Status != ConnectionStatus.Planned), index.EdgeCount);
        Assert.Empty(index.FindCycles());
    }

    private static async Task<List<string>> ListTablesAsync(SqliteConnection connection)
    {
        var tables = new List<string>();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory' ORDER BY name";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        return tables;
    }

    private static async Task<Dictionary<string, int>> CountsAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return new Dictionary<string, int>
        {
            ["Racks"] = await db.Racks.CountAsync(),
            ["Devices"] = await db.Devices.CountAsync(),
            ["Ports"] = await db.Ports.CountAsync(),
            ["Outlets"] = await db.Outlets.CountAsync(),
            ["Endpoints"] = await db.Endpoints.CountAsync(),
            ["Connections"] = await db.Connections.CountAsync(),
            ["CableRuns"] = await db.CableRuns.CountAsync(),
            ["Sites"] = await db.Sites.CountAsync(),
            ["Floors"] = await db.Floors.CountAsync(),
            ["Rooms"] = await db.Rooms.CountAsync(),
            ["Networks"] = await db.Networks.CountAsync(),
            ["Wlans"] = await db.Wlans.CountAsync(),
            ["PortAssignments"] = await db.PortAssignments.CountAsync(),
            ["DeviceTemplates"] = await db.DeviceTemplates.CountAsync(),
            ["TemplatePorts"] = await db.TemplatePorts.CountAsync(),
            ["Roles"] = await db.Roles.CountAsync(),
            ["Users"] = await db.Users.CountAsync(),
            ["Projects"] = await db.Projects.CountAsync(),
            ["Plans"] = await db.Plans.CountAsync(),
            ["Customers"] = await db.Customers.CountAsync(),
            ["Subscriptions"] = await db.Subscriptions.CountAsync(),
            ["Invoices"] = await db.Invoices.CountAsync(),
            ["ActivityEntries"] = await db.ActivityEntries.CountAsync(),
            ["AppSettings"] = await db.AppSettings.CountAsync(),
            ["SeedHistory"] = await db.SeedHistory.CountAsync(),
        };
    }
}
