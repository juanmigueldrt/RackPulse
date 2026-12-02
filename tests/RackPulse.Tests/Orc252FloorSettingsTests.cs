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
using RackPulse.Core.Imaging;
using RackPulse.Data.Persistence;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-252 — Ajustes de planta (ID, notas, opacidad, contraste), migración <c>FloorSettings</c> y contraste puro.</summary>
public sealed class Orc252FloorSettingsTests
{
    private static async Task<FloorDto> HqFloorAsync(SqliteTestFixture fx)
    {
        var site = await fx.SiteAsync(HqSiteName);
        return (await fx.Get<ISiteQueryService>().GetFloorsAsync(site)).First();
    }

    [Fact]
    public async Task Migration_FloorSettings_KeepsExistingFloors_WithNullColumns()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"orc252-floor-settings-{Guid.NewGuid():N}.db");
        const string previous = "20261202220003_SiteLocationOptional";
        const string site = "11111111-1111-1111-1111-111111111111";
        const string floor = "22222222-2222-2222-2222-222222222222";
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                Assert.EndsWith("_FloorSettings", pending[0]);
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $"INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{site}', 'Sede', 'Calle 1', 'Madrid', 'Operativo', 40.4, -3.7, 'nota', 0);"
                    + $"INSERT INTO Floors (Id, SiteId, Name, Level, PlanWidthPx, PlanHeightPx, PxPerMeter) VALUES ('{floor}', '{site}', 'P7', 7, 800, 600, 20);";
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                var migrated = await db.Floors.IgnoreQueryFilters().AsNoTracking().SingleAsync(f => f.Id == Guid.Parse(floor));
                Assert.Equal("P7", migrated.Name);
                Assert.Equal(7, migrated.Level);
                Assert.Null(migrated.Code);
                Assert.Null(migrated.Notes);
                Assert.Null(migrated.PlanOpacity);
                Assert.Null(migrated.PlanContrast);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task UpdateFloorSettings_Persists_AndLogsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await HqFloorAsync(fx);
        var activity = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft("27", "27th Floor", floor.Level, "Nota"));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal("27", result.Value!.Code);
        Assert.Equal("Nota", result.Value.Notes);
        Assert.Equal(activity + 1, await fx.ActivityCountAsync());
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Equal("27", plan!.Code);
        Assert.Equal("Nota", plan.Notes);
        Assert.Equal("27th Floor", plan.FloorName);
    }

    [Fact]
    public async Task UpdateFloorSettings_RejectsDuplicateCodeInSameSite_ButAllowsOtherSites()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (site, first) = await fx.NewSiteWithFloorAsync("Sede ORC-252");
        var sites = fx.Get<ISiteCommandService>();
        var second = await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 800, 600, 20));
        Assert.True((await sites.UpdateFloorSettingsAsync(first.Id, new FloorSettingsDraft("A1", "P0", 0, null))).Succeeded);

        var dup = await sites.UpdateFloorSettingsAsync(second.Value!.Id, new FloorSettingsDraft("a1", "P1", 1, null));

        Assert.True(dup.Failed);
        Assert.Equal(CommandErrorCode.Conflict, dup.ErrorCode);
        Assert.True((await sites.UpdateFloorSettingsAsync(first.Id, new FloorSettingsDraft("A1", "P0", 0, "x"))).Succeeded);
        var hq = await HqFloorAsync(fx);
        Assert.True((await sites.UpdateFloorSettingsAsync(hq.Id, new FloorSettingsDraft("A1", hq.Name, hq.Level, null))).Succeeded);
    }

    [Fact]
    public async Task UpdateFloorSettings_ValidatesLengths()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await HqFloorAsync(fx);
        var sites = fx.Get<ISiteCommandService>();

        Assert.True((await sites.UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft(new string('c', 33), floor.Name, floor.Level, null))).Failed);
        Assert.True((await sites.UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft(null, floor.Name, floor.Level, new string('n', 4001)))).Failed);
        Assert.True((await sites.UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft(null, "  ", floor.Level, null))).Failed);
        Assert.True((await sites.UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft(new string('c', 32), floor.Name, floor.Level, new string('n', 4000)))).Succeeded);
    }

    [Fact]
    public async Task UpdateFloorSettings_And_Appearance_AreDeniedWithoutEditRacks()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await HqFloorAsync(fx);
        await fx.SwitchToAsync("Sara Benítez"); // Viewer
        var sites = fx.Get<ISiteCommandService>();

        Assert.True((await sites.UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft("Z", floor.Name, floor.Level, null))).Failed);
        Assert.True((await sites.SetFloorPlanAppearanceAsync(floor.Id, 0.5, 1.0)).Failed);
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Null(plan!.Code);
        Assert.Null(plan.PlanOpacity);
    }

    [Theory]
    [InlineData(-0.01, null)]
    [InlineData(1.01, null)]
    [InlineData(null, -0.1)]
    [InlineData(null, 2.01)]
    [InlineData(double.NaN, null)]
    public async Task SetFloorPlanAppearance_RejectsOutOfRange(double? opacity, double? contrast)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await HqFloorAsync(fx);

        var result = await fx.Get<ISiteCommandService>().SetFloorPlanAppearanceAsync(floor.Id, opacity, contrast);

        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
    }

    [Fact]
    public async Task SetFloorPlanAppearance_Persists_WithoutActivity_AndReloads()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var floor = await HqFloorAsync(fx);
        var activity = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().SetFloorPlanAppearanceAsync(floor.Id, 0.5, 1.5);

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(activity, await fx.ActivityCountAsync());
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Equal((0.5, 1.5), (plan!.PlanOpacity, plan.PlanContrast));
        var dto = (await fx.Get<ISiteQueryService>().GetFloorsAsync(floor.SiteId)).Single(f => f.Id == floor.Id);
        Assert.Equal((0.5, 1.5), (dto.PlanOpacity, dto.PlanContrast));

        Assert.True((await fx.Get<ISiteCommandService>().SetFloorPlanAppearanceAsync(floor.Id, null, null)).Succeeded);
        Assert.Null((await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!.PlanOpacity);
    }

    [Fact]
    public async Task ExportImport_RoundTripsFloorSettings_AndOldPackagesLoad()
    {
        await using var source = await SqliteTestFixture.CreateAsync();
        var floor = await HqFloorAsync(source);
        var sites = source.Get<ISiteCommandService>();
        Assert.True((await sites.UpdateFloorSettingsAsync(floor.Id, new FloorSettingsDraft("HQ27", floor.Name, floor.Level, "Notas"))).Succeeded);
        Assert.True((await sites.SetFloorPlanAppearanceAsync(floor.Id, 0.4, 1.25)).Succeeded);
        var json = await source.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();

        await using (var target = await SqliteTestFixture.CreateAsync(seed: false))
        {
            var applied = await target.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
            Assert.True(applied.Succeeded, applied.ErrorMessage);
            var plan = await target.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
            Assert.Equal(("HQ27", "Notas", 0.4, 1.25), (plan!.Code, plan.Notes, plan.PlanOpacity, plan.PlanContrast));
        }

        var node = JsonNode.Parse(json)!.AsObject();
        var floors = node.First(p => p.Key.Equals("floors", StringComparison.OrdinalIgnoreCase)).Value!.AsArray();
        foreach (var f in floors)
        {
            var obj = f!.AsObject();
            foreach (var key in obj.Select(p => p.Key).Where(k => k.ToLowerInvariant() is "code" or "notes" or "planopacity" or "plancontrast").ToList())
                obj.Remove(key);
        }
        await using var legacy = await SqliteTestFixture.CreateAsync(seed: false);
        var legacyApplied = await legacy.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(node.ToJsonString(), InfrastructureImportMode.ReplaceAll);
        Assert.True(legacyApplied.Succeeded, legacyApplied.ErrorMessage);
        var old = await legacy.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Null(old!.Code);
        Assert.Null(old.PlanContrast);
    }

    // ---------------------------------------------------------------- PlanImageContrast

    [Fact]
    public void Contrast_One_IsIdentity()
    {
        byte[] px = { 0, 10, 128, 200, 255, 64, 33, 99 };
        var copy = (byte[])px.Clone();
        PlanImageContrast.Apply(copy, 1.0);
        Assert.Equal(px, copy);
    }

    [Fact]
    public void Contrast_Zero_GivesConstantGray_PreservingAlpha()
    {
        byte[] px = { 0, 10, 250, 7, 255, 64, 33, 200 };
        PlanImageContrast.Apply(px, 0.0);
        Assert.Equal(new byte[] { 128, 128, 128, 7, 128, 128, 128, 200 }, px);
    }

    [Fact]
    public void Contrast_High_SaturatesAtExtremes_PreservingAlpha()
    {
        byte[] px = { 0, 255, 128, 42, 100, 160, 130, 255 };
        PlanImageContrast.Apply(px, 2.0);
        Assert.Equal(0, px[0]);
        Assert.Equal(255, px[1]);
        Assert.Equal(128, px[2]);
        Assert.Equal(42, px[3]);
        Assert.Equal(72, px[4]);
        Assert.Equal(192, px[5]);
        Assert.Equal(255, px[7]);
    }
}
