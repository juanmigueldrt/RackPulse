using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;
using Xunit;

namespace RackPulse.Tests;

// ORC-267 · Unión geométrica pura de salas.
public sealed class Orc267RoomUnionTests
{
    private static IReadOnlyList<PlanPoint> Rect(double x, double y, double w, double h)
        => new[] { new PlanPoint(x, y), new PlanPoint(x + w, y), new PlanPoint(x + w, y + h), new PlanPoint(x, y + h) };

    private static IReadOnlyList<PlanPoint> Rot(IReadOnlyList<PlanPoint> p, double deg, PlanPoint c)
    {
        var r = deg * Math.PI / 180;
        return p.Select(v => new PlanPoint(
            c.X + (v.X - c.X) * Math.Cos(r) - (v.Y - c.Y) * Math.Sin(r),
            c.Y + (v.X - c.X) * Math.Sin(r) + (v.Y - c.Y) * Math.Cos(r))).ToArray();
    }

    private static RoomUnionResult U(double tol, params IReadOnlyList<PlanPoint>[] polys) => RoomUnion.Union(polys, tol);

    private static void AssertOk(RoomUnionResult r, double area)
    {
        Assert.Equal(RoomUnionOutcome.Ok, r.Outcome);
        Assert.Equal(1, r.ComponentCount);
        Assert.Equal(0, r.HoleCount);
        Assert.True(RoomGeometryHelper.IsSimplePolygon(r.Outline));
        Assert.Equal(area, RoomGeometryHelper.Area(r.Outline), 3);
        Assert.Equal(r.Outline.Count, OctilinearPath.RemoveCollinear(r.Outline).Count);
    }

    [Fact]
    public void Adjacent_rectangles_give_one_rectangle()
    {
        var r = U(1, Rect(0, 0, 100, 50), Rect(100, 0, 100, 50));
        AssertOk(r, 10000);
        Assert.Equal(4, r.Outline.Count);
    }

    [Fact]
    public void Overlapping_rectangles()
    {
        var r = U(1, Rect(0, 0, 100, 100), Rect(50, 50, 100, 100));
        AssertOk(r, 17500);
        Assert.Equal(8, r.Outline.Count);
    }

    [Fact]
    public void L_shape_has_six_vertices()
    {
        var r = U(1, Rect(0, 0, 100, 50), Rect(0, 50, 50, 50));
        AssertOk(r, 7500);
        Assert.Equal(6, r.Outline.Count);
    }

    [Fact]
    public void Chain_of_three()
    {
        var r = U(1, Rect(0, 0, 50, 50), Rect(50, 0, 50, 50), Rect(100, 0, 50, 50));
        AssertOk(r, 7500);
        Assert.Equal(4, r.Outline.Count);
    }

    [Fact]
    public void Diagonal_45_room()
    {
        var tri = new[] { new PlanPoint(100, 0), new PlanPoint(150, 50), new PlanPoint(100, 50) };
        var r = U(1, Rect(0, 0, 100, 50), tri);
        AssertOk(r, 5000 + 1250);
    }

    [Fact]
    public void Rotated_30_overlapping()
    {
        var a = Rect(0, 0, 100, 100);
        var b = Rot(Rect(60, 20, 100, 60), 30, new PlanPoint(110, 50));
        var r = U(1, a, b);
        Assert.Equal(RoomUnionOutcome.Ok, r.Outcome);
        Assert.True(RoomGeometryHelper.IsSimplePolygon(r.Outline));
        Assert.True(RoomGeometryHelper.Area(r.Outline) > 10000);
    }

    [Fact]
    public void Gap_within_tolerance_closes()
    {
        var r = U(1, Rect(0, 0, 100, 50), Rect(100.5, 0, 100, 50));
        Assert.Equal(RoomUnionOutcome.Ok, r.Outcome);
        Assert.Equal(4, r.Outline.Count);
    }

    [Fact]
    public void Gap_with_misaligned_vertices_closes()
    {
        var r = U(1, Rect(0, 0, 100, 100), Rect(100.4, 20, 100, 50));
        Assert.Equal(RoomUnionOutcome.Ok, r.Outcome);
        Assert.True(RoomGeometryHelper.IsSimplePolygon(r.Outline));
    }

    [Fact]
    public void Gap_beyond_tolerance_is_disjoint()
    {
        var r = U(1, Rect(0, 0, 100, 50), Rect(103, 0, 100, 50));
        Assert.Equal(RoomUnionOutcome.Disjoint, r.Outcome);
        Assert.Equal(2, r.ComponentCount);
        Assert.Empty(r.Outline);
    }

    [Fact]
    public void Corner_only_contact_is_disjoint()
    {
        var r = U(1, Rect(0, 0, 50, 50), Rect(50, 50, 50, 50));
        Assert.Equal(RoomUnionOutcome.Disjoint, r.Outcome);
    }

    [Fact]
    public void Ring_with_courtyard_has_holes()
    {
        var r = U(1, Rect(0, 0, 300, 100), Rect(0, 200, 300, 100), Rect(0, 100, 100, 100), Rect(200, 100, 100, 100));
        Assert.Equal(RoomUnionOutcome.HasHoles, r.Outcome);
        Assert.Equal(1, r.HoleCount);
    }

    [Fact]
    public void Contained_room_yields_outer()
    {
        var r = U(1, Rect(0, 0, 100, 100), Rect(20, 20, 30, 30));
        AssertOk(r, 10000);
    }

    [Fact]
    public void Identical_rooms()
    {
        var r = U(1, Rect(0, 0, 100, 100), Rect(0, 0, 100, 100));
        AssertOk(r, 10000);
    }

    [Fact]
    public void Deterministic_under_permutation()
    {
        var a = Rect(0, 0, 100, 100);
        var b = Rect(50, 50, 100, 100);
        var c = Rect(150, 0, 50, 100);
        var r1 = U(1, a, b, c);
        var r2 = U(1, c, a, b);
        var r3 = U(1, b, c, a);
        Assert.Equal(RoomUnionOutcome.Ok, r1.Outcome);
        Assert.Equal(r1.Outline, r2.Outline);
        Assert.Equal(r1.Outline, r3.Outline);
    }

    [Fact]
    public void Winding_follows_base_and_start_is_min_y_x()
    {
        var a = Rect(0, 0, 100, 50);
        var b = Rect(100, 0, 100, 50);
        var fwd = U(1, a, b).Outline;
        var rev = U(1, a.Reverse().ToArray(), b).Outline;
        Assert.Equal(new PlanPoint(0, 0), fwd[0]);
        Assert.Equal(new PlanPoint(0, 0), rev[0]);
        Assert.NotEqual(Math.Sign(Signed(fwd)), Math.Sign(Signed(rev)));
    }

    private static double Signed(IReadOnlyList<PlanPoint> p)
    {
        double s = 0;
        for (var i = 0; i < p.Count; i++) { var q = p[(i + 1) % p.Count]; s += p[i].X * q.Y - q.X * p[i].Y; }
        return s;
    }

    [Fact]
    public void Invalid_inputs()
    {
        Assert.Equal(RoomUnionOutcome.InvalidInput, RoomUnion.Union(new[] { Rect(0, 0, 10, 10) }).Outcome);
        Assert.Equal(RoomUnionOutcome.InvalidInput, U(1, Rect(0, 0, 10, 10), new[] { new PlanPoint(0, 0), new PlanPoint(1, 1) }).Outcome);
        var bow = new[] { new PlanPoint(0, 0), new PlanPoint(10, 10), new PlanPoint(10, 0), new PlanPoint(0, 10) };
        Assert.Equal(RoomUnionOutcome.InvalidInput, U(1, Rect(0, 0, 10, 10), bow).Outcome);
        var nan = new[] { new PlanPoint(double.NaN, 0), new PlanPoint(1, 0), new PlanPoint(1, 1) };
        Assert.Equal(RoomUnionOutcome.InvalidInput, U(1, Rect(0, 0, 10, 10), nan).Outcome);
    }

    [Fact]
    public void Inputs_are_not_mutated()
    {
        var a = Rect(0, 0, 100, 50).ToArray();
        var b = Rect(100.5, 0, 100, 50).ToArray();
        var ac = a.ToArray();
        var bc = b.ToArray();
        U(1, a, b);
        Assert.Equal(ac, a);
        Assert.Equal(bc, b);
    }
}
