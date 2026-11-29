using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;

namespace RackPulse.Tests;

/// <summary>P1 · ORC-212: dibujo y edición de salas (helpers de polígono), sala DEFAULT y ocupación/desfase.</summary>
public sealed class RoomDrawingTests
{
    private static readonly IReadOnlyList<PlanPoint> Square = RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 100, 100));

    [Fact]
    public void PolygonHelpers_ValidateSimplePolygons_AndEditVertices()
    {
        Assert.True(RoomGeometryHelper.IsSimplePolygon(Square));
        var bowTie = new[] { new PlanPoint(0, 0), new PlanPoint(100, 100), new PlanPoint(100, 0), new PlanPoint(0, 100) };
        Assert.False(RoomGeometryHelper.IsSimplePolygon(bowTie));
        Assert.False(RoomGeometryHelper.IsSimplePolygon(new[] { new PlanPoint(0, 0), new PlanPoint(50, 0), new PlanPoint(100, 0) }));
        Assert.False(RoomGeometryHelper.IsSimplePolygon(new[] { new PlanPoint(0, 0), new PlanPoint(0, 0), new PlanPoint(10, 10), new PlanPoint(0, 10) }));

        // Insertar en el punto medio de la arista superior convierte el rectángulo en polígono (5 vértices).
        var mid = RoomGeometryHelper.EdgeMidpoints(Square)[0];
        Assert.Equal(new PlanPoint(50, 0), mid);
        var five = RoomGeometryHelper.InsertVertex(Square, 0, new PlanPoint(50, -20));
        Assert.Equal(5, five.Count);
        Assert.Equal(new PlanPoint(50, -20), five[1]);
        Assert.Equal(RoomShapeKind.Polygon, RoomGeometryHelper.ShapeOf(five));
        Assert.True(RoomGeometryHelper.IsSimplePolygon(five));

        // Eliminar respeta el mínimo de 3 vértices.
        Assert.Equal(4, RoomGeometryHelper.RemoveVertex(five, 1).Count);
        var triangle = new[] { new PlanPoint(0, 0), new PlanPoint(10, 0), new PlanPoint(0, 10) };
        Assert.Same(triangle, RoomGeometryHelper.RemoveVertex(triangle, 0));

        // Trasladar mantiene la forma y el área.
        var moved = RoomGeometryHelper.Translate(Square, 25, 40);
        Assert.Equal(new PlanRect(25, 40, 100, 100), RoomGeometryHelper.ComputeBoundingBox(moved));
        Assert.Equal(RoomGeometryHelper.Area(Square), RoomGeometryHelper.Area(moved), 6);
        Assert.Equal(5, RoomGeometryHelper.Distance(new PlanPoint(0, 0), new PlanPoint(3, 4)), 6);
    }

    [Fact]
    public void RoomOccupancy_CountsDefault_AndDetectsStaleElements()
    {
        var floor = new FloorId(Guid.NewGuid());
        var defaultId = new RoomId(Guid.NewGuid());
        var a = new RoomDto(new RoomId(Guid.NewGuid()), floor, "A", "Oficina", Square, RoomShapeKind.Rectangle);
        var b = new RoomDto(new RoomId(Guid.NewGuid()), floor, "B", "CPD", RoomGeometryHelper.RectToPolygon(new PlanRect(200, 0, 100, 100)), RoomShapeKind.Rectangle);

        var rackOk = new RackPlacementDto(new RackId(Guid.NewGuid()), "R-OK", new PlanPoint(50, 50), 0, RoomId: a.Id);
        var rackStale = new RackPlacementDto(new RackId(Guid.NewGuid()), "R-STALE", new PlanPoint(250, 50), 0, RoomId: a.Id);   // ahora en B
        var rackDefault = new RackPlacementDto(new RackId(Guid.NewGuid()), "R-DEF", new PlanPoint(500, 500), 0, RoomId: defaultId); // fuera: OK
        var outletOk = new OutletPlacementDto(new OutletId(Guid.NewGuid()), "O-1", new PlanPoint(10, 10), a.Id);
        var outletInDefaultButInside = new OutletPlacementDto(new OutletId(Guid.NewGuid()), "O-2", new PlanPoint(210, 10), defaultId); // en B
        var outletNull = new OutletPlacementDto(new OutletId(Guid.NewGuid()), "O-3", new PlanPoint(600, 10), null);                     // sin sala

        var plan = new FloorPlanDto(floor, "Sede", "P0", 800, 600, 20, new[] { a, b },
            new[] { rackOk, rackStale, rackDefault }, new[] { outletOk, outletInDefaultButInside, outletNull },
            Array.Empty<CableRunDto>(), DefaultRoomId: defaultId);

        var occupancy = RoomOccupancy.Compute(plan);
        Assert.Equal(new RoomElementCount(2, 1), occupancy.CountOf(a.Id));
        Assert.Equal(default, occupancy.CountOf(b.Id));
        Assert.Equal(new RoomElementCount(1, 2), occupancy.DefaultCount); // 1 rack + 1 roseta en DEFAULT + 1 roseta sin sala
        Assert.Equal(new[] { rackStale.RackId }, occupancy.StaleRacks);
        Assert.Equal(new[] { outletInDefaultButInside.OutletId, outletNull.OutletId }, occupancy.StaleOutlets);
        Assert.True(occupancy.HasStale);
        Assert.Equal("1 rack y 2 rosetas", occupancy.StaleSummary);
        Assert.Equal(b.Id, RoomOccupancy.ExpectedRoom(plan, new PlanPoint(250, 50)));
        Assert.Equal(defaultId, RoomOccupancy.ExpectedRoom(plan, new PlanPoint(700, 500)));

        // Sin sala DEFAULT (datos simulados) no se marca nada como desfasado.
        var mock = plan with { DefaultRoomId = null };
        Assert.False(RoomOccupancy.Compute(mock).HasStale);
    }

    [Fact]
    public async Task Outlets_PlacedOutsideAnyRoom_AreAssignedToDefaultRoom_AndPlanReportsRackRooms()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var site = await sites.CreateSiteAsync(new SiteDraft("Sede Dibujo", "Calle 1", "Vigo", "Operativo", new GeoPoint(42.24, -8.72)));
        var floor = (await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0", 0, 800, 600, 40))).Value!;
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "CPD", "CPD / Racks", RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 200, 200))))).Value!;
        var defaultRoom = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!;

        var outlets = fx.Get<IOutletEndpointCommandService>();
        // Alta con posición fuera de toda sala → DEFAULT.
        var created = await outlets.CreateOutletAsync(new OutletDraft("RJ-ORC212-1", "Pasillo", FloorId: floor.Id, PlanPosition: new PlanPoint(500, 400)));
        Assert.True(created.Succeeded, created.ToString());
        // Colocación fuera de toda sala → DEFAULT; dentro → su sala.
        var outside = await sites.PlaceOutletAsync(floor.Id, created.Value!.Id, new PlanPoint(600, 500));
        Assert.True(outside.Succeeded, outside.ToString());
        Assert.Equal(defaultRoom.Id, outside.Value!.RoomId);
        var inside = await sites.PlaceOutletAsync(floor.Id, created.Value!.Id, new PlanPoint(50, 50));
        Assert.Equal(room.Id, inside.Value!.RoomId);

        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-ORC212", "P0", 24))).Value!;
        var placed = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(700, 100), 0, 44, 56));
        Assert.Equal(defaultRoom.Id, placed.Value!.RoomId);

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.NotNull(plan);
        Assert.Equal(defaultRoom.Id, plan!.DefaultRoomId);
        Assert.Equal(defaultRoom.Id, Assert.Single(plan.Racks).RoomId);
        var occupancy = RoomOccupancy.Compute(plan);
        Assert.False(occupancy.HasStale);
        Assert.Equal(new RoomElementCount(1, 0), occupancy.DefaultCount);
        Assert.Equal(new RoomElementCount(0, 1), occupancy.CountOf(room.Id));

        // Mover la sala sin reasignar deja la roseta desfasada; reasignar StaleOnly la corrige (→ DEFAULT).
        var movedRoom = await sites.UpdateRoomGeometryAsync(room.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(300, 0, 200, 200), RejectOverlaps: true, ReassignElements: false));
        Assert.True(movedRoom.Succeeded, movedRoom.ToString());
        var stale = RoomOccupancy.Compute((await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!);
        Assert.Single(stale.StaleOutlets);
        var fixedUp = await sites.ReassignRoomElementsAsync(floor.Id, RoomReassignMode.StaleOnly);
        Assert.Equal(1, fixedUp.Value!.OutletsReassigned);
        Assert.False(RoomOccupancy.Compute((await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!).HasStale);
    }
}
