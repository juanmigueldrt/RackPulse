using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Data.Entities;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>UX · ORC-235: <see cref="ISiteCommandService.UpdateSiteLocationAsync"/> (ajuste del pin del local en el mapa).</summary>
public sealed class UxSiteLocationCommandTests
{
    [Fact]
    public async Task UpdateLocation_MovesOnlyCoordinates_AndLogsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        var before = await SiteRowAsync(fx, siteId);
        var activityBefore = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().UpdateSiteLocationAsync(siteId, new GeoPoint(40.123456789, -3.987654321));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(40.123456789, result.Value!.Location.Lat, 9);
        Assert.Equal(-3.987654321, result.Value.Location.Lon, 9);
        var after = await SiteRowAsync(fx, siteId);
        Assert.Equal(40.123456789, after.Latitude, 9);
        Assert.Equal(-3.987654321, after.Longitude, 9);
        // Nada más cambia.
        Assert.Equal(before.Name, after.Name);
        Assert.Equal(before.Notes, after.Notes);
        Assert.Equal(before.Address, after.Address);
        Assert.Equal(before.City, after.City);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.ResponsiblePerson, after.ResponsiblePerson);
        Assert.Equal(before.OrganizationId, after.OrganizationId);

        Assert.Equal(activityBefore + 1, await fx.ActivityCountAsync());
        await using var db = fx.CreateDbContext();
        var entry = await db.ActivityEntries.AsNoTracking().Where(e => e.Message.StartsWith("Ubicación del local")).SingleAsync();
        Assert.Equal(ActivityCategory.Settings, entry.Category);
        Assert.Equal(ActivitySeverity.Info, entry.Severity);
        Assert.Contains("40.123457, -3.987654", entry.Message);
        Assert.Equal(before.Name, entry.Target);
    }

    [Fact]
    public async Task UpdateLocation_SamePosition_DoesNotWrite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        var row = await SiteRowAsync(fx, siteId);
        var activityBefore = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().UpdateSiteLocationAsync(siteId, new GeoPoint(row.Latitude + 1e-9, row.Longitude));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(activityBefore, await fx.ActivityCountAsync());
        Assert.Equal(row.Latitude, (await SiteRowAsync(fx, siteId)).Latitude);
    }

    [Theory]
    [InlineData(90.0001, 0)]
    [InlineData(-90.5, 0)]
    [InlineData(0, 180.01)]
    [InlineData(0, -181)]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.NaN)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(0, double.NegativeInfinity)]
    public async Task UpdateLocation_InvalidCoordinates_AreRejected(double lat, double lon)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        var before = await SiteRowAsync(fx, siteId);

        var result = await fx.Get<ISiteCommandService>().UpdateSiteLocationAsync(siteId, new GeoPoint(lat, lon));

        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        var after = await SiteRowAsync(fx, siteId);
        Assert.Equal((before.Latitude, before.Longitude), (after.Latitude, after.Longitude));
    }

    [Fact]
    public async Task UpdateLocation_Viewer_IsForbidden_AndDatabaseUntouched()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteId = await fx.SiteAsync(HqSiteName);
        await fx.SwitchToAsync("Sara Benítez"); // rol Viewer de la semilla
        var before = await SiteRowAsync(fx, siteId);
        var activityBefore = await fx.ActivityCountAsync();

        var result = await fx.Get<ISiteCommandService>().UpdateSiteLocationAsync(siteId, new GeoPoint(41, 2));

        AssertDenied(result);
        var after = await SiteRowAsync(fx, siteId);
        Assert.Equal((before.Latitude, before.Longitude), (after.Latitude, after.Longitude));
        Assert.Equal(activityBefore, await fx.ActivityCountAsync());
    }

    [Fact]
    public async Task UpdateLocation_SiteOfAnotherOrganization_IsNotFoundOrForbidden()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var beta = await fx.NewOrganizationAsync("Beta Mapas");
        var foreignId = Guid.NewGuid();
        await using (var db = fx.CreateDbContext())
        {
            db.Sites.Add(new SiteEntity
            {
                Id = foreignId,
                Name = "Sede Beta",
                Address = "C/ Beta 1",
                City = "Sevilla",
                Status = "Operativo",
                Latitude = 37.38,
                Longitude = -5.98,
                Notes = "Notas Beta",
                SortOrder = 999,
                OrganizationId = beta.Id.Value,
            });
            await db.SaveChangesAsync();
        }

        var result = await fx.Get<ISiteCommandService>().UpdateSiteLocationAsync(new SiteId(foreignId), new GeoPoint(10, 10));

        Assert.True(result.Failed, "Un local de otra organización no debe poder moverse.");
        Assert.Contains(result.ErrorCode, new[] { CommandErrorCode.NotFound, PermissionErrorCode.Forbidden });
        var row = await SiteRowAsync(fx, new SiteId(foreignId));
        Assert.Equal((37.38, -5.98), (row.Latitude, row.Longitude));
        Assert.Equal("Notas Beta", row.Notes);
    }

    [Fact]
    public async Task UpdateLocation_UnknownSite_IsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var result = await fx.Get<ISiteCommandService>().UpdateSiteLocationAsync(new SiteId(Guid.NewGuid()), new GeoPoint(10, 10));
        Assert.True(result.Failed);
        Assert.Contains(result.ErrorCode, new[] { CommandErrorCode.NotFound, PermissionErrorCode.Forbidden });
    }

    private static async Task<SiteEntity> SiteRowAsync(SqliteTestFixture fx, SiteId id)
    {
        await using var db = fx.CreateDbContext();
        return await db.Sites.AsNoTracking().SingleAsync(s => s.Id == id.Value);
    }
}
