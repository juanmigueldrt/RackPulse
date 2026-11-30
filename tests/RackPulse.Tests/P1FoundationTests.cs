using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;
using RackPulse.Data.Persistence;
using RackPulse.Data.Security;
using RackPulse.Data.Seeding;

namespace RackPulse.Tests;

/// <summary>Ola P1-0: migración incremental, inventario, plano/escala, geometría de salas, sesión/permisos y PDF.</summary>
public sealed class P1FoundationTests
{
    // =====================================================================================================
    // Migración incremental InitialCreate → P1SchemaUpdate sobre un archivo SQLite real
    // =====================================================================================================

    [Fact]
    public async Task Migration_P1SchemaUpdate_UpgradesRealFileDatabaseCreatedWithInitialCreate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"p1-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            const string site = "11111111-1111-1111-1111-111111111111";
            const string floor = "22222222-2222-2222-2222-222222222222";
            const string room = "33333333-3333-3333-3333-333333333333";
            const string lroom = "33333333-3333-3333-3333-444444444444";
            const string rack = "55555555-5555-5555-5555-555555555555";
            const string device = "66666666-6666-6666-6666-666666666666";
            const string user = "77777777-7777-7777-7777-777777777777";

            // 1) Base «antigua»: solo InitialCreate y datos insertados con el esquema de entonces.
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync("20261128161817_InitialCreate");
                Assert.Equal(new[] { "20261128161817_InitialCreate" }, await db.Database.GetAppliedMigrationsAsync());
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $$"""
                    INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{{site}}', 'Sede', 'Calle 1', 'Madrid', 'Operativo', 40.4, -3.7, NULL, 0);
                    INSERT INTO Floors (Id, SiteId, Name, Level, PlanWidthPx, PlanHeightPx, PxPerMeter) VALUES ('{{floor}}', '{{site}}', 'P0', 0, 800, 600, 20);
                    INSERT INTO Rooms (Id, FloorId, Name, Category, OutlineJson, SortOrder) VALUES ('{{room}}', '{{floor}}', 'CPD', 'Técnica', '[{"x":0,"y":0},{"x":200,"y":0},{"x":200,"y":200},{"x":0,"y":200}]', 0);
                    INSERT INTO Rooms (Id, FloorId, Name, Category, OutlineJson, SortOrder) VALUES ('{{lroom}}', '{{floor}}', 'Nave', 'Almacén', '[{"x":200,"y":0},{"x":800,"y":0},{"x":800,"y":600},{"x":400,"y":600},{"x":400,"y":300},{"x":200,"y":300}]', 1);
                    INSERT INTO Racks (Id, Name, Location, HeightU, FloorId, PlanX, PlanY, RotationDeg, FootprintWidthPx, FootprintDepthPx) VALUES ('{{rack}}', 'RACK-OLD', 'P0', 42, '{{floor}}', 100, 100, 0, 44, 56);
                    INSERT INTO Devices (Id, RackId, Name, Kind, Model, PositionU, HeightU, TemplateId, PoeBudgetWatts, Notes) VALUES ('{{device}}', '{{rack}}', 'SW-OLD', 'Switch', 'Switch 24', 1, 1, NULL, NULL, NULL);
                    INSERT INTO Users (Id, Name, Email, Role, Permissions, Active, LastSeen, Scope, SortOrder) VALUES ('{{user}}', 'Admin Antiguo', 'admin.old@example.com', 'Admin', 95, 1, NULL, 'Acceso total', 0);
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // 2) Arranque de la versión actual: MigrateAsync aplica P1SchemaUpdate (y las incrementales posteriores, P3) +
            //    ajustes de datos idempotentes.
            await using (var db = new RackPulseDbContext(options))
            {
                Assert.Equal("20261129194855_P1SchemaUpdate", (await db.Database.GetPendingMigrationsAsync()).First());
                var seeded = await RackPulseDatabaseInitializer.MigrateAndSeedAsync(db);
                Assert.False(seeded); // ya había datos: la semilla demo no se aplica
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                Assert.Equal(db.Database.GetMigrations().Count(), (await db.Database.GetAppliedMigrationsAsync()).Count());
            }

            // 3) Datos antiguos intactos y columnas nuevas con valores seguros.
            await using (var db = new RackPulseDbContext(options))
            {
                var d = await db.Devices.SingleAsync();
                Assert.Equal("SW-OLD", d.Name);
                Assert.Equal(string.Empty, d.Manufacturer);
                Assert.Null(d.SerialNumber);
                Assert.Null(d.PurchaseDate);

                var u = await db.Users.SingleAsync();
                Assert.Equal(ScopeLevel.Global, u.ScopeLevel);
                Assert.Null(u.ScopeResourceId);
                Assert.True(LocalPasswordHasher.Verify("admin", u.PasswordHash));

                var f = await db.Floors.SingleAsync();
                Assert.Equal(20, f.PxPerMeter);
                Assert.Null(f.FloorPlanImagePath);

                var rooms = await db.Rooms.OrderBy(r => r.SortOrder).ToListAsync();
                Assert.Equal(3, rooms.Count);
                Assert.Equal(RoomShapeKind.Rectangle, rooms.Single(r => r.Name == "CPD").ShapeKind);
                Assert.Equal(RoomShapeKind.Polygon, rooms.Single(r => r.Name == "Nave").ShapeKind);
                var def = Assert.Single(rooms, r => r.IsDefault);
                Assert.Equal("DEFAULT", def.Name);
                Assert.Empty(def.Outline);

                Assert.Null((await db.Racks.SingleAsync()).RoomId);
            }

            // 4) Reabrir es idempotente (no duplica la sala DEFAULT).
            await using (var db = new RackPulseDbContext(options))
            {
                await RackPulseDatabaseInitializer.MigrateAndSeedAsync(db);
                Assert.Equal(1, await db.Rooms.CountAsync(r => r.IsDefault));
            }

            // 5) Integridad física del archivo migrado y esquema P1 presente (columnas e índices nuevos).
            await using (var raw = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                await raw.OpenAsync();
                Assert.Equal(new[] { "ok" }, await QueryColumnAsync(raw, "PRAGMA integrity_check"));
                Assert.Empty(await QueryColumnAsync(raw, "PRAGMA foreign_key_check"));

                var expectedColumns = new Dictionary<string, string[]>
                {
                    ["Devices"] = new[] { "Manufacturer", "SerialNumber", "PurchaseDate", "CommissionDate" },
                    ["Users"] = new[] { "PasswordHash", "ScopeLevel", "ScopeResourceId" },
                    ["Rooms"] = new[] { "IsDefault", "ShapeKind" },
                    ["Racks"] = new[] { "RoomId" },
                    ["Floors"] = new[] { "FloorPlanImagePath", "FloorPlanSourceFileName", "FloorPlanMediaType", "FloorPlanWidthPx", "FloorPlanHeightPx" },
                };
                foreach (var (table, columns) in expectedColumns)
                {
                    var actual = await QueryColumnAsync(raw, $"SELECT name FROM pragma_table_info('{table}')");
                    Assert.All(columns, c => Assert.Contains(c, actual));
                }
                var indexes = await QueryColumnAsync(raw, "SELECT name FROM sqlite_master WHERE type = 'index'");
                Assert.Contains("IX_Rooms_FloorId_Default", indexes);
                Assert.Contains("IX_Racks_RoomId", indexes);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private static async Task<List<string>> QueryColumnAsync(SqliteConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync()) values.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        return values;
    }

    // =====================================================================================================
    // Semilla P1
    // =====================================================================================================

    [Fact]
    public async Task Seed_EveryFloorHasOneDefaultRoom_RoomsDoNotOverlap_AndDevicesHaveInventory()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var db = fx.CreateDbContext();

        var floors = await db.Floors.Select(f => f.Id).ToListAsync();
        var rooms = await db.Rooms.AsNoTracking().ToListAsync();
        foreach (var floor in floors)
        {
            Assert.Single(rooms, r => r.FloorId == floor && r.IsDefault);
            var real = rooms.Where(r => r.FloorId == floor && !r.IsDefault)
                .Select(r => r.Outline.Select(v => new PlanPoint(v.X, v.Y)).ToArray()).ToList();
            for (var i = 0; i < real.Count; i++)
                for (var j = i + 1; j < real.Count; j++)
                    Assert.False(RoomGeometryHelper.PolygonIntersects(real[i], real[j]), $"Salas solapadas en la planta {floor}");
        }

        var devices = await db.Devices.AsNoTracking().ToListAsync();
        Assert.All(devices, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Manufacturer));
            Assert.False(string.IsNullOrWhiteSpace(d.SerialNumber));
            Assert.NotNull(d.PurchaseDate);
            Assert.True(d.CommissionDate >= d.PurchaseDate);
        });

        var placed = await db.Racks.AsNoTracking().Where(r => r.FloorId != null).ToListAsync();
        Assert.NotEmpty(placed);
        Assert.All(placed, r => Assert.NotNull(r.RoomId));

        var users = await db.Users.AsNoTracking().ToListAsync();
        Assert.All(users, u => Assert.True(LocalPasswordHasher.Verify(LocalPasswordHasher.DemoPasswordFor(u.Role), u.PasswordHash)));
        Assert.Contains(users, u => u.ScopeLevel == ScopeLevel.Floor && u.ScopeResourceId != null);
    }

    // =====================================================================================================
    // ORC-211 · Inventario de equipos
    // =====================================================================================================

    [Fact]
    public async Task Devices_ManufacturerAndInventory_ArePersistedOnCreateAndUpdate()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var racks = fx.Get<IRackCommandService>();
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var inventory = new DeviceInventoryDto("Cisco", "FOC1234X0AB", new DateOnly(2025, 1, 15), new DateOnly(2025, 2, 1));

        var created = await racks.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 3, 1, "SW-INV-01", "Catalyst 9200",
            PortProfile: DevicePortProfile.Switch24, Inventory: inventory));
        Assert.True(created.Succeeded, created.ToString());
        Assert.Equal(inventory, created.Value!.Inventory);

        // Editar sin inventario conserva el existente; con inventario lo sustituye.
        var renamed = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(created.Value.Id, "SW-INV-01b", "Catalyst 9200", 3, 1));
        Assert.True(renamed.Succeeded, renamed.ToString());
        Assert.Equal("Cisco", renamed.Value!.Inventory!.Manufacturer);
        var changed = await racks.UpdateDeviceAsync(new UpdateDeviceCommand(created.Value.Id, "SW-INV-01b", "Catalyst 9200", 3, 1,
            Inventory: inventory with { Manufacturer = "Cisco Systems", SerialNumber = " " }));
        Assert.Equal("Cisco Systems", changed.Value!.Inventory!.Manufacturer);
        Assert.Null(changed.Value.Inventory.SerialNumber);

        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == created.Value.Id.Value);
            Assert.Equal("Cisco Systems", row.Manufacturer);
            Assert.Equal(new DateOnly(2025, 1, 15), row.PurchaseDate);
            Assert.Equal(new DateOnly(2025, 2, 1), row.CommissionDate);
        }

        // Con plantilla y sin inventario el fabricante sale del Vendor de la plantilla.
        var template = (await fx.Get<IDeviceLibraryService>().GetTemplatesAsync()).First(t => t.Kind == DeviceKind.Switch && t.HeightU == 1);
        var fromTemplate = await racks.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 4, 1, "SW-TPL-01", TemplateId: template.Id));
        Assert.True(fromTemplate.Succeeded, fromTemplate.ToString());
        Assert.Equal(template.Vendor, fromTemplate.Value!.Inventory!.Manufacturer);
    }

    // =====================================================================================================
    // ORC-207/208 · Plantas, plano subido y escala
    // =====================================================================================================

    [Fact]
    public async Task Floors_CreateAddsDefaultRoom_ScaleAndPlanImageArePersisted()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var site = await sites.CreateSiteAsync(new SiteDraft("Sede P1", "Calle P1 1", "Sevilla", "Operativo", new GeoPoint(37.38, -5.98)));
        Assert.True(site.Succeeded, site.ToString());
        var floor = await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0", 0, 800, 600, 40));
        Assert.True(floor.Succeeded, floor.ToString());

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Value!.Id);
        Assert.NotNull(plan!.DefaultRoomId);
        Assert.DoesNotContain(plan.Rooms, r => r.IsDefault);
        var ensured = await sites.EnsureDefaultRoomAsync(floor.Value.Id);
        Assert.Equal(plan.DefaultRoomId, ensured.Value!.Id);
        Assert.True(ensured.Value.IsDefault);

        Assert.True((await sites.UpdateFloorScaleAsync(floor.Value.Id, 0)).Failed);
        Assert.True((await sites.UpdateFloorScaleAsync(floor.Value.Id, -3)).Failed);
        var scaled = await sites.UpdateFloorScaleAsync(floor.Value.Id, 52.5);
        Assert.True(scaled.Succeeded, scaled.ToString());
        Assert.Equal(52.5, scaled.Value!.PxPerMeter);

        var image = await sites.UpdateFloorPlanAsync(floor.Value.Id, new FloorPlanImageDraft(@"C:\data\plans\p0.png", "plano-p0.pdf", "application/pdf", 1600, 1200, FitPlanToImage: true));
        Assert.True(image.Succeeded, image.ToString());
        var floors = await fx.Get<ISiteQueryService>().GetFloorsAsync(site.Value.Id);
        var saved = Assert.Single(floors);
        Assert.Equal(52.5, saved.PxPerMeter);
        Assert.Equal(1600, saved.PlanWidthPx);
        Assert.Equal(new FloorPlanImageDto(@"C:\data\plans\p0.png", "plano-p0.pdf", "application/pdf", 1600, 1200), saved.PlanImage);
        Assert.True((await sites.UpdateFloorPlanAsync(floor.Value.Id, new FloorPlanImageDraft("x.exe", MediaType: "application/x-msdownload"))).Failed);
        Assert.Null((await sites.UpdateFloorPlanAsync(floor.Value.Id, null)).Value!.PlanImage);

        // La sala DEFAULT no se puede borrar.
        Assert.Equal(CommandErrorCode.InUse, (await sites.DeleteRoomAsync(ensured.Value.Id)).ErrorCode);
    }

    // =====================================================================================================
    // ORC-212 · Geometría
    // =====================================================================================================

    [Fact]
    public void Geometry_Helper_HandlesContainmentAdjacencyAndOverlap()
    {
        var a = RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 100, 100));
        var adjacent = RoomGeometryHelper.RectToPolygon(new PlanRect(100, 0, 100, 100));
        var overlapping = RoomGeometryHelper.RectToPolygon(new PlanRect(50, 50, 100, 100));
        var inner = RoomGeometryHelper.RectToPolygon(new PlanRect(25, 25, 10, 10));
        var lShape = new[] { new PlanPoint(0, 0), new PlanPoint(200, 0), new PlanPoint(200, 100), new PlanPoint(100, 100), new PlanPoint(100, 200), new PlanPoint(0, 200) };

        Assert.True(RoomGeometryHelper.PointInPolygon(a, new PlanPoint(50, 50)));
        Assert.True(RoomGeometryHelper.PointInPolygon(a, new PlanPoint(100, 50))); // borde
        Assert.False(RoomGeometryHelper.PointInPolygon(a, new PlanPoint(150, 50)));
        Assert.False(RoomGeometryHelper.PointInPolygon(lShape, new PlanPoint(150, 150)));

        Assert.False(RoomGeometryHelper.PolygonIntersects(a, adjacent));
        Assert.True(RoomGeometryHelper.PolygonIntersects(a, overlapping));
        Assert.True(RoomGeometryHelper.PolygonIntersects(a, inner));
        Assert.True(RoomGeometryHelper.PolygonIntersects(a, a));
        Assert.False(RoomGeometryHelper.PolygonIntersects(lShape, RoomGeometryHelper.RectToPolygon(new PlanRect(120, 120, 50, 50))));

        Assert.Equal(new PlanRect(0, 0, 200, 200), RoomGeometryHelper.ComputeBoundingBox(lShape));
        Assert.Equal(RoomShapeKind.Rectangle, RoomGeometryHelper.ShapeOf(a));
        Assert.Equal(RoomShapeKind.Polygon, RoomGeometryHelper.ShapeOf(lShape));

        var floor = new FloorId(Guid.NewGuid());
        var rooms = new[]
        {
            new RoomDto(new RoomId(Guid.NewGuid()), floor, "DEFAULT", "Sin asignar", Array.Empty<PlanPoint>(), RoomShapeKind.Polygon, IsDefault: true),
            new RoomDto(new RoomId(Guid.NewGuid()), floor, "A", "Oficina", a, RoomShapeKind.Rectangle),
        };
        Assert.Equal("A", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(10, 10))!.Name);
        Assert.Equal("DEFAULT", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(500, 500))!.Name);
        Assert.Equal(100, rooms[1].Width);
    }

    [Fact]
    public async Task Rooms_UpdateGeometry_ReportsOverlaps_AndReassignsElementsWithDefaultFallback()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var site = await sites.CreateSiteAsync(new SiteDraft("Sede Geo", "Calle Geo 1", "Bilbao", "Operativo", new GeoPoint(43.26, -2.93)));
        var floor = (await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0", 0, 800, 600, 40))).Value!;
        var left = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Izquierda", "Oficina", RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 300, 300))))).Value!;
        var right = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Derecha", "Oficina", RoomGeometryHelper.RectToPolygon(new PlanRect(300, 0, 300, 300))))).Value!;
        Assert.Equal(RoomShapeKind.Rectangle, left.ShapeKind);

        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-GEO-01", "P0", 24))).Value!;
        var placed = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(100, 100), 0, 44, 56));
        Assert.True(placed.Succeeded, placed.ToString());
        await using (var db = fx.CreateDbContext())
            Assert.Equal(left.Id.Value, (await db.Racks.SingleAsync(r => r.Id == rack.Id.Value)).RoomId);

        // Solape: aviso por defecto, error si se pide.
        var rejected = await sites.UpdateRoomGeometryAsync(right.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(200, 0, 300, 300), RejectOverlaps: true));
        Assert.True(rejected.Failed);
        Assert.Equal("RoomOverlap", rejected.ErrorCode);

        // Encoger «Izquierda» deja el rack fuera de cualquier sala → DEFAULT.
        var shrunk = await sites.UpdateRoomGeometryAsync(left.Id, new RoomGeometryDraft(RoomShapeKind.Polygon,
            Polygon: new[] { new PlanPoint(150, 0), new PlanPoint(300, 0), new PlanPoint(300, 300), new PlanPoint(200, 300), new PlanPoint(200, 150), new PlanPoint(150, 150) }));
        Assert.True(shrunk.Succeeded, shrunk.ToString());
        Assert.Equal(RoomShapeKind.Polygon, shrunk.Value!.Room.ShapeKind);
        Assert.Equal(1, shrunk.Value.Reassignment!.RacksReassigned);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(shrunk.Value.Reassignment.DefaultRoomId.Value, (await db.Racks.SingleAsync(r => r.Id == rack.Id.Value)).RoomId);

        var overlapWarning = await sites.UpdateRoomGeometryAsync(right.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(250, 0, 300, 300)));
        Assert.True(overlapWarning.Succeeded);
        Assert.True(overlapWarning.HasWarnings);
        Assert.Contains(left.Id, overlapWarning.Value!.OverlappingRooms);

        var again = await sites.ReassignRoomElementsAsync(floor.Id);
        Assert.True(again.Succeeded);
        Assert.Equal(0, again.Value!.RacksReassigned);
    }

    // =====================================================================================================
    // ORC-210 · Sesión y permisos en cascada
    // =====================================================================================================

    [Fact]
    public async Task Session_DefaultsToAdmin_SignInSwitchAndSignOut()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        Assert.False(session.IsAuthenticated);

        var changes = new List<CurrentUserChangedEventArgs>();
        session.CurrentUserChanged += (_, e) => changes.Add(e);
        var admin = await session.EnsureDefaultSessionAsync();
        Assert.Equal("Laura Gómez", admin!.Name);
        Assert.Equal(UserRole.Admin, admin.Role);
        Assert.True(session.IsAuthenticated);

        Assert.True((await session.SignInAsync("carlos.mendez", "wrong")).Failed);
        var carlos = await session.SignInAsync("carlos.mendez", "editor");
        Assert.True(carlos.Succeeded, carlos.ToString());
        Assert.Equal(ScopeLevel.Site, session.CurrentUser!.ScopeLevel);
        Assert.True((await session.SignInAsync("SARA.BENITEZ@acme-industrial.es", "viewer")).Succeeded);
        Assert.True((await session.SignInAsync("nuria.pena", "viewer")).Failed); // inactiva

        var users = await session.GetAvailableUsersAsync();
        Assert.DoesNotContain(users, u => !u.Active);
        var owner = users.Single(u => u.Role == UserRole.Owner);
        Assert.True((await session.SwitchUserAsync(owner.Id)).Succeeded);
        Assert.True((await session.SetPasswordAsync(owner.Id, "nueva-clave")).Succeeded);
        Assert.True((await session.SignInAsync(owner.Email, "nueva-clave")).Succeeded);

        await session.SignOutAsync();
        Assert.False(session.IsAuthenticated);
        Assert.Equal(6, changes.Count);
        Assert.Null(changes[^1].Current);
    }

    [Fact]
    public async Task AppStartup_InitializeDatabase_OpensDefaultAdminSession()
    {
        // Mismo camino que App.OnLaunched: archivo SQLite real + AddSqliteData(path) + InitializeRackPulseDatabase().
        var path = Path.Combine(Path.GetTempPath(), "rackpulse-tests", $"p1-startup-{Guid.NewGuid():N}.db");
        try
        {
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            services.AddSingleton(new RackPulseSeedOptions { IncludePerfRack = false });
            RackPulse.Data.DependencyInjection.ServiceCollectionExtensions.AddSqliteData(services, path);
            await using var provider = services.BuildServiceProvider();
            Assert.True(RackPulse.Data.DependencyInjection.ServiceCollectionExtensions.InitializeRackPulseDatabase(provider));
            var session = provider.GetRequiredService<ICurrentUserService>();
            Assert.True(session.IsAuthenticated);
            Assert.Equal(UserRole.Admin, session.CurrentUser!.Role);
            Assert.True(await provider.GetRequiredService<IPermissionService>().CanAsync(Permission.EditRacks | Permission.ImportExport, ResourceScopeTarget.Organization));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Permissions_CascadeDownTheRealHierarchy()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var session = fx.Get<ICurrentUserService>();
        var permissions = fx.Get<IPermissionService>();
        var users = await session.GetAvailableUsersAsync();

        var cpdDevice = await DeviceOfRackAsync(fx, "RACK-CPD-01"); // HQ · P0
        var p1Device = await DeviceOfRackAsync(fx, "RACK-P1-01");   // HQ · P1
        var p1Port = await fx.PortAsync(p1Device.Name, 1);

        // Sin sesión: nada.
        Assert.False(await permissions.CanAsync(Permission.View));
        Assert.Equal(PermissionErrorCode.NotAuthenticated, (await permissions.EnsureAsync(Permission.View)).ErrorCode);

        // Ancestros reales: Port → Device → Rack → Room → Floor → Site → Organization.
        var chain = await permissions.ResolveAncestryAsync(ResourceScopeTarget.Of(p1Port));
        Assert.Equal(new[] { ResourceScopeKind.Port, ResourceScopeKind.Device, ResourceScopeKind.Rack, ResourceScopeKind.Room, ResourceScopeKind.Floor, ResourceScopeKind.Site, ResourceScopeKind.Organization },
            chain.Select(c => c.Kind).ToArray());

        // Técnico acotado a la planta HQ · P1: edita en P1, no en P0 ni en la organización.
        await session.SwitchUserAsync(users.Single(u => u.Name == "Hugo Medina").Id);
        Assert.True(await permissions.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(p1Port)));
        Assert.True(await permissions.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(p1Device.Id)));
        Assert.False(await permissions.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(cpdDevice.Id)));
        Assert.False(await permissions.CanAsync(Permission.EditRacks, ResourceScopeTarget.Organization));
        Assert.False(await permissions.CanAsync(Permission.ManageUsers));
        Assert.Equal(PermissionErrorCode.Forbidden, (await permissions.EnsureAsync(Permission.EditRacks, ResourceScopeTarget.Of(cpdDevice.Id))).ErrorCode);

        // Técnico acotado al local HQ: ambos racks.
        await session.SwitchUserAsync(users.Single(u => u.Name == "Carlos Méndez").Id);
        Assert.True(await permissions.CanAsync(Permission.EditCabling, ResourceScopeTarget.Of(cpdDevice.Id)));
        Assert.True(await permissions.CanAsync(Permission.EditCabling, ResourceScopeTarget.Of(p1Device.Id)));

        // Lector: solo lectura.
        await session.SwitchUserAsync(users.Single(u => u.Name == "Sara Benítez").Id);
        Assert.True(await permissions.CanAsync(Permission.View, ResourceScopeTarget.Of(p1Device.Id)));
        Assert.False(await permissions.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(p1Device.Id)));

        // Administrador global: todo salvo pagos; propietario: todo.
        await session.SwitchUserAsync(users.Single(u => u.Name == "Laura Gómez").Id);
        Assert.True(await permissions.CanAsync(Permission.EditRacks | Permission.ManageUsers, ResourceScopeTarget.Of(cpdDevice.Id)));
        Assert.False(await permissions.CanAsync(Permission.ManageBilling));
        await session.SwitchUserAsync(users.Single(u => u.Role == UserRole.Owner).Id);
        Assert.True(await permissions.CanAsync(Permission.ManageBilling, ResourceScopeTarget.Organization));
    }

    private static async Task<RackDeviceDto> DeviceOfRackAsync(SqliteTestFixture fx, string rackName)
    {
        var rack = await fx.Get<IRackQueryService>().GetRackAsync(await fx.RackAsync(rackName));
        return rack!.Devices.First(d => d.Kind == DeviceKind.Switch);
    }

    // =====================================================================================================
    // ORC-209 · Dependencias PDF/QR
    // =====================================================================================================

    [Fact]
    public void Pdf_QuestPdfAndQrCoder_GenerateARealPdfWithQr()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        using var qr = new QRCodeGenerator();
        using var data = qr.CreateQrCode("rackpulse://rack/RACK-CPD-01", QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        Assert.True(png.Length > 100);

        var pdf = Document.Create(c => c.Page(page =>
        {
            page.Margin(30);
            page.Content().Column(col =>
            {
                col.Item().Text("RackPulse · RACK-CPD-01");
                col.Item().Width(120).Image(png);
            });
        })).GeneratePdf();
        Assert.True(pdf.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }
}
