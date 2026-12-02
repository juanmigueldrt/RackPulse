using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using RackPulse.Data.Persistence;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-251 — Local sin pin en el mapa: <c>ClearSiteLocationAsync</c>, migración <c>SiteLocationOptional</c> y Export/Import.</summary>
public sealed class Orc251SiteLocationTests
{
    private static async Task<(double Lat, double Lon, bool Has)> RowAsync(SqliteTestFixture fx, SiteId id)
    {
        await using var db = fx.CreateDbContext();
        var s = await db.Sites.AsNoTracking().SingleAsync(x => x.Id == id.Value);
        return (s.Latitude, s.Longitude, s.HasLocation);
    }

    [Fact]
    public async Task ClearSiteLocation_SetsHasLocationFalse_KeepsCoordinates_AndLogsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        var before = await RowAsync(fx, siteId);
        Assert.True(before.Has);
        var activity = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().ClearSiteLocationAsync(siteId);

        Assert.True(result.Succeeded, result.ToString());
        Assert.False(result.Value!.HasLocation);
        var after = await RowAsync(fx, siteId);
        Assert.False(after.Has);
        Assert.Equal((before.Lat, before.Lon), (after.Lat, after.Lon));
        Assert.Equal(activity + 1, await fx.ActivityCountAsync());
        await using var db = fx.CreateDbContext();
        Assert.Contains("Ubicación del local eliminada del mapa", await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync());

        var listed = (await fx.Get<ISiteQueryService>().GetSitesAsync()).Single(s => s.Id == siteId);
        Assert.False(listed.HasLocation);
    }

    [Fact]
    public async Task ClearSiteLocation_IsIdempotent_WithoutExtraActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        var sites = fx.Get<ISiteCommandService>();
        Assert.True((await sites.ClearSiteLocationAsync(siteId)).Succeeded);
        var activity = await fx.ActivityCountAsync();

        var again = await sites.ClearSiteLocationAsync(siteId);

        Assert.True(again.Succeeded, again.ToString());
        Assert.Equal(activity, await fx.ActivityCountAsync());
        Assert.False((await RowAsync(fx, siteId)).Has);
    }

    [Fact]
    public async Task UpdateSiteLocation_AfterClear_RestoresHasLocation()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        var sites = fx.Get<ISiteCommandService>();
        var original = await RowAsync(fx, siteId);
        Assert.True((await sites.ClearSiteLocationAsync(siteId)).Succeeded);

        // Misma posición que la guardada: aun así debe volver a mostrarse.
        var same = await sites.UpdateSiteLocationAsync(siteId, new GeoPoint(original.Lat, original.Lon));
        Assert.True(same.Succeeded, same.ToString());
        Assert.True((await RowAsync(fx, siteId)).Has);

        Assert.True((await sites.ClearSiteLocationAsync(siteId)).Succeeded);
        Assert.True((await sites.UpdateSiteLocationAsync(siteId, new GeoPoint(41.5, 2.1))).Succeeded);
        var row = await RowAsync(fx, siteId);
        Assert.True(row.Has);
        Assert.Equal((41.5, 2.1), (row.Lat, row.Lon));
    }

    [Fact]
    public async Task ClearSiteLocation_WithoutEditRacks_IsDenied()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        await fx.SwitchToAsync("Sara Benítez"); // Viewer
        var activity = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().ClearSiteLocationAsync(siteId);

        Assert.True(result.Failed);
        Assert.True((await RowAsync(fx, siteId)).Has);
        Assert.Equal(activity, await fx.ActivityCountAsync());
    }

    [Fact]
    public async Task ClearSiteLocation_UnknownSite_IsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();

        var result = await fx.Get<ISiteCommandService>().ClearSiteLocationAsync(new SiteId(Guid.NewGuid()));

        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.NotFound, result.ErrorCode);
    }

    [Fact]
    public async Task Migration_SiteLocationOptional_DefaultsExistingSitesToTrue()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"orc251-site-location-{Guid.NewGuid():N}.db");
        const string previous = "20261202090000_OutletPinAngle";
        const string site = "11111111-1111-1111-1111-111111111111";
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                Assert.Equal("_SiteLocationOptional", pending[0][14..]);
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $"INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{site}', 'Sede', 'Calle 1', 'Madrid', 'Operativo', 40.4, -3.7, 'nota', 0);";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var migrated = await db.Sites.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == Guid.Parse(site));
                Assert.True(migrated.HasLocation);
                Assert.Equal(40.4, migrated.Latitude);
            }

            await using var raw = new SqliteConnection($"Data Source={path};Pooling=False");
            await raw.OpenAsync();
            await using var check = raw.CreateCommand();
            check.CommandText = "SELECT \"notnull\", dflt_value FROM pragma_table_info('Sites') WHERE name = 'HasLocation'";
            await using var reader = await check.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(1, reader.GetInt32(0));
            Assert.Equal("1", reader.GetString(1));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task ExportImport_RoundTripsHasLocation_AndOldPackagesDefaultToTrue()
    {
        await using var source = await SqliteTestFixture.CreateAsync();
        var siteId = await source.SiteAsync(HqSiteName);
        Assert.True((await source.Get<ISiteCommandService>().ClearSiteLocationAsync(siteId)).Succeeded);
        var json = await source.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();

        await using (var target = await SqliteTestFixture.CreateAsync(seed: false))
        {
            var applied = await target.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
            Assert.True(applied.Succeeded, applied.ErrorMessage);
            var rows = await target.Get<ISiteQueryService>().GetSitesAsync();
            Assert.False(rows.Single(s => s.Id == siteId).HasLocation);
            Assert.All(rows.Where(s => s.Id != siteId), s => Assert.True(s.HasLocation));
        }

        // Paquete antiguo: sin el campo, todos los locales vuelven a tener ubicación.
        var node = JsonNode.Parse(json)!.AsObject();
        var sitesNode = node.First(p => p.Key.Equals("sites", StringComparison.OrdinalIgnoreCase)).Value!.AsArray();
        foreach (var s in sitesNode)
        {
            var obj = s!.AsObject();
            var key = obj.Select(p => p.Key).Single(k => k.Equals("hasLocation", StringComparison.OrdinalIgnoreCase));
            obj.Remove(key);
        }

        await using var legacy = await SqliteTestFixture.CreateAsync(seed: false);
        var legacyApplied = await legacy.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(node.ToJsonString(), InfrastructureImportMode.ReplaceAll);
        Assert.True(legacyApplied.Succeeded, legacyApplied.ErrorMessage);
        Assert.All(await legacy.Get<ISiteQueryService>().GetSitesAsync(), s => Assert.True(s.HasLocation));
    }
}
