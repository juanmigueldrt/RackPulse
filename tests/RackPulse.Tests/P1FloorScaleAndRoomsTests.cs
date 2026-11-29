using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>P1 · ORC-208 (plano de planta y escala PxPerMeter) y ORC-212 (geometría, solapes, DEFAULT y reasignación).</summary>
public sealed class P1FloorScaleAndRoomsTests
{
    // =====================================================================================================
    // ORC-208 · Plano subido
    // =====================================================================================================

    [Fact]
    public async Task UpdateFloorPlan_StoresAllImageFields_FitToImageTrueVsFalse_AndRemovesWithNull()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Plano");

        // FitPlanToImage: false → guarda la imagen pero conserva el tamaño lógico del plano.
        var noFit = await sites.UpdateFloorPlanAsync(floor.Id, new FloorPlanImageDraft(@"C:\planos\p0.png", "p0-original.png", "IMAGE/PNG", 2000, 1500, FitPlanToImage: false));
        Assert.True(noFit.Succeeded, noFit.ToString());
        Assert.Equal(800, noFit.Value!.PlanWidthPx);
        Assert.Equal(600, noFit.Value.PlanHeightPx);
        Assert.Equal(new FloorPlanImageDto(@"C:\planos\p0.png", "p0-original.png", "image/png", 2000, 1500), noFit.Value.PlanImage);

        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Floors.AsNoTracking().SingleAsync(f => f.Id == floor.Id.Value);
            Assert.Equal(@"C:\planos\p0.png", row.FloorPlanImagePath);
            Assert.Equal("p0-original.png", row.FloorPlanSourceFileName);
            Assert.Equal("image/png", row.FloorPlanMediaType);
            Assert.Equal(2000, row.FloorPlanWidthPx);
            Assert.Equal(1500, row.FloorPlanHeightPx);
            Assert.Equal(800, row.PlanWidthPx);
        }

        // FitPlanToImage: true → el plano adopta las dimensiones de la imagen.
        var fit = await sites.UpdateFloorPlanAsync(floor.Id, new FloorPlanImageDraft(@"C:\planos\p0.pdf", "p0.pdf", "application/pdf", 1600, 1200, FitPlanToImage: true));
        Assert.True(fit.Succeeded, fit.ToString());
        var listed = Assert.Single(await fx.Get<ISiteQueryService>().GetFloorsAsync(site.Id));
        Assert.Equal(1600, listed.PlanWidthPx);
        Assert.Equal(1200, listed.PlanHeightPx);
        Assert.Equal("application/pdf", listed.PlanImage!.MediaType);
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Equal(@"C:\planos\p0.pdf", plan!.PlanImage!.ImagePath);

        // Validaciones.
        Assert.True((await sites.UpdateFloorPlanAsync(floor.Id, new FloorPlanImageDraft(" "))).Failed);
        Assert.True((await sites.UpdateFloorPlanAsync(floor.Id, new FloorPlanImageDraft("x.png", WidthPx: -1, HeightPx: 10))).Failed);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.UpdateFloorPlanAsync(new FloorId(Guid.NewGuid()), new FloorPlanImageDraft("x.png"))).ErrorCode);

        // Quitar el plano: todos los campos a null y el tamaño lógico se mantiene.
        var removed = await sites.UpdateFloorPlanAsync(floor.Id, null);
        Assert.True(removed.Succeeded, removed.ToString());
        Assert.Null(removed.Value!.PlanImage);
        Assert.Equal(1600, removed.Value.PlanWidthPx);
        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Floors.AsNoTracking().SingleAsync(f => f.Id == floor.Id.Value);
            Assert.Null(row.FloorPlanImagePath);
            Assert.Null(row.FloorPlanSourceFileName);
            Assert.Null(row.FloorPlanMediaType);
            Assert.Null(row.FloorPlanWidthPx);
            Assert.Null(row.FloorPlanHeightPx);
        }
    }

    // =====================================================================================================
    // ORC-208 · Escala PxPerMeter
    // =====================================================================================================

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public async Task UpdateFloorScale_RejectsNonPositiveOrNonFiniteValues(double value)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Escala Inválida", 20);
        var result = await fx.Get<ISiteCommandService>().UpdateFloorScaleAsync(floor.Id, value);
        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        await using var db = fx.CreateDbContext();
        Assert.Equal(20, (await db.Floors.AsNoTracking().SingleAsync(f => f.Id == floor.Id.Value)).PxPerMeter);
    }

    [Fact]
    public async Task UpdateFloorScale_PersistsAndDerivedLengthsAndAreasFollowTheNewScale()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Escala", 20);
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala 10x10", "Oficina", Rect(0, 0, 200, 200)))).Value!;

        // 20 px/m: cable de 200 px → 10 m; sala de 200×200 px → 100 m².
        Assert.True((await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, null, new PlanPoint(10, 10), new PlanPoint(210, 10), CableBendOrder.HorizontalFirst, "CAB-ESC-20"))).Succeeded);
        Assert.Contains("· 10 m", await CableActivityAsync(fx, "CAB-ESC-20"));
        Assert.Equal(100, (await RoomRowAsync(fx, room.Id)).AreaM2, 1);

        var scaled = await sites.UpdateFloorScaleAsync(floor.Id, 40);
        Assert.True(scaled.Succeeded, scaled.ToString());
        Assert.Equal(40, scaled.Value!.PxPerMeter);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(40, (await db.Floors.AsNoTracking().SingleAsync(f => f.Id == floor.Id.Value)).PxPerMeter);
        Assert.Equal(40, (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!.PxPerMeter);

        // 40 px/m: el mismo trazado de 200 px → 5 m; la sala → 25 m².
        Assert.True((await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, null, new PlanPoint(10, 10), new PlanPoint(210, 10), CableBendOrder.HorizontalFirst, "CAB-ESC-40"))).Succeeded);
        Assert.Contains("· 5 m", await CableActivityAsync(fx, "CAB-ESC-40"));
        Assert.Equal(25, (await RoomRowAsync(fx, room.Id)).AreaM2, 1);
        Assert.Equal(200, CableRouteBuilder.LengthPx(new[] { new PlanPoint(10, 10), new PlanPoint(210, 10) }), 6);
    }

    private static async Task<string> CableActivityAsync(SqliteTestFixture fx, string label)
    {
        await using var db = fx.CreateDbContext();
        return (await db.ActivityEntries.AsNoTracking().SingleAsync(e => e.Target == label)).Message;
    }

    private static async Task<RoomRowDto> RoomRowAsync(SqliteTestFixture fx, RoomId id)
        => (await fx.Get<IResourceQueryService>().GetRoomRowsAsync()).Single(r => r.Id == id);

    // =====================================================================================================
    // ORC-212 · RoomGeometryHelper
    // =====================================================================================================

    private static readonly IReadOnlyList<PlanPoint> LShape = new[]
    {
        new PlanPoint(0, 0), new PlanPoint(200, 0), new PlanPoint(200, 100),
        new PlanPoint(100, 100), new PlanPoint(100, 200), new PlanPoint(0, 200),
    };

    [Theory]
    [InlineData(50, 50, true)]     // brazo superior
    [InlineData(50, 150, true)]    // brazo inferior
    [InlineData(150, 50, true)]    // brazo derecho
    [InlineData(150, 150, false)]  // hueco de la L
    [InlineData(250, 50, false)]   // fuera
    [InlineData(-1, -1, false)]
    public void PointInPolygon_HandlesConcaveLShape(double x, double y, bool expected)
        => Assert.Equal(expected, RoomGeometryHelper.PointInPolygon(LShape, new PlanPoint(x, y)));

    [Fact]
    public void PolygonIntersects_RealOverlapTrue_SharedWallsAndDisjointFalse()
    {
        var a = Rect(0, 0, 100, 100);
        Assert.True(RoomGeometryHelper.PolygonIntersects(a, Rect(90, 90, 50, 50)));            // solape real
        Assert.True(RoomGeometryHelper.PolygonIntersects(LShape, Rect(150, 50, 100, 20)));     // entra por el brazo
        Assert.False(RoomGeometryHelper.PolygonIntersects(a, Rect(100, 0, 100, 100)));         // pared compartida
        Assert.False(RoomGeometryHelper.PolygonIntersects(a, Rect(0, 100, 100, 50)));          // pared compartida inferior
        Assert.False(RoomGeometryHelper.PolygonIntersects(a, Rect(100, 100, 50, 50)));         // solo una esquina
        Assert.False(RoomGeometryHelper.PolygonIntersects(a, Rect(300, 300, 10, 10)));         // disjuntos
        Assert.False(RoomGeometryHelper.PolygonIntersects(LShape, Rect(100, 100, 100, 100)));  // encaja en el hueco de la L
    }

    [Fact]
    public void IsSimplePolygon_AndVertexEditing()
    {
        Assert.True(RoomGeometryHelper.IsSimplePolygon(LShape));
        Assert.False(RoomGeometryHelper.IsSimplePolygon(new[] { new PlanPoint(0, 0), new PlanPoint(100, 100), new PlanPoint(100, 0), new PlanPoint(0, 100) }));

        var square = Rect(0, 0, 100, 100);
        var inserted = RoomGeometryHelper.InsertVertex(square, 1, new PlanPoint(120, 50));
        Assert.Equal(5, inserted.Count);
        Assert.Equal(new PlanPoint(120, 50), inserted[2]);
        Assert.Equal(RoomShapeKind.Polygon, RoomGeometryHelper.ShapeOf(inserted));
        Assert.True(RoomGeometryHelper.IsSimplePolygon(inserted));

        var removed = RoomGeometryHelper.RemoveVertex(inserted, 2);
        Assert.Equal(square, removed);
        Assert.Equal(RoomShapeKind.Rectangle, RoomGeometryHelper.ShapeOf(removed));

        var moved = RoomGeometryHelper.Translate(LShape, -10, 30);
        Assert.Equal(new PlanPoint(-10, 30), moved[0]);
        Assert.Equal(RoomGeometryHelper.Area(LShape), RoomGeometryHelper.Area(moved), 6);
        Assert.Equal(30000, RoomGeometryHelper.Area(LShape), 6);
    }

    [Fact]
    public void FindOverlaps_AndFindContainingRoom_FallBackToDefault()
    {
        var floor = new FloorId(Guid.NewGuid());
        var def = new RoomDto(new RoomId(Guid.NewGuid()), floor, "DEFAULT", "Sin asignar", Array.Empty<PlanPoint>(), RoomShapeKind.Polygon, IsDefault: true);
        var left = new RoomDto(new RoomId(Guid.NewGuid()), floor, "Izq", "Oficina", Rect(0, 0, 100, 100), RoomShapeKind.Rectangle);
        var right = new RoomDto(new RoomId(Guid.NewGuid()), floor, "Der", "Oficina", Rect(100, 0, 100, 100), RoomShapeKind.Rectangle);
        var ell = new RoomDto(new RoomId(Guid.NewGuid()), floor, "Ele", "Almacén", RoomGeometryHelper.Translate(LShape, 300, 0), RoomShapeKind.Polygon);
        var rooms = new[] { def, left, right, ell };

        var overlaps = RoomGeometryHelper.FindOverlaps(Rect(50, 50, 100, 20), rooms);
        Assert.Equal(new[] { "Der", "Izq" }, overlaps.Select(r => r.Name).OrderBy(n => n));
        Assert.Empty(RoomGeometryHelper.FindOverlaps(Rect(200, 0, 100, 100), rooms)); // adyacente a Der y a la L
        Assert.DoesNotContain(RoomGeometryHelper.FindOverlaps(Rect(-1000, -1000, 5000, 5000), rooms), r => r.IsDefault);

        Assert.Equal("Izq", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(10, 10))!.Name);
        Assert.Equal("Der", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(150, 10))!.Name);
        Assert.Equal("Ele", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(350, 150))!.Name);
        Assert.Equal("DEFAULT", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(450, 150))!.Name); // hueco de la L
        Assert.Equal("DEFAULT", RoomGeometryHelper.FindContainingRoom(rooms, new PlanPoint(900, 900))!.Name);
        Assert.Null(RoomGeometryHelper.FindContainingRoom(new[] { left }, new PlanPoint(900, 900)));
    }

    // =====================================================================================================
    // ORC-212 · UpdateRoomGeometryAsync, DEFAULT y reasignación
    // =====================================================================================================

    [Fact]
    public async Task UpdateRoomGeometry_RectangleToPolygon_RejectsOverlapsOnDemand_WarnsOtherwise()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Geometría");
        var a = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "A", "Oficina", Rect(0, 0, 200, 200)))).Value!;
        var b = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "B", "Oficina", Rect(400, 0, 200, 200)))).Value!;

        var toPolygon = await sites.UpdateRoomGeometryAsync(a.Id, new RoomGeometryDraft(RoomShapeKind.Polygon, Polygon: LShape));
        Assert.True(toPolygon.Succeeded, toPolygon.ToString());
        Assert.Equal(RoomShapeKind.Polygon, toPolygon.Value!.Room.ShapeKind);
        Assert.Empty(toPolygon.Value.OverlappingRooms);
        await using (var db = fx.CreateDbContext())
        {
            var row = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == a.Id.Value);
            Assert.Equal(RoomShapeKind.Polygon, row.ShapeKind);
            Assert.Equal(6, row.Outline.Count);
        }

        // Pajarita: no es un polígono simple.
        Assert.True((await sites.UpdateRoomGeometryAsync(a.Id, new RoomGeometryDraft(RoomShapeKind.Polygon,
            Polygon: new[] { new PlanPoint(0, 0), new PlanPoint(100, 100), new PlanPoint(100, 0), new PlanPoint(0, 100) }))).Failed);

        // Solape con RejectOverlaps: error RoomOverlap y sin cambios.
        var rejected = await sites.UpdateRoomGeometryAsync(b.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(150, 0, 200, 200), RejectOverlaps: true));
        Assert.True(rejected.Failed);
        Assert.Equal("RoomOverlap", rejected.ErrorCode);
        var stillB = Assert.Single((await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!.Rooms, r => r.Id == b.Id);
        Assert.Equal(new PlanRect(400, 0, 200, 200), stillB.Bounds);

        // Sin RejectOverlaps: se guarda con aviso.
        var warned = await sites.UpdateRoomGeometryAsync(b.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(150, 0, 200, 200), RejectOverlaps: false));
        Assert.True(warned.Succeeded, warned.ToString());
        Assert.True(warned.HasWarnings);
        Assert.Equal(new[] { a.Id }, warned.Value!.OverlappingRooms);
        Assert.Equal(RoomShapeKind.Rectangle, warned.Value.Room.ShapeKind);
        Assert.Equal(new PlanRect(150, 0, 200, 200), warned.Value.Room.Bounds);

        // La sala DEFAULT no admite geometría.
        var defaultId = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!.Id;
        Assert.True((await sites.UpdateRoomGeometryAsync(defaultId, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(700, 400, 50, 50)))).Failed);
    }

    [Fact]
    public async Task RacksAndOutlets_OutsideEveryRoom_GoToDefault_AndReassignStaleOnlyAndAllFixThem()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Reasignación");
        var defaultId = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!.Id;
        var cpd = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "CPD", "Técnica", Rect(0, 0, 200, 200)))).Value!;
        var office = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Oficina", "Oficina", Rect(400, 0, 200, 200)))).Value!;

        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-REASIG", "P0", 24))).Value!;
        var outlet = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-REASIG-1", "P0"))).Value!;

        // Fuera de toda sala → DEFAULT.
        Assert.Equal(defaultId, (await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(300, 400), 0))).Value!.RoomId);
        Assert.Equal(defaultId, (await sites.PlaceOutletAsync(floor.Id, outlet.Id, new PlanPoint(320, 420))).Value!.RoomId);
        Assert.Equal(defaultId.Value, await RackRoomAsync(fx, rack.Id));

        // Dentro del CPD.
        Assert.Equal(cpd.Id, (await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(100, 100), 0))).Value!.RoomId);
        Assert.Equal(cpd.Id, (await sites.PlaceOutletAsync(floor.Id, outlet.Id, new PlanPoint(150, 150))).Value!.RoomId);

        // Mover el CPD sin reasignar: rack y roseta quedan desfasados (fuera de su sala).
        var moved = await sites.UpdateRoomGeometryAsync(cpd.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(0, 300, 200, 200), ReassignElements: false));
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Null(moved.Value!.Reassignment);
        var stale = RoomOccupancy.Compute((await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!);
        Assert.Equal(new[] { rack.Id }, stale.StaleRacks);
        Assert.Equal(new[] { outlet.Id }, stale.StaleOutlets);

        // StaleOnly: ambos pasan a DEFAULT.
        var staleOnly = await sites.ReassignRoomElementsAsync(floor.Id, RoomReassignMode.StaleOnly);
        Assert.True(staleOnly.Succeeded, staleOnly.ToString());
        Assert.Equal(1, staleOnly.Value!.RacksReassigned);
        Assert.Equal(1, staleOnly.Value.OutletsReassigned);
        Assert.Equal(defaultId, staleOnly.Value.DefaultRoomId);
        Assert.Equal(defaultId.Value, await RackRoomAsync(fx, rack.Id));
        Assert.Equal(defaultId, await OutletRoomAsync(fx, floor.Id, outlet.Id));

        // Agrandar la oficina hasta cubrirlos (sin reasignar) y reasignar All: pasan a la oficina.
        Assert.True((await sites.UpdateRoomGeometryAsync(office.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(250, 0, 350, 200), ReassignElements: false))).Succeeded);
        Assert.True((await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(300, 100), 0, RoomId: defaultId))).Succeeded);
        await using (var db = fx.CreateDbContext())
        {
            // Fuerza el estado «desfasado» directamente para aislar la reasignación All.
            await db.Racks.Where(r => r.Id == rack.Id.Value).ExecuteUpdateAsync(s => s.SetProperty(r => r.RoomId, (Guid?)defaultId.Value));
            await db.Outlets.Where(o => o.Id == outlet.Id.Value).ExecuteUpdateAsync(s => s.SetProperty(o => o.PlanX, (double?)310).SetProperty(o => o.PlanY, (double?)120));
        }
        var all = await sites.ReassignRoomElementsAsync(floor.Id, RoomReassignMode.All);
        Assert.True(all.Succeeded, all.ToString());
        Assert.Equal(office.Id.Value, await RackRoomAsync(fx, rack.Id));
        Assert.Equal(office.Id, await OutletRoomAsync(fx, floor.Id, outlet.Id));
        Assert.False(RoomOccupancy.Compute((await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id))!).HasStale);

        // Idempotente.
        var again = await sites.ReassignRoomElementsAsync(floor.Id, RoomReassignMode.All);
        Assert.Equal(0, again.Value!.RacksReassigned + again.Value.OutletsReassigned);
    }

    private static async Task<Guid?> RackRoomAsync(SqliteTestFixture fx, RackId id)
    {
        await using var db = fx.CreateDbContext();
        return (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == id.Value)).RoomId;
    }

    private static async Task<RoomId?> OutletRoomAsync(SqliteTestFixture fx, FloorId floor, OutletId id)
        => (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor))!.Outlets.Single(o => o.OutletId == id).RoomId;
}
