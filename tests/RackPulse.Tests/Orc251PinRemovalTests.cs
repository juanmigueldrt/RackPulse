using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// ORC-251 — Quitar del plano una chincheta (rack o roseta / endpoint): reversible con el historial del editor
/// (<c>CaptureFloorPlanSnapshotAsync</c> / <c>RestoreFloorPlanSnapshotAsync</c>), con Actividad y permisos.
/// </summary>
public sealed class Orc251PinRemovalTests
{
    private static async Task<(FloorDto Floor, RackPlacementDto Rack)> PlacedRackAsync(SqliteTestFixture fx, string site)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(site);
        var room = (await fx.Get<ISiteCommandService>().CreateRoomAsync(new RoomDraft(floor.Id, "Sala CPD", "Técnica", Rect(0, 0, 400, 300)))).Value!;
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand($"RK-{Guid.NewGuid():N}"[..12], "P0", 24))).Value!;
        var placed = await fx.Get<ISiteCommandService>().PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(120, 90), 90, 44, 56, room.Id));
        Assert.True(placed.Succeeded, placed.ToString());
        return (floor, placed.Value!);
    }

    private static async Task<(FloorDto Floor, OutletId Outlet)> PlacedOutletAsync(SqliteTestFixture fx, string site)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(site);
        var outlet = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft($"RJ-{Guid.NewGuid():N}"[..12], "P0"))).Value!;
        Assert.True((await fx.Get<ISiteCommandService>().PlaceOutletAsync(floor.Id, outlet.Id, new PlanPoint(180, 150))).Succeeded);
        return (floor, outlet.Id);
    }

    private static async Task<FloorPlanDto> PlanAsync(SqliteTestFixture fx, FloorId floor) =>
        (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor))!;

    /// <summary>Quita con el historial (Capture, comando, Capture) y devuelve (antes, después).</summary>
    private static async Task<(FloorPlanSnapshotDto Before, FloorPlanSnapshotDto After)> TrackedAsync(SqliteTestFixture fx, FloorId floor, Func<ISiteCommandService, Task<CommandResult>> op)
    {
        var sites = fx.Get<ISiteCommandService>();
        var before = (await sites.CaptureFloorPlanSnapshotAsync(floor)).Value!;
        var result = await op(sites);
        Assert.True(result.Succeeded, result.ToString());
        var after = (await sites.CaptureFloorPlanSnapshotAsync(floor)).Value!;
        return (before, after);
    }

    [Fact]
    public async Task RemoveRackFromPlan_ThenUndo_RestoresPositionRotationAndRoom()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, rack) = await PlacedRackAsync(fx, "Sede ORC-251 Rack");

        var (before, after) = await TrackedAsync(fx, floor.Id, s => s.RemoveRackFromPlanAsync(rack.RackId));

        Assert.DoesNotContain(rack.RackId, (await PlanAsync(fx, floor.Id)).Racks.Select(r => r.RackId));
        Assert.NotEqual(FloorPlanSnapshotHasher.Compute(before), FloorPlanSnapshotHasher.Compute(after));

        var undo = await fx.Get<ISiteCommandService>().RestoreFloorPlanSnapshotAsync(floor.Id, before, FloorPlanSnapshotHasher.Compute(after), "Deshacer");
        Assert.True(undo.Succeeded, undo.ToString());
        var restored = (await PlanAsync(fx, floor.Id)).Racks.Single(r => r.RackId == rack.RackId);
        Assert.Equal(rack.Position, restored.Position);
        Assert.Equal(rack.RotationDeg, restored.RotationDeg);
        Assert.Equal(rack.RoomId, restored.RoomId);
    }

    [Fact]
    public async Task RemoveOutletFromPlan_ClearsPinAngle_AndUndoRestoresIt()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, outlet) = await PlacedOutletAsync(fx, "Sede ORC-251 Roseta");
        Assert.True((await fx.Get<ISiteCommandService>().SetOutletPinAngleAsync(outlet, 135)).Succeeded);

        var (before, after) = await TrackedAsync(fx, floor.Id, s => s.RemoveOutletFromPlanAsync(outlet));

        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == outlet.Value);
            Assert.Null(row.FloorId);
            Assert.Null(row.PinAngleDeg);
        }

        var undo = await fx.Get<ISiteCommandService>().RestoreFloorPlanSnapshotAsync(floor.Id, before, FloorPlanSnapshotHasher.Compute(after), "Deshacer");
        Assert.True(undo.Succeeded, undo.ToString());
        var restored = (await PlanAsync(fx, floor.Id)).Outlets.Single(o => o.OutletId == outlet);
        Assert.Equal(new PlanPoint(180, 150), restored.Position);
        Assert.Equal(135, restored.PinAngleDeg);
    }

    [Fact]
    public async Task RemoveFromPlan_WritesActivity_ForRackAndOutlet()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, rack) = await PlacedRackAsync(fx, "Sede ORC-251 Act R");
        var (_, outlet) = await PlacedOutletAsync(fx, "Sede ORC-251 Act O");
        var sites = fx.Get<ISiteCommandService>();
        var count = await fx.ActivityCountAsync();

        Assert.True((await sites.RemoveRackFromPlanAsync(rack.RackId)).Succeeded);
        Assert.True((await sites.RemoveOutletFromPlanAsync(outlet)).Succeeded);

        Assert.Equal(count + 2, await fx.ActivityCountAsync());
        await using var db = fx.CreateDbContext();
        var messages = await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync();
        Assert.Contains("Rack retirado del plano", messages);
        Assert.Contains("Roseta retirada del plano", messages);
    }

    [Fact]
    public async Task RemoveFromPlan_WithoutPermission_IsDeniedAndChangesNothing()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (floor, rack) = await PlacedRackAsync(fx, "Sede ORC-251 Perm R");
        var (_, outlet) = await PlacedOutletAsync(fx, "Sede ORC-251 Perm O");
        await fx.SwitchToAsync("Sara Benítez"); // Viewer
        var sites = fx.Get<ISiteCommandService>();
        var count = await fx.ActivityCountAsync();

        var denied = await sites.RemoveRackFromPlanAsync(rack.RackId);
        var deniedOutlet = await sites.RemoveOutletFromPlanAsync(outlet);

        Assert.True(denied.Failed);
        Assert.True(deniedOutlet.Failed);
        Assert.Equal(count, await fx.ActivityCountAsync());
        Assert.Contains(rack.RackId, (await PlanAsync(fx, floor.Id)).Racks.Select(r => r.RackId));
        await using var db = fx.CreateDbContext();
        Assert.NotNull((await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == outlet.Value)).FloorId);
    }

    [Fact]
    public async Task RemoveOutletFromPlan_KeepsEndpointLink()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, outlet) = await PlacedOutletAsync(fx, "Sede ORC-251 Enlace");
        var endpoint = (await fx.Get<IOutletEndpointCommandService>().CreateEndpointAsync(
            new EndpointDraft($"EP-{Guid.NewGuid():N}"[..12], EndpointKind.Pc), outlet)).Value!;
        var connectionsBefore = await CountConnectionsAsync(fx);
        Assert.True(connectionsBefore > 0);

        Assert.True((await fx.Get<ISiteCommandService>().RemoveOutletFromPlanAsync(outlet)).Succeeded);

        Assert.Equal(connectionsBefore, await CountConnectionsAsync(fx));
        await using var db = fx.CreateDbContext();
        Assert.NotNull(await db.Endpoints.AsNoTracking().SingleOrDefaultAsync(e => e.Id == endpoint.Id.Value));
        Assert.Null((await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == outlet.Value)).FloorId);
    }

    private static async Task<int> CountConnectionsAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.Connections.CountAsync();
    }
}
