using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Geometry;

namespace RackPulse.Tests;

/// <summary>
/// OPT-A1 (ORC-239) · Helpers puros extraídos del editor de planos: huecos de U libres (<see cref="RackUnitSlots"/>),
/// etiquetas y predicción de solapes (<see cref="RoomOverlapLabels"/>), matemática del trazado UTP ortogonal
/// (<see cref="OrthogonalRouteMath"/>) y geometría compartida (<see cref="RoomGeometryHelper"/>).
/// </summary>
public sealed class OptA1EditorRefactorTests
{
    private static readonly FloorId Floor = new(Guid.Parse("8a5a2f0e-0000-4000-8000-000000000001"));

    // ===================== RackUnitSlots =====================

    [Theory]
    [InlineData(42, 1, 42)]
    [InlineData(42, 2, 41)]
    [InlineData(42, 42, 1)]
    [InlineData(42, 43, null)]
    [InlineData(1, 1, 1)]
    [InlineData(0, 1, null)]
    public void RackUnitSlots_EmptyRack_ReturnsHighestSlot(int rackHeight, int needed, int? expected)
    {
        Assert.Equal(expected, RackUnitSlots.FirstFreeFromTop(rackHeight, Array.Empty<(int, int)>(), needed));
    }

    [Theory]
    [InlineData(1, 8)]  // U9-U10 ocupadas → la U libre más alta es la 8.
    [InlineData(2, 7)]  // 7-8 libres.
    [InlineData(8, 1)]  // 1-8 libres.
    [InlineData(9, null)]
    public void RackUnitSlots_TopOccupied_SkipsDownwards(int needed, int? expected)
    {
        var devices = new[] { (PositionU: 9, HeightU: 2) };
        Assert.Equal(expected, RackUnitSlots.FirstFreeFromTop(10, devices, needed));
    }

    [Fact]
    public void RackUnitSlots_FragmentedRack_FindsOnlyContiguousGap()
    {
        // 4U: U1 ocupada, U2 libre, U3-U4 ocupadas.
        var devices = new[] { (1, 1), (3, 2) };
        Assert.Equal(2, RackUnitSlots.FirstFreeFromTop(4, devices, 1));
        Assert.Null(RackUnitSlots.FirstFreeFromTop(4, devices, 2));
    }

    [Fact]
    public void RackUnitSlots_ClampsDevicesOutsideTheRack()
    {
        // Equipo «por debajo» (U0, 2U → solo cuenta la U1) y equipo que sobresale por arriba (U9, 5U → U9-U10).
        var devices = new[] { (0, 2), (9, 5) };
        Assert.Equal(8, RackUnitSlots.FirstFreeFromTop(10, devices, 1));
        Assert.Equal(2, RackUnitSlots.FirstFreeFromTop(10, devices, 7));
        Assert.Null(RackUnitSlots.FirstFreeFromTop(10, devices, 8));
    }

    [Fact]
    public void RackUnitSlots_FullRack_ReturnsNull()
    {
        var devices = Enumerable.Range(1, 10).Select(u => (u, 1)).ToArray();
        Assert.Null(RackUnitSlots.FirstFreeFromTop(10, devices, 1));
    }

    // ===================== RoomOverlapLabels =====================

    [Theory]
    [InlineData("", "", "")]
    [InlineData("A", "", "A")]
    [InlineData("", "B", "B")]
    [InlineData("  ", "B", "B")]
    [InlineData("A", "  ", "A")]
    [InlineData("A", "B", "A · B")]
    public void JoinDetail_SkipsBlankParts(string a, string b, string expected)
    {
        Assert.Equal(expected, RoomOverlapLabels.JoinDetail(a, b));
    }

    [Fact]
    public void QuoteJoin_UsesLatinQuotes()
    {
        Assert.Equal("«A», «B»", RoomOverlapLabels.QuoteJoin(new[] { "A", "B" }));
        Assert.Equal("«A»\n«B»", RoomOverlapLabels.QuoteJoin(new[] { "A", "B" }, "\n"));
        Assert.Equal(string.Empty, RoomOverlapLabels.QuoteJoin(Array.Empty<string>()));
    }

    [Fact]
    public void OverlapMessages_FiltersByRoomOverlapCode()
    {
        var errors = new[]
        {
            TopologyIssue.Error(RoomOverlapLabels.OverlapErrorCode, "Solapa con «Sala B»"),
            TopologyIssue.Error("RequiredFieldMissing", "Falta el nombre"),
            TopologyIssue.Error(RoomOverlapLabels.OverlapErrorCode, "Solapa con «Sala C»"),
        };

        Assert.Equal("RoomOverlap", RoomOverlapLabels.OverlapErrorCode);
        Assert.True(RoomOverlapLabels.HasOverlap(errors));
        Assert.Equal(new[] { "Solapa con «Sala B»", "Solapa con «Sala C»" }, RoomOverlapLabels.OverlapMessages(errors));
        Assert.False(RoomOverlapLabels.HasOverlap(errors.Skip(1).Take(1)));
        Assert.Empty(RoomOverlapLabels.OverlapMessages(Array.Empty<TopologyIssue>()));
    }

    [Fact]
    public void OverlappingRoomNames_AreDistinctAndExcludeDefault()
    {
        var b = Rect("Sala B", 50, 50, 100, 100);
        var far = Rect("Sala Lejana", 1000, 1000, 50, 50);
        var def = new RoomDto(new RoomId(Guid.NewGuid()), Floor, "DEFAULT", string.Empty, Square(0, 0, 500), RoomShapeKind.Rectangle, IsDefault: true);
        var outlines = new[] { Square(0, 0, 100), Square(100, 100, 30) };

        var names = RoomOverlapLabels.OverlappingRoomNames(outlines, new[] { b, far, def });

        Assert.Equal(new[] { "Sala B" }, names);
    }

    [Fact]
    public void OverlappingRoomNames_SharedWallIsNotAnOverlap()
    {
        var neighbour = Rect("Vecina", 100, 0, 100, 100);
        Assert.Empty(RoomOverlapLabels.OverlappingRoomNames(new[] { Square(0, 0, 100) }, new[] { neighbour }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    [InlineData(360)]
    public void PredictRotationOverlapNames_ReportsUnselectedNonDefaultRooms(double angle)
    {
        var a = Rect("Sala A", 0, 0, 100, 100);
        var b = Rect("Sala B", 50, 50, 100, 100);
        var far = Rect("Sala Lejana", 1000, 1000, 50, 50);
        var def = new RoomDto(new RoomId(Guid.NewGuid()), Floor, "DEFAULT", string.Empty, Array.Empty<PlanPoint>(), RoomShapeKind.Polygon, IsDefault: true);
        var plan = Plan(a, b, far, def);

        var names = RoomOverlapLabels.PredictRotationOverlapNames(plan, new[] { a.Id }, angle, new PlanPoint(50, 50));

        Assert.Equal(new[] { "Sala B" }, names);
    }

    [Fact]
    public void PredictRotationOverlapNames_IgnoresRoomsRotatingTogether()
    {
        var a = Rect("Sala A", 0, 0, 100, 100);
        var b = Rect("Sala B", 50, 50, 100, 100);
        var plan = Plan(a, b);

        Assert.Empty(RoomOverlapLabels.PredictRotationOverlapNames(plan, new[] { a.Id, b.Id }, 0, new PlanPoint(75, 75)));
    }

    [Fact]
    public void PredictRotationOverlapNames_RotationCanCreateOverlap()
    {
        // Sala alargada horizontal; al girar 90° sobre su centro invade la sala de arriba.
        var bar = Rect("Pasillo", 0, 200, 400, 40);
        var above = Rect("Despacho", 150, 0, 100, 100);
        var plan = Plan(bar, above);

        Assert.Empty(RoomOverlapLabels.PredictRotationOverlapNames(plan, new[] { bar.Id }, 0, new PlanPoint(200, 220)));
        Assert.Equal(new[] { "Despacho" }, RoomOverlapLabels.PredictRotationOverlapNames(plan, new[] { bar.Id }, 90, new PlanPoint(200, 220)));
    }

    // ===================== OrthogonalRouteMath (trazado UTP ortogonal) =====================

    [Theory]
    [InlineData(0, 0, 10, 2, CableBendOrder.HorizontalFirst)]
    [InlineData(0, 0, 2, 10, CableBendOrder.VerticalFirst)]
    [InlineData(0, 0, 5, 5, CableBendOrder.HorizontalFirst)]   // empate → H primero (|dx| ≥ |dy|)
    [InlineData(0, 0, -10, 3, CableBendOrder.HorizontalFirst)]
    [InlineData(0, 0, -3, -10, CableBendOrder.VerticalFirst)]
    [InlineData(4, 4, 4, 4, CableBendOrder.HorizontalFirst)]   // tramo nulo
    public void DominantOrder_FollowsDominantAxis(double ax, double ay, double bx, double by, CableBendOrder expected)
    {
        Assert.Equal(expected, OrthogonalRouteMath.DominantOrder(new PlanPoint(ax, ay), new PlanPoint(bx, by)));
    }

    [Theory]
    [InlineData(CableBendOrder.HorizontalFirst, CableBendOrder.VerticalFirst)]
    [InlineData(CableBendOrder.VerticalFirst, CableBendOrder.HorizontalFirst)]
    public void Invert_SwapsHvAndVh(CableBendOrder order, CableBendOrder expected)
    {
        Assert.Equal(expected, OrthogonalRouteMath.Invert(order));
        Assert.Equal(order, OrthogonalRouteMath.Invert(OrthogonalRouteMath.Invert(order)));
    }

    [Theory]
    [InlineData(CableBendOrder.HorizontalFirst, 30, 10)] // (B.X, A.Y)
    [InlineData(CableBendOrder.VerticalFirst, 10, 50)]   // (A.X, B.Y)
    public void Elbow_IsA90DegreeCorner(CableBendOrder order, double ex, double ey)
    {
        var a = new PlanPoint(10, 10);
        var b = new PlanPoint(30, 50);
        var elbow = OrthogonalRouteMath.Elbow(a, b, order);

        Assert.Equal(new PlanPoint(ex, ey), elbow);
        Assert.True(OrthogonalRouteMath.IsOrthogonal(new[] { a, elbow, b }));
        Assert.Equal(60, OrthogonalRouteMath.MeasureLength(new[] { a, elbow, b }), 9);
    }

    [Theory]
    // auto, manual, autoClear, invertedClear → elegido, autoInvertido
    [InlineData(CableBendOrder.HorizontalFirst, false, true, true, CableBendOrder.HorizontalFirst, false)]
    [InlineData(CableBendOrder.HorizontalFirst, false, false, true, CableBendOrder.VerticalFirst, true)]
    [InlineData(CableBendOrder.VerticalFirst, false, false, true, CableBendOrder.HorizontalFirst, true)]
    [InlineData(CableBendOrder.HorizontalFirst, false, false, false, CableBendOrder.HorizontalFirst, false)]
    [InlineData(CableBendOrder.HorizontalFirst, true, true, true, CableBendOrder.VerticalFirst, false)]
    [InlineData(CableBendOrder.VerticalFirst, true, false, false, CableBendOrder.HorizontalFirst, false)]
    public void ChooseLegOrder_AppliesManualThenDominantThenInverted(
        CableBendOrder auto, bool manual, bool autoClear, bool invertedClear, CableBendOrder expected, bool expectedAutoFlipped)
    {
        var (order, autoFlipped) = OrthogonalRouteMath.ChooseLegOrder(auto, manual, o => o == auto ? autoClear : invertedClear);

        Assert.Equal(expected, order);
        Assert.Equal(expectedAutoFlipped, autoFlipped);
    }

    [Fact]
    public void ChooseLegOrder_ManualFlipDoesNotEvaluateClearance()
    {
        var calls = 0;
        OrthogonalRouteMath.ChooseLegOrder(CableBendOrder.HorizontalFirst, manualFlip: true, _ =>
        {
            calls++;
            return true;
        });

        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(0.0, true)]
    [InlineData(0.009, true)]   // dentro de la tolerancia de eje
    [InlineData(0.5, false)]
    public void IsOrthogonal_UsesAxisTolerance(double drift, bool expected)
    {
        var route = new[] { new PlanPoint(0, 0), new PlanPoint(100, drift), new PlanPoint(100, 50) };
        Assert.Equal(expected, OrthogonalRouteMath.IsOrthogonal(route));
    }

    [Fact]
    public void MeasureLength_IsManhattanAndZeroForShortPaths()
    {
        Assert.Equal(0, OrthogonalRouteMath.MeasureLength(Array.Empty<PlanPoint>()));
        Assert.Equal(0, OrthogonalRouteMath.MeasureLength(new[] { new PlanPoint(3, 4) }));
        Assert.Equal(7, OrthogonalRouteMath.MeasureLength(new[] { new PlanPoint(0, 0), new PlanPoint(3, 4) }));
    }

    [Theory]
    [InlineData(5, 5, true, true)]      // interior
    [InlineData(15, 5, false, false)]   // exterior
    [InlineData(-1, 5, false, false)]
    [InlineData(10, 5, false, true)]    // borde derecho: la regla par-impar lo deja fuera; PointInPolygon lo cuenta dentro
    public void ContainsPointEvenOdd_KeepsHistoricBoundarySemantics(double x, double y, bool evenOdd, bool pointInPolygon)
    {
        var square = Square(0, 0, 10);
        var p = new PlanPoint(x, y);

        Assert.Equal(evenOdd, OrthogonalRouteMath.ContainsPointEvenOdd(square, p));
        Assert.Equal(pointInPolygon, RoomGeometryHelper.PointInPolygon(square, p));
    }

    [Fact]
    public void ContainsPointEvenOdd_DegeneratePolygonsAreEmpty()
    {
        Assert.False(OrthogonalRouteMath.ContainsPointEvenOdd(Array.Empty<PlanPoint>(), new PlanPoint(0, 0)));
        Assert.False(OrthogonalRouteMath.ContainsPointEvenOdd(new[] { new PlanPoint(0, 0), new PlanPoint(10, 0) }, new PlanPoint(5, 0)));
    }

    // ===================== RoomGeometryHelper (geometría compartida) =====================

    [Theory]
    [InlineData(0, 0, 3, 4, 5)]
    [InlineData(-3, -4, 0, 0, 5)]
    [InlineData(1, 1, 1, 1, 0)]
    [InlineData(0, 0, 0, 7, 7)]
    public void Distance_IsEuclidean(double ax, double ay, double bx, double by, double expected)
    {
        Assert.Equal(expected, RoomGeometryHelper.Distance(new PlanPoint(ax, ay), new PlanPoint(bx, by)), 9);
    }

    // ===================== utilidades =====================

    private static IReadOnlyList<PlanPoint> Square(double x, double y, double side) =>
        RoomGeometryHelper.RectToPolygon(new PlanRect(x, y, side, side));

    private static RoomDto Rect(string name, double x, double y, double w, double h) =>
        new(new RoomId(Guid.NewGuid()), Floor, name, "Oficina", RoomGeometryHelper.RectToPolygon(new PlanRect(x, y, w, h)), RoomShapeKind.Rectangle);

    private static FloorPlanDto Plan(params RoomDto[] rooms) =>
        new(Floor, "Sede", "P0", 2000, 2000, 20, rooms, Array.Empty<RackPlacementDto>(), Array.Empty<OutletPlacementDto>(), Array.Empty<CableRunDto>());
}
