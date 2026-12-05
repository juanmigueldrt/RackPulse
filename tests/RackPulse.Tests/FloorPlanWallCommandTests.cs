using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using RackPulse.Core.FloorPlan;
using RackPulse.Data.Commands;
using RackPulse.Data.Persistence;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>Editor de planos v2 — paredes rectas y curvas: comandos, undo, exportación y migración.</summary>
public sealed class FloorPlanWallCommandTests
{
    private static FloorPlanWallDraft Wall(double x1 = 0, double y1 = 0, double x2 = 100, double y2 = 0, double sweep = 0, string label = "")
        => new(new PlanPoint(x1, y1), new PlanPoint(x2, y2), sweep, 15, 2.8, WallKind.Solid, label);

    private static async Task<IReadOnlyList<FloorPlanWallDto>> WallsAsync(SqliteTestFixture fx, FloorId floor)
        => (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor))!.Walls ?? Array.Empty<FloorPlanWallDto>();

    private static async Task<FloorPlanWallDto> AddAsync(SqliteTestFixture fx, FloorId floor, FloorPlanWallDraft draft)
    {
        var r = await fx.Get<ISiteCommandService>().CreateWallAsync(floor, draft);
        Assert.True(r.Succeeded, r.ToString());
        return r.Value!;
    }

    private static async Task<FloorDto> FloorAsync(SqliteTestFixture fx, string site)
        => (await fx.NewSiteWithFloorAsync(site)).Item2;

    [Fact]
    public async Task CreateUpdateSplitDelete_Persist_InOrder()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes CRUD");
        var sites = fx.Get<ISiteCommandService>();

        var a = await AddAsync(fx, floor.Id, Wall(label: " A "));
        var b = await AddAsync(fx, floor.Id, Wall(0, 50, 100, 50, 90, "B"));
        Assert.Equal(new[] { 0, 1 }, new[] { a.SortOrder, b.SortOrder });
        Assert.Equal("A", a.Label);
        Assert.Equal(new[] { "A", "B" }, (await WallsAsync(fx, floor.Id)).Select(w => w.Label));

        var upd = await sites.UpdateWallAsync(a.Id, FloorPlanWallDraft.From(a) with { ThicknessCm = 25, Kind = WallKind.Glass, SweepDeg = -60 });
        Assert.True(upd.Succeeded, upd.ToString());
        var stored = (await WallsAsync(fx, floor.Id)).First(w => w.Id == a.Id);
        Assert.Equal((25d, WallKind.Glass, -60d), (stored.ThicknessCm, stored.Kind, stored.SweepDeg));

        var split = await sites.SplitWallAsync(a.Id, 0.5);
        Assert.True(split.Succeeded, split.ToString());
        var (h1, h2) = (split.Value![0], split.Value[1]);
        Assert.Equal(h1.P2, h2.P1);
        Assert.Equal(-30, h1.SweepDeg, 9);
        Assert.Equal(-30, h2.SweepDeg, 9);
        Assert.Equal((25d, WallKind.Glass), (h2.ThicknessCm, h2.Kind));
        var all = await WallsAsync(fx, floor.Id);
        Assert.Equal(3, all.Count);
        Assert.Equal(new[] { 0, 1, 2 }, all.Select(w => w.SortOrder));
        Assert.Equal(new[] { h1.Id, h2.Id, b.Id }, all.Select(w => w.Id));

        Assert.True((await sites.DeleteWallsAsync(new[] { h1.Id, b.Id })).Succeeded);
        Assert.Equal(new[] { h2.Id }, (await WallsAsync(fx, floor.Id)).Select(w => w.Id));
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.SplitWallAsync(h2.Id, 1)).ErrorCode);
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.DeleteWallsAsync(Array.Empty<FloorPlanWallId>())).ErrorCode);
    }

    [Fact]
    public async Task InvalidDrafts_AreRejected_WithoutTouchingTheDatabase()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Invalid");
        var sites = fx.Get<ISiteCommandService>();
        foreach (var bad in new[]
        {
            Wall() with { P1 = new PlanPoint(double.NaN, 0) },
            Wall(0, 0, 0, 0),
            Wall(sweep: 181),
            Wall(sweep: double.NaN),
            Wall() with { ThicknessCm = 0 },
            Wall() with { ThicknessCm = 201 },
            Wall() with { HeightM = 0 },
            Wall() with { Kind = (WallKind)99 },
            Wall(label: new string('x', 129)),
        })
        {
            var r = await sites.CreateWallAsync(floor.Id, bad);
            Assert.True(r.Failed);
            Assert.Equal(CommandErrorCode.InvalidInput, r.ErrorCode);
        }
        Assert.Empty(await WallsAsync(fx, floor.Id));
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.CreateWallAsync(floor.Id, null!)).ErrorCode);
    }

    [Fact]
    public async Task OtherOrganization_SeesWallsAsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Org");
        var wall = await AddAsync(fx, floor.Id, Wall());
        var org = await fx.NewOrganizationAsync("Org ajena paredes");
        await fx.SwitchOrganizationAsync(org.Id);

        var sites = fx.Get<ISiteCommandService>();
        Assert.Equal(CommandErrorCode.NotFound, (await sites.CreateWallAsync(floor.Id, Wall())).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.UpdateWallAsync(wall.Id, FloorPlanWallDraft.From(wall))).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.SplitWallAsync(wall.Id)).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.DeleteWallsAsync(new[] { wall.Id })).ErrorCode);
    }

    [Fact]
    public async Task Viewer_IsDenied_OnEveryWallCommand()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Permisos");
        var wall = await AddAsync(fx, floor.Id, Wall());
        await fx.SwitchToAsync("Sara Benítez");

        var sites = fx.Get<ISiteCommandService>();
        AssertDenied(await sites.CreateWallAsync(floor.Id, Wall()));
        AssertDenied(await sites.UpdateWallAsync(wall.Id, FloorPlanWallDraft.From(wall) with { Label = "x" }));
        AssertDenied(await sites.SplitWallAsync(wall.Id));
        AssertDenied(await sites.DeleteWallsAsync(new[] { wall.Id }));
        Assert.Single(await WallsAsync(fx, floor.Id));
    }

    [Fact]
    public async Task DeleteFloor_CascadesWalls()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes DelFloor");
        await AddAsync(fx, floor.Id, Wall());
        await using (var db = fx.CreateDbContext()) Assert.Equal(1, await db.FloorPlanWalls.CountAsync(x => x.FloorId == floor.Id.Value));
        var del = await fx.Get<ISiteCommandService>().DeleteFloorAsync(floor.Id, force: true);
        Assert.True(del.Succeeded, del.ToString());
        await using var db2 = fx.CreateDbContext();
        Assert.Equal(0, await db2.FloorPlanWalls.CountAsync(x => x.FloorId == floor.Id.Value));
    }

    [Fact]
    public async Task Commands_RecordActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Actividad");
        var sites = fx.Get<ISiteCommandService>();
        var w = await AddAsync(fx, floor.Id, Wall(label: "Fachada"));
        await sites.UpdateWallAsync(w.Id, FloorPlanWallDraft.From(w) with { ThicknessCm = 35 });
        await sites.SplitWallAsync(w.Id);
        var walls = await WallsAsync(fx, floor.Id);
        await sites.DeleteWallsAsync(walls.Select(x => x.Id).ToArray());

        await using var db = fx.CreateDbContext();
        var texts = await db.ActivityEntries.AsNoTracking().Select(a => a.Message).ToListAsync();
        foreach (var prefix in new[] { "Pared añadida", "Pared editada", "Pared dividida", "Pared eliminada" })
            Assert.Contains(texts, t => t.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Undo_Redo_RestoreCreateEditSplitAndDeleteExactly()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Undo");
        var sites = fx.Get<ISiteCommandService>();

        async Task<(FloorPlanSnapshotDto Before, FloorPlanSnapshotDto After)> Step(Func<Task> op)
        {
            var before = (await sites.CaptureFloorPlanSnapshotAsync(floor.Id)).Value!;
            await op();
            return (before, (await sites.CaptureFloorPlanSnapshotAsync(floor.Id)).Value!);
        }

        async Task AssertUndoRedo((FloorPlanSnapshotDto Before, FloorPlanSnapshotDto After) step)
        {
            var hb = FloorPlanSnapshotHasher.Compute(step.Before);
            var ha = FloorPlanSnapshotHasher.Compute(step.After);
            Assert.NotEqual(hb, ha);
            var undo = await sites.RestoreFloorPlanSnapshotAsync(floor.Id, step.Before, ha, "Deshacer");
            Assert.True(undo.Succeeded, undo.ToString());
            Assert.Equal(hb, FloorPlanSnapshotHasher.Compute(undo.Value!));
            var redo = await sites.RestoreFloorPlanSnapshotAsync(floor.Id, step.After, hb, "Rehacer");
            Assert.True(redo.Succeeded, redo.ToString());
            Assert.Equal(ha, FloorPlanSnapshotHasher.Compute(redo.Value!));
        }

        FloorPlanWallDto a = null!;
        var create = await Step(async () => a = await AddAsync(fx, floor.Id, Wall(sweep: 90, label: "A")));
        await AssertUndoRedo(create);
        Assert.Single(await WallsAsync(fx, floor.Id));

        var edit = await Step(async () => Assert.True((await sites.UpdateWallAsync(a.Id, FloorPlanWallDraft.From(a) with { SweepDeg = -45, ThicknessCm = 35, Kind = WallKind.Light })).Succeeded));
        await AssertUndoRedo(edit);

        var split = await Step(async () => Assert.True((await sites.SplitWallAsync(a.Id, 0.25)).Succeeded));
        await AssertUndoRedo(split);
        Assert.Equal(2, (await WallsAsync(fx, floor.Id)).Count);

        var ids = (await WallsAsync(fx, floor.Id)).Select(w => w.Id).ToArray();
        var delete = await Step(async () => Assert.True((await sites.DeleteWallsAsync(ids)).Succeeded));
        await AssertUndoRedo(delete);
        Assert.Empty(await WallsAsync(fx, floor.Id));

        var now = (await sites.CaptureFloorPlanSnapshotAsync(floor.Id)).Value!;
        Assert.True((await sites.RestoreFloorPlanSnapshotAsync(floor.Id, delete.Before, FloorPlanSnapshotHasher.Compute(now), "Deshacer")).Succeeded);
        Assert.Equal(2, (await WallsAsync(fx, floor.Id)).Count);
    }

    [Fact]
    public async Task Undo_WithStaleHash_ConflictsAndLeavesWallsUntouched()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Conflict");
        var sites = fx.Get<ISiteCommandService>();
        var before = (await sites.CaptureFloorPlanSnapshotAsync(floor.Id)).Value!;
        await AddAsync(fx, floor.Id, Wall());
        var r = await sites.RestoreFloorPlanSnapshotAsync(floor.Id, before, "no-coincide", "Deshacer");
        Assert.Equal(SqliteWorkspaceCommandService.PlanUndoConflictCode, r.ErrorCode);
        Assert.Single(await WallsAsync(fx, floor.Id));
    }

    [Fact]
    public void Hasher_FloorWithoutWalls_IsUnchanged_AndWallsChangeIt()
    {
        var id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var plain = new FloorPlanSnapshotDto(new FloorId(id), Array.Empty<RoomSnapshotDto>(), Array.Empty<RackPlanSnapshotDto>(),
            Array.Empty<OutletPlanSnapshotDto>(), Array.Empty<AssignmentPlanSnapshotDto>(), Array.Empty<CableRunSnapshotDto>());
        // Formato canónico anterior a las paredes: solo la línea «floor:».
        var legacy = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"floor:{id:N}\n"))).ToLowerInvariant();
        Assert.Equal(legacy, FloorPlanSnapshotHasher.Compute(plain));
        Assert.Equal(legacy, FloorPlanSnapshotHasher.Compute(plain with { Walls = Array.Empty<WallPlanSnapshotDto>() }));
        Assert.Equal(legacy, FloorPlanSnapshotHasher.Compute(plain with { Walls = null }));

        var w = new WallPlanSnapshotDto(new FloorPlanWallId(Guid.NewGuid()), 0, 0, 100, 0, 0, 15, 2.8, WallKind.Solid, 0, "");
        var withOne = FloorPlanSnapshotHasher.Compute(plain with { Walls = new[] { w } });
        Assert.NotEqual(legacy, withOne);
        Assert.NotEqual(withOne, FloorPlanSnapshotHasher.Compute(plain with { Walls = new[] { w with { SweepDeg = 90 } } }));
        Assert.NotEqual(withOne, FloorPlanSnapshotHasher.Compute(plain with { Walls = new[] { w with { Kind = WallKind.Glass } } }));
    }

    [Fact]
    public async Task Json_RoundTrip_PreservesWalls_ForMergeAndReplaceAll()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Json");
        var a = await AddAsync(fx, floor.Id, new FloorPlanWallDraft(new PlanPoint(10, 20), new PlanPoint(210, 20), -120, 25, 3.1, WallKind.Glass, "Mampara"));
        var port = fx.Get<IInfrastructureJsonPortService>();
        var json = await port.ExportAllToJsonAsync();
        Assert.Contains("\"walls\"", json);

        Assert.True((await fx.Get<ISiteCommandService>().DeleteWallsAsync(new[] { a.Id })).Succeeded);
        Assert.Empty(await WallsAsync(fx, floor.Id));

        var preview = await port.PreviewImportFromJsonAsync(json);
        Assert.Contains(preview.Changes, c => c.Entity == "Paredes" && c.ToCreate == 1);
        var merge = await port.ApplyImportFromJsonAsync(json);
        Assert.True(merge.Succeeded, merge.ErrorMessage);
        Assert.Equal(a, Assert.Single(await WallsAsync(fx, floor.Id)));

        var replace = await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(replace.Succeeded, replace.ErrorMessage);
        Assert.Equal(a, Assert.Single(await WallsAsync(fx, floor.Id)));
    }

    [Fact]
    public async Task Json_PackageWithoutWalls_StillImports()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var json = await port.ExportAllToJsonAsync();
        var legacy = System.Text.RegularExpressions.Regex.Replace(json, "\"walls\"\\s*:\\s*\\[\\s*\\]\\s*,?", string.Empty);
        Assert.DoesNotContain("\"walls\"", legacy);
        var r = await port.ApplyImportFromJsonAsync(legacy, InfrastructureImportMode.ReplaceAll);
        Assert.True(r.Succeeded, r.ErrorMessage);
    }

    [Fact]
    public async Task PlanWorldBounds_IncludesWalls()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await FloorAsync(fx, "Sede Paredes Bounds");
        await AddAsync(fx, floor.Id, Wall(-500, -500, -300, -500, 180));
        var plan = (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!;
        var b = PlanWorldBounds.Compute(plan);
        Assert.True(b.X <= -500 && b.Y <= -500);
    }

    [Fact]
    public async Task Migration_UpgradeFromOrc268_KeepsData_AddsWalls_AndIsHealthy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"walls-{Guid.NewGuid():N}.db");
        const string previous = "20261204185501_Orc268FloorPlanFurniture";
        static string G() => Guid.NewGuid().ToString().ToUpperInvariant();
        string site = G(), floor = G(), room = G(), rack = G();
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                Assert.EndsWith("_FloorPlanWalls", (await db.Database.GetPendingMigrationsAsync()).Single());
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await InsertAsync(connection, "Sites", ("Id", site), ("Name", "S-UP"));
                await InsertAsync(connection, "Floors", ("Id", floor), ("SiteId", site), ("Name", "P0"), ("Level", 0));
                await InsertAsync(connection, "Rooms", ("Id", room), ("FloorId", floor), ("Name", "Sala-UP"), ("OutlineJson", "[]"));
                await InsertAsync(connection, "Racks", ("Id", rack), ("Name", "R-UP"), ("HeightU", 42));
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                Assert.Equal("Sala-UP", (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == Guid.Parse(room))).Name);
                Assert.Equal("R-UP", (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == Guid.Parse(rack))).Name);
                Assert.Equal(0, await db.FloorPlanWalls.CountAsync());

                db.FloorPlanWalls.Add(new RackPulse.Data.Entities.FloorPlanWallEntity
                {
                    Id = Guid.NewGuid(), FloorId = Guid.Parse(floor), X2 = 10, ThicknessCm = 15, HeightM = 2.8, Kind = WallKind.Light,
                    CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();

                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var integrity = connection.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check";
                Assert.Equal("ok", (string)(await integrity.ExecuteScalarAsync())!);
                await using var fk = connection.CreateCommand();
                fk.CommandText = "PRAGMA foreign_key_check";
                await using var reader = await fk.ExecuteReaderAsync();
                Assert.False(await reader.ReadAsync(), "foreign_key_check debe estar vacío");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static async Task InsertAsync(System.Data.Common.DbConnection connection, string table, params (string Column, object Value)[] values)
    {
        var given = values.ToDictionary(v => v.Column, v => v.Value);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = $"SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('{table}')";
            await using var r = await info.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var name = r.GetString(0);
                if (given.ContainsKey(name) || r.GetInt32(2) == 0 || !r.IsDBNull(3)) continue;
                given[name] = r.GetString(1).ToUpperInvariant() is "INTEGER" or "REAL" ? 0 : "x";
            }
        }

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"INSERT INTO {table} ({string.Join(", ", given.Keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", given.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var v in given.Values) cmd.Parameters.Add(new SqliteParameter($"$p{n++}", v));
        await cmd.ExecuteNonQueryAsync();
    }
}
