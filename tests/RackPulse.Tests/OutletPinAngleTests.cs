using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Tests;

/// <summary>Giro manual de la chincheta de una roseta (<see cref="ISiteCommandService.SetOutletPinAngleAsync"/>) sobre SQLite real.</summary>
public sealed class OutletPinAngleTests
{
    private static async Task<(FloorDto Floor, OutletId Outlet)> PlacedOutletAsync(SqliteTestFixture fx, string siteName)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(siteName);
        var outletDto = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft($"RJ-PIN-{Guid.NewGuid():N}"[..16], "P0"))).Value!;
        var placed = await fx.Get<ISiteCommandService>().PlaceOutletAsync(floor.Id, outletDto.Id, new PlanPoint(180, 150));
        Assert.True(placed.Succeeded, placed.ToString());
        return (floor, outletDto.Id);
    }

    private static async Task<double?> PlanAngleAsync(SqliteTestFixture fx, FloorId floor, OutletId outlet)
    {
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor);
        return plan!.Outlets.Single(o => o.OutletId == outlet).PinAngleDeg;
    }

    [Fact]
    public async Task A_new_outlet_has_automatic_rotation()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, outlet) = await PlacedOutletAsync(fx, "Pin auto");

        Assert.Null(await PlanAngleAsync(fx, floor.Id, outlet));
    }

    [Fact]
    public async Task Chosen_angle_is_saved_normalised_and_returned_with_the_plan()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, outlet) = await PlacedOutletAsync(fx, "Pin giro");
        var sites = fx.Get<ISiteCommandService>();

        Assert.True((await sites.SetOutletPinAngleAsync(outlet, 90)).Succeeded);
        Assert.Equal(90, await PlanAngleAsync(fx, floor.Id, outlet));

        Assert.True((await sites.SetOutletPinAngleAsync(outlet, 405)).Succeeded);
        Assert.Equal(45, await PlanAngleAsync(fx, floor.Id, outlet));

        Assert.True((await sites.SetOutletPinAngleAsync(outlet, -90)).Succeeded);
        Assert.Equal(270, await PlanAngleAsync(fx, floor.Id, outlet));
    }

    [Fact]
    public async Task Null_returns_the_pin_to_automatic_rotation()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, outlet) = await PlacedOutletAsync(fx, "Pin vuelta");
        var sites = fx.Get<ISiteCommandService>();
        Assert.True((await sites.SetOutletPinAngleAsync(outlet, 135)).Succeeded);

        Assert.True((await sites.SetOutletPinAngleAsync(outlet, null)).Succeeded);

        Assert.Null(await PlanAngleAsync(fx, floor.Id, outlet));
    }

    [Fact]
    public async Task Invalid_angle_and_unknown_outlet_are_rejected_without_changes()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, outlet) = await PlacedOutletAsync(fx, "Pin malo");
        var sites = fx.Get<ISiteCommandService>();

        Assert.False((await sites.SetOutletPinAngleAsync(outlet, double.NaN)).Succeeded);
        Assert.False((await sites.SetOutletPinAngleAsync(new OutletId(Guid.NewGuid()), 90)).Succeeded);
        Assert.Null(await PlanAngleAsync(fx, floor.Id, outlet));
    }

    [Fact]
    public async Task Removing_the_outlet_from_the_plan_forgets_its_rotation()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, outlet) = await PlacedOutletAsync(fx, "Pin fuera");
        var sites = fx.Get<ISiteCommandService>();
        Assert.True((await sites.SetOutletPinAngleAsync(outlet, 180)).Succeeded);

        Assert.True((await sites.RemoveOutletFromPlanAsync(outlet)).Succeeded);

        await using var db = fx.CreateDbContext();
        Assert.Null((await db.Outlets.SingleAsync(o => o.Id == outlet.Value)).PinAngleDeg);
    }
}
