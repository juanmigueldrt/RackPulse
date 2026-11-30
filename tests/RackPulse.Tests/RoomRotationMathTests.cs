using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;

namespace RackPulse.Tests;

/// <summary>ORC-234 · matemática pura del giro libre de salas (<see cref="RoomRotationMath"/> y <see cref="RoomRotationPlanner"/>).</summary>
public sealed class RoomRotationMathTests
{
    private const double RelTol = 1e-9;

    private static readonly IReadOnlyList<PlanPoint> RectRoom = RoomGeometryHelper.RectToPolygon(new PlanRect(100, 50, 200, 120));

    // Sala en L (6 vértices).
    private static readonly IReadOnlyList<PlanPoint> LRoom = new[]
    {
        new PlanPoint(-40, 10), new PlanPoint(160, 10), new PlanPoint(160, 90),
        new PlanPoint(60, 90), new PlanPoint(60, 210), new PlanPoint(-40, 210),
    };

    private static readonly PlanPoint OddPivot = new(37.5, -12.25);

    public static TheoryData<double> AllAngles => new() { 15, 30, 45, 90, 180, -37.5, 360, 720 };

    [Theory]
    [MemberData(nameof(AllAngles))]
    public void RotatePolygon_PreservesArea_EdgeLengths_AndAllDistances(double deg)
    {
        foreach (var polygon in new[] { RectRoom, LRoom })
        {
            var rotated = RoomRotationMath.RotatePolygon(polygon, OddPivot, deg);
            Assert.Equal(polygon.Count, rotated.Count);
            AssertRel(RoomGeometryHelper.Area(polygon), RoomGeometryHelper.Area(rotated));
            for (var i = 0; i < polygon.Count; i++)
            {
                for (var j = i + 1; j < polygon.Count; j++) // incluye todas las aristas y diagonales
                    AssertRel(RoomGeometryHelper.Distance(polygon[i], polygon[j]), RoomGeometryHelper.Distance(rotated[i], rotated[j]));
                // Distancia al pivote conservada.
                AssertRel(RoomGeometryHelper.Distance(polygon[i], OddPivot), RoomGeometryHelper.Distance(rotated[i], OddPivot));
            }
            Assert.True(RoomGeometryHelper.IsSimplePolygon(rotated));
        }
    }

    [Theory]
    [MemberData(nameof(AllAngles))]
    public void RotatePolygon_PlusThenMinus_RecoversOriginal(double deg)
    {
        foreach (var polygon in new[] { RectRoom, LRoom })
        {
            var back = RoomRotationMath.RotatePolygon(RoomRotationMath.RotatePolygon(polygon, OddPivot, deg), OddPivot, -deg);
            for (var i = 0; i < polygon.Count; i++)
            {
                Assert.Equal(polygon[i].X, back[i].X, 9);
                Assert.Equal(polygon[i].Y, back[i].Y, 9);
            }
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-90)]
    [InlineData(270)]
    public void QuarterTurns_AreExact_AndStayRectangles(double deg)
    {
        var pivot = new PlanPoint(200, 110);
        var rotated = RoomRotationMath.RotatePolygon(RectRoom, pivot, deg);
        var k = (((int)Math.Round(deg / 90) % 4) + 4) % 4;
        for (var i = 0; i < RectRoom.Count; i++)
        {
            var dx = RectRoom[i].X - pivot.X;
            var dy = RectRoom[i].Y - pivot.Y;
            var expected = k switch
            {
                0 => new PlanPoint(pivot.X + dx, pivot.Y + dy),
                1 => new PlanPoint(pivot.X - dy, pivot.Y + dx), // horario en pantalla (Y hacia abajo)
                2 => new PlanPoint(pivot.X - dx, pivot.Y - dy),
                _ => new PlanPoint(pivot.X + dy, pivot.Y - dx),
            };
            Assert.Equal(expected, rotated[i]); // igualdad exacta, sin deriva trigonométrica
        }
        Assert.Equal(RoomShapeKind.Rectangle, RoomGeometryHelper.ShapeOf(rotated));
        Assert.True(RoomRotationMath.IsQuarterTurn(deg));
    }

    [Fact]
    public void PositiveAngle_IsClockwiseOnScreen()
    {
        // Un punto a la derecha del pivote, girado +90°, queda DEBAJO (Y crece hacia abajo).
        var p = RoomRotationMath.RotatePoint(new PlanPoint(10, 0), new PlanPoint(0, 0), 90);
        Assert.Equal(new PlanPoint(0, 10), p);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(45)]
    [InlineData(-37.5)]
    public void FreeAngles_TurnRectangleIntoExactFourVertexPolygon(double deg)
    {
        var rotated = RoomRotationMath.RotatePolygon(RectRoom, RoomRotationMath.Centroid(RectRoom), deg);
        Assert.Equal(4, rotated.Count);
        Assert.Equal(RoomShapeKind.Polygon, RoomGeometryHelper.ShapeOf(rotated));
        AssertRel(RoomGeometryHelper.Area(RectRoom), RoomGeometryHelper.Area(rotated));
        Assert.False(RoomRotationMath.IsQuarterTurn(deg));
    }

    [Fact]
    public void Centroid_UsesArea_AndFallsBackToMeanWhenDegenerate()
    {
        Assert.Equal(new PlanPoint(200, 110), RoomRotationMath.Centroid(RectRoom));
        // L: rect 200×80 (centro 60,50) + rect 100×120 (centro 10,150) → ponderado por área.
        var c = RoomRotationMath.Centroid(LRoom);
        Assert.Equal((60 * 16000 + 10 * 12000) / 28000.0, c.X, 9);
        Assert.Equal((50 * 16000 + 150 * 12000) / 28000.0, c.Y, 9);
        var degenerate = new[] { new PlanPoint(0, 0), new PlanPoint(10, 0), new PlanPoint(20, 0) };
        Assert.Equal(new PlanPoint(10, 0), RoomRotationMath.Centroid(degenerate));
    }

    [Fact]
    public void GroupPivot_IsInvariantUnderRotationOfTheWholeGroup()
    {
        var rooms = new[] { Room(RectRoom), Room(LRoom) };
        var pivot = RoomRotationMath.GroupPivot(rooms);
        foreach (var deg in new[] { 15.0, 30, 45, 90, -37.5 })
        {
            var rotated = rooms.Select(r => r with { Outline = RoomRotationMath.RotatePolygon(r.Outline, pivot, deg) }).ToArray();
            var after = RoomRotationMath.GroupPivot(rotated);
            Assert.Equal(pivot.X, after.X, 7);
            Assert.Equal(pivot.Y, after.Y, 7);
        }
    }

    [Fact]
    public void GroupPivotAndBounds_ExcludeDefaultAndOutlineLessRooms()
    {
        var a = Room(RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 100, 100)));          // área 10 000, centro (50, 50)
        var b = Room(RoomGeometryHelper.RectToPolygon(new PlanRect(200, 0, 100, 300)));        // área 30 000, centro (250, 150)
        var dflt = Room(Array.Empty<PlanPoint>()) with { IsDefault = true, Name = "DEFAULT" };
        var defaultWithJunk = Room(RoomGeometryHelper.RectToPolygon(new PlanRect(-5000, -5000, 10, 10))) with { IsDefault = true };
        var twoPoints = Room(new[] { new PlanPoint(9000, 9000), new PlanPoint(9100, 9100) });

        var pivot = RoomRotationMath.GroupPivot(new[] { a, dflt, b, defaultWithJunk, twoPoints });
        Assert.Equal((50 * 10000 + 250 * 30000) / 40000.0, pivot.X, 9);
        Assert.Equal((50 * 10000 + 150 * 30000) / 40000.0, pivot.Y, 9);
        Assert.Equal(new PlanRect(0, 0, 300, 300), RoomRotationMath.GroupBounds(new[] { a, dflt, b, defaultWithJunk, twoPoints }));
        Assert.True(RoomRotationMath.GroupBounds(new[] { dflt, twoPoints }).IsEmpty);
    }

    [Fact]
    public void Snap_Normalize_DragDelta_AndRackOrientation()
    {
        Assert.Equal(30, RoomRotationMath.Snap(37, 15));
        Assert.Equal(45, RoomRotationMath.Snap(38, 15));
        Assert.Equal(-30, RoomRotationMath.Snap(-37, 15));
        Assert.Equal(170, RoomRotationMath.NormalizeSigned(-190));
        Assert.Equal(180, RoomRotationMath.NormalizeSigned(-180));
        Assert.Equal(0, RoomRotationMath.NormalizeSigned(720));
        Assert.Equal(0, RoomRotationMath.NormalizeSigned(double.NaN));
        Assert.Equal(350, RoomRotationMath.Normalize360(-10));
        Assert.Equal(0, RoomRotationMath.Normalize360(double.PositiveInfinity));

        var pivot = new PlanPoint(0, 0);
        Assert.Equal(90, RoomRotationMath.AngleAt(pivot, new PlanPoint(0, 10)), 9);
        Assert.Equal(90, RoomRotationMath.DragDelta(pivot, new PlanPoint(10, 0), new PlanPoint(0, 10)), 9);
        Assert.Equal(-20, RoomRotationMath.DragDelta(pivot, PolarPoint(170), PolarPoint(150)), 9);
        Assert.Equal(20, RoomRotationMath.DragDelta(pivot, PolarPoint(170), PolarPoint(-170)), 9); // cruza ±180°

        Assert.Equal(90, RoomRotationMath.RackOrientationAfter(90, 30));
        Assert.Equal(180, RoomRotationMath.RackOrientationAfter(90, 50));
        Assert.Equal(0, RoomRotationMath.RackOrientationAfter(270, 90));
        Assert.Equal(270, RoomRotationMath.RackOrientationAfter(0, -90));
    }

    [Fact]
    public void RerouteCable_IsAlwaysOrthogonal()
    {
        IReadOnlyList<PlanPoint> cable = new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(100, 50) };
        var pivot = new PlanPoint(40, 20);

        // Ningún extremo movido: mismos vértices.
        var same = RoomRotationPlanner.RerouteCable(cable, CableBendOrder.HorizontalFirst, false, false, pivot, 30, out var bend0);
        Assert.Same(cable, same);
        Assert.Equal(CableBendOrder.HorizontalFirst, bend0);

        // Un extremo movido: L reconstruida con el extremo girado.
        var one = RoomRotationPlanner.RerouteCable(cable, CableBendOrder.HorizontalFirst, true, false, pivot, 30, out var bend1);
        AssertOrthogonal(one);
        Assert.Equal(RoomRotationMath.RotatePoint(cable[0], pivot, 30), one[0]);
        Assert.Equal(cable[^1], one[^1]);
        Assert.Equal(CableBendOrder.HorizontalFirst, bend1);

        var endOnly = RoomRotationPlanner.RerouteCable(cable, CableBendOrder.VerticalFirst, false, true, pivot, 45, out _);
        AssertOrthogonal(endOnly);
        Assert.Equal(cable[0], endOnly[0]);
        Assert.Equal(RoomRotationMath.RotatePoint(cable[^1], pivot, 45), endOnly[^1]);

        // Ambos movidos en 90°·k: el trazado gira entero y exacto.
        foreach (var k in new[] { 90.0, 180, -90, 270 })
        {
            var all = RoomRotationPlanner.RerouteCable(cable, CableBendOrder.HorizontalFirst, true, true, pivot, k, out var bendK);
            AssertOrthogonal(all);
            Assert.Equal(RoomRotationMath.RotatePolygon(cable, pivot, k), all);
            var expectedBend = Math.Abs(k) % 180 == 90 ? CableBendOrder.VerticalFirst : CableBendOrder.HorizontalFirst;
            Assert.Equal(expectedBend, bendK);
            AssertRel(CableRouteBuilder.LengthPx(cable), CableRouteBuilder.LengthPx(all));
        }

        // Ambos movidos en ángulos libres: L ortogonal entre los extremos girados.
        foreach (var deg in new[] { 30.0, 45 })
        {
            var free = RoomRotationPlanner.RerouteCable(cable, CableBendOrder.HorizontalFirst, true, true, pivot, deg, out var bendF);
            AssertOrthogonal(free);
            Assert.Equal(RoomRotationMath.RotatePoint(cable[0], pivot, deg), free[0]);
            Assert.Equal(RoomRotationMath.RotatePoint(cable[^1], pivot, deg), free[^1]);
            Assert.Equal(CableBendOrder.HorizontalFirst, bendF);
        }
    }

    [Fact]
    public void IsMember_RespectsSelectedAndUnselectedRooms()
    {
        var selId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var selected = new[] { new RotationOutline(selId, RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 100, 100))) };
        // Sala no seleccionada que solapa la esquina inferior derecha.
        var unselected = new[] { new RotationOutline(otherId, RoomGeometryHelper.RectToPolygon(new PlanRect(80, 80, 50, 50))) };

        Assert.True(RoomRotationPlanner.IsMember(new PlanPoint(50, 50), null, selected, unselected));
        Assert.True(RoomRotationPlanner.IsMember(new PlanPoint(100, 50), null, selected, unselected)); // borde
        Assert.False(RoomRotationPlanner.IsMember(new PlanPoint(150, 50), null, selected, unselected));
        Assert.True(RoomRotationPlanner.IsMember(new PlanPoint(90, 90), selId, selected, unselected));
        Assert.False(RoomRotationPlanner.IsMember(new PlanPoint(90, 90), otherId, selected, unselected));
        Assert.True(RoomRotationPlanner.IsMember(new PlanPoint(50, 50), Guid.NewGuid(), selected, unselected)); // p. ej. DEFAULT desfasada
    }

    [Fact]
    public void Preview_DoesNotMutateOriginal_AndRotatesRoomsRacksOutletsAndCablesTogether()
    {
        var floorId = new FloorId(Guid.NewGuid());
        var inRoom = new RoomDto(new RoomId(Guid.NewGuid()), floorId, "Sala A", "Técnica", RoomGeometryHelper.RectToPolygon(new PlanRect(100, 100, 200, 100)), RoomShapeKind.Rectangle);
        var other = new RoomDto(new RoomId(Guid.NewGuid()), floorId, "Sala B", "Oficina", RoomGeometryHelper.RectToPolygon(new PlanRect(600, 100, 100, 100)), RoomShapeKind.Rectangle);
        var rackIn = new RackPlacementDto(new RackId(Guid.NewGuid()), "R-IN", new PlanPoint(150, 130), 0, RoomId: inRoom.Id);
        var rackOut = new RackPlacementDto(new RackId(Guid.NewGuid()), "R-OUT", new PlanPoint(650, 150), 90, RoomId: other.Id);
        var outletIn = new OutletPlacementDto(new OutletId(Guid.NewGuid()), "RJ-IN", new PlanPoint(260, 170), inRoom.Id);
        var outletOut = new OutletPlacementDto(new OutletId(Guid.NewGuid()), "RJ-OUT", new PlanPoint(680, 180), other.Id);
        var cableInside = new CableRunDto(new CableRunId(Guid.NewGuid()), null, outletIn.OutletId,
            CableRouteBuilder.BuildL(rackIn.Position, outletIn.Position, CableBendOrder.HorizontalFirst), CableBendOrder.HorizontalFirst, "C-IN");
        var cableCross = new CableRunDto(new CableRunId(Guid.NewGuid()), null, outletOut.OutletId,
            CableRouteBuilder.BuildL(rackIn.Position, outletOut.Position, CableBendOrder.VerticalFirst), CableBendOrder.VerticalFirst, "C-CROSS");
        var cableOutside = new CableRunDto(new CableRunId(Guid.NewGuid()), null, outletOut.OutletId,
            CableRouteBuilder.BuildL(rackOut.Position, outletOut.Position, CableBendOrder.HorizontalFirst), CableBendOrder.HorizontalFirst, "C-OUT");
        var plan = new FloorPlanDto(floorId, "Sede", "P0", 800, 600, 20, new[] { inRoom, other }, new[] { rackIn, rackOut },
            new[] { outletIn, outletOut }, new[] { cableInside, cableCross, cableOutside });
        var snapshot = plan.Rooms.Select(r => r.Outline.ToArray()).ToArray();

        var pivot = RoomRotationMath.GroupPivot(new[] { inRoom });
        var preview = RoomRotationPlanner.Preview(plan, new[] { inRoom.Id }, 30, pivot);

        // El original no cambia.
        Assert.NotSame(plan, preview);
        Assert.Equal(snapshot[0], plan.Rooms[0].Outline);
        Assert.Equal(snapshot[1], plan.Rooms[1].Outline);
        Assert.Equal(new PlanPoint(150, 130), plan.Racks[0].Position);
        Assert.Equal(new PlanPoint(260, 170), plan.Outlets[0].Position);
        Assert.Same(cableInside, plan.CableRuns[0]);

        // Sala, rack, roseta y cables girados solidariamente.
        var rotatedRoom = preview.Rooms.Single(r => r.Id == inRoom.Id);
        Assert.Equal(RoomRotationMath.RotatePolygon(inRoom.Outline, pivot, 30), rotatedRoom.Outline);
        Assert.Equal(RoomShapeKind.Polygon, rotatedRoom.ShapeKind);
        Assert.Same(other, preview.Rooms.Single(r => r.Id == other.Id));
        var pr = preview.Racks.Single(r => r.RackId == rackIn.RackId);
        Assert.Equal(RoomRotationMath.RotatePoint(rackIn.Position, pivot, 30), pr.Position);
        Assert.Equal(0, pr.RotationDeg);
        Assert.True(RoomGeometryHelper.PointInPolygon(rotatedRoom.Outline, pr.Position));
        Assert.Same(rackOut, preview.Racks.Single(r => r.RackId == rackOut.RackId));
        var po = preview.Outlets.Single(o => o.OutletId == outletIn.OutletId);
        Assert.Equal(RoomRotationMath.RotatePoint(outletIn.Position, pivot, 30), po.Position);
        Assert.True(RoomGeometryHelper.PointInPolygon(rotatedRoom.Outline, po.Position));
        Assert.Same(outletOut, preview.Outlets.Single(o => o.OutletId == outletOut.OutletId));

        var c1 = preview.CableRuns.Single(c => c.Id == cableInside.Id);
        AssertOrthogonal(c1.Vertices);
        Assert.Equal(pr.Position, c1.Vertices[0]);
        Assert.Equal(po.Position, c1.Vertices[^1]);
        var c2 = preview.CableRuns.Single(c => c.Id == cableCross.Id);
        AssertOrthogonal(c2.Vertices);
        Assert.Equal(pr.Position, c2.Vertices[0]);
        Assert.Equal(outletOut.Position, c2.Vertices[^1]);
        Assert.Same(cableOutside, preview.CableRuns.Single(c => c.Id == cableOutside.Id));

        // Giro nulo: plano equivalente.
        var none = RoomRotationPlanner.Preview(plan, new[] { inRoom.Id }, 360, pivot);
        Assert.Same(plan.Rooms, none.Rooms);
    }

    private static RoomDto Room(IReadOnlyList<PlanPoint> outline)
        => new(new RoomId(Guid.NewGuid()), new FloorId(Guid.Empty), "Sala", "Oficina", outline);

    private static PlanPoint PolarPoint(double deg)
        => new(Math.Cos(deg * Math.PI / 180) * 10, Math.Sin(deg * Math.PI / 180) * 10);

    private static void AssertOrthogonal(IReadOnlyList<PlanPoint> vertices)
        => Assert.True(CableRouteBuilder.IsOrthogonal(vertices, out var bad), $"Tramo oblicuo en el segmento {bad}.");

    private static void AssertRel(double expected, double actual)
    {
        var err = Math.Abs(expected - actual) / Math.Max(1, Math.Abs(expected));
        Assert.True(err <= RelTol, $"Esperado {expected:R}, obtenido {actual:R} (error relativo {err:E2}).");
    }
}
