using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// ORC-233 · lienzo infinito: los comandos de plano aceptan coordenadas negativas y más allá del tamaño del plano
/// (racks, rosetas, cables y salas) y las persisten; solo se rechazan coordenadas no finitas o fuera de
/// <c>±PlanCoordinates.MaxAbs</c> con <see cref="CommandErrorCode.InvalidInput"/>.
/// </summary>
public sealed class NegativeCoordinatesPersistenceTests
{
    private const double PlanW = 800; // NewSiteWithFloorAsync crea plantas de 800×600
    private const double PlanH = 600;

    [Fact]
    public async Task PlaceRack_NegativeAndBeyondPlan_SucceedsAndPersists()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-233 Racks");
        var racks = fx.Get<IRackCommandService>();
        var neg = (await racks.CreateRackAsync(new CreateRackCommand("RACK-NEG-1", "P0", 24))).Value!;
        var far = (await racks.CreateRackAsync(new CreateRackCommand("RACK-FAR-1", "P0", 24))).Value!;

        var placedNeg = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(neg.Id, neg.Name, new PlanPoint(-120, -80), 90, 44, 56));
        Assert.True(placedNeg.Succeeded, placedNeg.ToString());
        var placedFar = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(far.Id, far.Name, new PlanPoint(PlanW + 500, PlanH + 400), 0, 44, 56));
        Assert.True(placedFar.Succeeded, placedFar.ToString());

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.NotNull(plan);
        var n = plan!.Racks.Single(r => r.RackId == neg.Id);
        Assert.Equal(new PlanPoint(-120, -80), n.Position);
        Assert.Equal(90, n.RotationDeg);
        Assert.Equal(plan.DefaultRoomId, n.RoomId);
        var f = plan.Racks.Single(r => r.RackId == far.Id);
        Assert.Equal(new PlanPoint(PlanW + 500, PlanH + 400), f.Position);
        Assert.Equal(plan.DefaultRoomId, f.RoomId);

        await using var db = fx.CreateDbContext();
        var stored = await db.Racks.AsNoTracking().Where(r => r.Id == neg.Id.Value).Select(r => new { r.PlanX, r.PlanY, r.FloorId }).SingleAsync();
        Assert.Equal(-120, stored.PlanX);
        Assert.Equal(-80, stored.PlanY);
        Assert.Equal(floor.Id.Value, stored.FloorId);
    }

    [Fact]
    public async Task PlaceOutlet_Negative_SucceedsPersists_AndGoesToDefaultRoom()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-233 Rosetas");
        await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Oficina", "Oficinas", Rect(0, 0, 300, 300)));
        var outlet = await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-NEG-1", "Fuera"));
        Assert.True(outlet.Succeeded, outlet.ToString());

        var placed = await sites.PlaceOutletAsync(floor.Id, outlet.Value!.Id, new PlanPoint(-15, -15));
        Assert.True(placed.Succeeded, placed.ToString());
        Assert.Equal(new PlanPoint(-15, -15), placed.Value!.Position);

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        var o = plan!.Outlets.Single(x => x.OutletId == outlet.Value.Id);
        Assert.Equal(new PlanPoint(-15, -15), o.Position);
        Assert.NotNull(plan.DefaultRoomId);
        Assert.Equal(plan.DefaultRoomId, o.RoomId);
        Assert.Equal(plan.DefaultRoomId, placed.Value.RoomId);
    }

    [Fact]
    public async Task CreateCableRun_LShapeFromNegativeToBeyondPlan_SucceedsAndPersists()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-233 Cables");

        var start = new PlanPoint(-200, -100);
        var end = new PlanPoint(PlanW + 500, PlanH + 500);
        var created = await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, null, start, end, CableBendOrder.HorizontalFirst, "CAB-NEG"));
        Assert.True(created.Succeeded, created.ToString());
        var expected = new[] { start, new PlanPoint(end.X, start.Y), end };
        Assert.Equal(expected, created.Value!.Vertices);

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        var run = plan!.CableRuns.Single(r => r.Id == created.Value.Id);
        Assert.Equal(expected, run.Vertices);

        // Edición con vértices explícitos totalmente negativos.
        var updated = await sites.UpdateCableRunAsync(floor.Id, created.Value.Id, new CableRunDraft(null, null, default, default, CableBendOrder.VerticalFirst, "CAB-NEG",
            Vertices: new[] { new PlanPoint(-900, -50), new PlanPoint(-900, -700), new PlanPoint(-10, -700) }));
        Assert.True(updated.Succeeded, updated.ToString());
        plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Equal(new[] { new PlanPoint(-900, -50), new PlanPoint(-900, -700), new PlanPoint(-10, -700) },
            plan!.CableRuns.Single(r => r.Id == created.Value.Id).Vertices);
    }

    [Fact]
    public async Task UpdateRoomGeometry_FullyNegativePolygon_SucceedsAndPersists()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-233 Salas");
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala móvil", "Oficinas", Rect(0, 0, 100, 100)))).Value!;

        var polygon = new[] { new PlanPoint(-500, -400), new PlanPoint(-100, -400), new PlanPoint(-100, -150), new PlanPoint(-300, -50), new PlanPoint(-500, -150) };
        var result = await sites.UpdateRoomGeometryAsync(room.Id, new RoomGeometryDraft(RoomShapeKind.Polygon, Polygon: polygon));
        Assert.True(result.Succeeded, result.ToString());

        var rectResult = await sites.UpdateRoomGeometryAsync(room.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(-1200, -800, 600, 400)));
        Assert.True(rectResult.Succeeded, rectResult.ToString());

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        var persisted = plan!.Rooms.Single(r => r.Id == room.Id);
        Assert.All(persisted.Outline, p => Assert.True(p.X < 0 && p.Y < 0, $"vértice {p} no negativo"));
        Assert.Equal(new PlanRect(-1200, -800, 600, 400), persisted.Bounds);
    }

    public static TheoryData<double, double> InvalidCoordinates => new()
    {
        { double.NaN, 10 },
        { 10, double.NaN },
        { double.PositiveInfinity, 10 },
        { 10, double.NegativeInfinity },
        { 2e7, 10 },
        { 10, -2e7 },
    };

    [Theory]
    [MemberData(nameof(InvalidCoordinates))]
    public async Task InvalidCoordinates_AreRejected_AsInvalidInput(double x, double y)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-233 Inválidas");
        var bad = new PlanPoint(x, y);

        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-BAD", "P0", 24))).Value!;
        var placedRack = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, bad, 0, 44, 56));
        Assert.Equal(CommandErrorCode.InvalidInput, placedRack.ErrorCode);

        var outlet = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-BAD", "X"))).Value!;
        var placedOutlet = await sites.PlaceOutletAsync(floor.Id, outlet.Id, bad);
        Assert.Equal(CommandErrorCode.InvalidInput, placedOutlet.ErrorCode);

        var cable = await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, null, default, default, CableBendOrder.HorizontalFirst, "CAB-BAD",
            Vertices: new[] { new PlanPoint(0, 10), new PlanPoint(0, y), new PlanPoint(x, y) }));
        Assert.Equal(CommandErrorCode.InvalidInput, cable.ErrorCode);

        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala", "Oficinas", Rect(0, 0, 100, 100)))).Value!;
        var geometry = await sites.UpdateRoomGeometryAsync(room.Id, new RoomGeometryDraft(RoomShapeKind.Polygon,
            Polygon: new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), bad, new PlanPoint(0, 100) }));
        Assert.Equal(CommandErrorCode.InvalidInput, geometry.ErrorCode);

        // Nada se ha persistido.
        await using var db = fx.CreateDbContext();
        Assert.Null(await db.Racks.AsNoTracking().Where(r => r.Id == rack.Id.Value).Select(r => r.FloorId).SingleAsync());
        Assert.Null(await db.Outlets.AsNoTracking().Where(o => o.Id == outlet.Id.Value).Select(o => o.FloorId).SingleAsync());
        Assert.False(await db.CableRuns.AsNoTracking().AnyAsync(c => c.FloorId == floor.Id.Value));
    }
}
