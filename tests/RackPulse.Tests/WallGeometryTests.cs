using RackPulse.Contracts.Dtos;
using RackPulse.Core.FloorPlan;

namespace RackPulse.Tests;

/// <summary>Geometría pura de paredes (recta y arco circular de P1 a P2).</summary>
public sealed class WallGeometryTests
{
    private static readonly PlanPoint A = new(0, 0);
    private static readonly PlanPoint B = new(100, 0); // cuerda 100, n = (0, 1)

    private static double Dist(PlanPoint p, PlanPoint q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));

    [Fact]
    public void BelowEpsilon_IsStraight()
    {
        Assert.True(WallGeometry.IsStraight(0.009));
        Assert.False(WallGeometry.IsStraight(0.011));
        var info = WallGeometry.Describe(A, B, 0.005);
        Assert.True(info.IsStraight);
        Assert.Equal(100, info.Length, 9);
        Assert.Equal(new PlanPoint(50, 0), info.Handle);
    }

    [Fact]
    public void Semicircle_HasRadiusHalfChord_CenterAtMidpoint_SagittaEqualsRadius()
    {
        var info = WallGeometry.Describe(A, B, 180);
        Assert.Equal(50, info.Radius, 9);
        Assert.Equal(50, info.Center.X, 9);
        Assert.Equal(0, info.Center.Y, 9);
        Assert.Equal(50, info.Sagitta, 9);
        Assert.Equal(50, info.Handle.X, 9);
        Assert.Equal(50, info.Handle.Y, 9);
        Assert.Equal(Math.PI * 50, info.Length, 9);
    }

    [Fact]
    public void Quarter_HasRadiusChordOverSqrt2_AndArcLength()
    {
        var info = WallGeometry.Describe(A, B, 90);
        var r = 100 / Math.Sqrt(2);
        Assert.Equal(r, info.Radius, 9);
        Assert.Equal(r * Math.PI / 2, info.Length, 9);
        Assert.Equal(r * (1 - Math.Cos(Math.PI / 4)), info.Sagitta, 9);
        Assert.Equal(50, info.Center.X, 9);
        Assert.Equal(-50, info.Center.Y, 9); // el centro queda al lado opuesto del tirador
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(30)]
    [InlineData(-30)]
    [InlineData(45)]
    [InlineData(-45)]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(179)]
    [InlineData(-179)]
    [InlineData(180)]
    [InlineData(-180)]
    public void HandleRoundTrip_RecoversSweep(double sweep)
    {
        var handle = WallGeometry.Describe(A, B, sweep).Handle;
        Assert.Equal(sweep, WallGeometry.SweepFromHandle(A, B, handle, WallSweepSnap.None), 6);
    }

    [Fact]
    public void Handle_BeyondChordHalf_IsClampedTo180()
    {
        Assert.Equal(180, WallGeometry.SweepFromHandle(A, B, new PlanPoint(50, 400), WallSweepSnap.None), 9);
        Assert.Equal(-180, WallGeometry.SweepFromHandle(A, B, new PlanPoint(50, -400), WallSweepSnap.None), 9);
    }

    [Fact]
    public void Handle_SnapsToPresets_AndShiftUses15DegSteps()
    {
        var near90 = WallGeometry.Describe(A, B, 91.5).Handle;
        Assert.Equal(90, WallGeometry.SweepFromHandle(A, B, near90, WallSweepSnap.Presets), 9);
        var near45 = WallGeometry.Describe(A, B, -43).Handle;
        Assert.Equal(-45, WallGeometry.SweepFromHandle(A, B, near45, WallSweepSnap.Presets), 9);
        var near0 = WallGeometry.Describe(A, B, 2).Handle;
        Assert.Equal(0, WallGeometry.SweepFromHandle(A, B, near0, WallSweepSnap.Presets), 9);
        var far = WallGeometry.Describe(A, B, 70).Handle; // a más de 3° de cualquier preset
        Assert.Equal(70, WallGeometry.SweepFromHandle(A, B, far, WallSweepSnap.Presets), 6);
        Assert.Equal(75, WallGeometry.SweepFromHandle(A, B, far, WallSweepSnap.Step15), 9);
        Assert.Equal(-15, WallGeometry.SweepFromHandle(A, B, WallGeometry.Describe(A, B, -12).Handle, WallSweepSnap.Step15), 9);
    }

    [Fact]
    public void SweepFromRadius_SmallerThanHalfChord_Gives180_KeepingSign()
    {
        Assert.Equal(180, WallGeometry.SweepFromRadius(A, B, 10, 30), 9);
        Assert.Equal(-180, WallGeometry.SweepFromRadius(A, B, 10, -30), 9);
        Assert.Equal(180, WallGeometry.SweepFromRadius(A, B, 50, 0), 9);
        var r = 100 / Math.Sqrt(2);
        Assert.Equal(90, WallGeometry.SweepFromRadius(A, B, r, 10), 6);
        Assert.Equal(-90, WallGeometry.SweepFromRadius(A, B, r, -10), 6);
    }

    [Fact]
    public void WithLength_Straight_KeepsP1AndDirection()
    {
        var p2 = WallGeometry.WithLength(new PlanPoint(10, 10), new PlanPoint(10, 110), 0, 40);
        Assert.Equal(10, p2.X, 9);
        Assert.Equal(50, p2.Y, 9);
    }

    [Fact]
    public void WithLength_Arc_AchievesRequestedArcLength_KeepingP1DirectionAndSweep()
    {
        var p1 = new PlanPoint(5, 5);
        var p2 = WallGeometry.WithLength(p1, new PlanPoint(105, 5), 90, 200);
        Assert.Equal(5, p2.Y, 9);
        Assert.True(p2.X > 5);
        Assert.Equal(200, WallGeometry.Describe(p1, p2, 90).Length, 9);
    }

    [Fact]
    public void SplitAt_Half_IsContinuousAndHalvesSweep()
    {
        var (a, b) = WallGeometry.SplitAt(A, B, 90, 0.5);
        var h = WallGeometry.Describe(A, B, 90).Handle;
        Assert.Equal(A, a.P1);
        Assert.Equal(B, b.P2);
        Assert.Equal(a.P2, b.P1);
        Assert.True(Dist(a.P2, h) < 1e-9);
        Assert.Equal(45, a.SweepDeg, 9);
        Assert.Equal(45, b.SweepDeg, 9);
        // Ambas mitades pertenecen a la misma circunferencia.
        var c = WallGeometry.Describe(A, B, 90).Center;
        Assert.Equal(WallGeometry.Describe(A, B, 90).Radius, WallGeometry.Describe(a.P1, a.P2, a.SweepDeg).Radius, 9);
        Assert.True(Dist(c, WallGeometry.Describe(b.P1, b.P2, b.SweepDeg).Center) < 1e-9);
    }

    [Fact]
    public void SplitAt_Quarter_SplitsSweepProportionally()
    {
        var (a, b) = WallGeometry.SplitAt(A, B, -120, 0.25);
        Assert.Equal(-30, a.SweepDeg, 9);
        Assert.Equal(-90, b.SweepDeg, 9);
        Assert.Equal(a.P2, b.P1);
    }

    [Fact]
    public void SplitAt_Straight_Interpolates_WithZeroSweep()
    {
        var (a, b) = WallGeometry.SplitAt(A, B, 0, 0.3);
        Assert.Equal(new PlanPoint(30, 0), a.P2);
        Assert.Equal((0d, 0d), (a.SweepDeg, b.SweepDeg));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(180)]
    [InlineData(37)]
    public void Samples_LieAtRadiusFromCenter_AndEndAtP1P2(double sweep)
    {
        var info = WallGeometry.Describe(A, B, sweep);
        var pts = WallGeometry.Sample(A, B, sweep, 24);
        Assert.Equal(25, pts.Count);
        Assert.Equal(A, pts[0]);
        Assert.Equal(B, pts[^1]);
        Assert.All(pts, p => Assert.Equal(info.Radius, Dist(p, info.Center), 6));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(180)]
    [InlineData(-180)]
    [InlineData(30)]
    public void Sample_MidpointEqualsHandle(double sweep)
    {
        var info = WallGeometry.Describe(A, B, sweep);
        Assert.True(Dist(WallGeometry.PointAt(A, B, sweep, 0.5), info.Handle) < 1e-9);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(150)]
    public void IsClockwiseOnScreen_MatchesSampledTravelDirection(double sweep)
    {
        var info = WallGeometry.Describe(A, B, sweep);
        var p0 = WallGeometry.PointAt(A, B, sweep, 0.2);
        var p1 = WallGeometry.PointAt(A, B, sweep, 0.4);
        // Con Y hacia abajo, un ángulo creciente (atan2) es horario en pantalla.
        var a0 = Math.Atan2(p0.Y - info.Center.Y, p0.X - info.Center.X);
        var a1 = Math.Atan2(p1.Y - info.Center.Y, p1.X - info.Center.X);
        var delta = Math.Atan2(Math.Sin(a1 - a0), Math.Cos(a1 - a0));
        Assert.Equal(delta > 0, WallGeometry.IsClockwiseOnScreen(sweep));
    }

    [Fact]
    public void HitTest_Straight()
    {
        Assert.True(WallGeometry.HitTest(new PlanPoint(50, 4), A, B, 0, 3, 2));
        Assert.False(WallGeometry.HitTest(new PlanPoint(50, 6), A, B, 0, 3, 2));
        Assert.False(WallGeometry.HitTest(new PlanPoint(110, 0), A, B, 0, 3, 2));
    }

    [Fact]
    public void HitTest_Arc_InsideAndOutsideSweep_AndOppositeSideOfChord()
    {
        // Semicírculo con el tirador en (50, 50): el arco queda por debajo de la cuerda.
        Assert.True(WallGeometry.HitTest(new PlanPoint(50, 50), A, B, 180, 3, 2));
        Assert.True(WallGeometry.HitTest(new PlanPoint(50, 54), A, B, 180, 3, 2));
        Assert.False(WallGeometry.HitTest(new PlanPoint(50, -50), A, B, 180, 3, 2)); // lado opuesto de la cuerda
        // Cuarto de círculo: la parte de la circunferencia fuera del barrido no impacta.
        var info = WallGeometry.Describe(A, B, 90);
        var outside = new PlanPoint(info.Center.X, info.Center.Y - info.Radius); // cima de la circunferencia completa
        Assert.False(WallGeometry.HitTest(outside, A, B, 90, 3, 2));
        Assert.True(WallGeometry.HitTest(info.Handle, A, B, 90, 3, 2));
        Assert.True(WallGeometry.HitTest(A, A, B, 90, 3, 2));
    }

    [Fact]
    public void ClosestPoint_OnArc_IsOnCircle_AndEndpointsOutsideSweep()
    {
        var info = WallGeometry.Describe(A, B, 90);
        var cp = WallGeometry.ClosestPoint(new PlanPoint(50, 200), A, B, 90);
        Assert.Equal(info.Radius, Dist(cp, info.Center), 6);
        Assert.True(Dist(cp, info.Handle) < 1e-6);
        Assert.Equal(B, WallGeometry.ClosestPoint(new PlanPoint(400, -300), A, B, 90));
    }

    [Fact]
    public void Bounds_OfSemicircle_IncludeArcExtremes_AndThickness()
    {
        var b = WallGeometry.Bounds(A, B, 180, 2);
        Assert.Equal(-2, b.X, 9);
        Assert.Equal(-2, b.Y, 9);
        Assert.Equal(104, b.Width, 9);
        Assert.Equal(54, b.Height, 9); // 0..50 más medio grosor por cada lado
        var up = WallGeometry.Bounds(A, B, -180, 0);
        Assert.Equal(-50, up.Y, 9);
        Assert.Equal(50, up.Height, 9);
    }

    [Fact]
    public void Snap_PrefersVertex_ThenWall_ThenGrid()
    {
        var wall = new WallSegment(new PlanPoint(0, 100), new PlanPoint(200, 100), 0);
        var q = new PlanPoint(52, 97);
        var vertex = new[] { new PlanPoint(50, 95) };

        var v = WallGeometry.Snap(q, vertex, new[] { wall }, 10, 20);
        Assert.Equal((WallSnapKind.Vertex, new PlanPoint(50, 95)), (v.Kind, v.Point));

        var w = WallGeometry.Snap(q, Array.Empty<PlanPoint>(), new[] { wall }, 10, 20);
        Assert.Equal(WallSnapKind.Wall, w.Kind);
        Assert.Equal(new PlanPoint(52, 100), w.Point);

        var g = WallGeometry.Snap(q, vertex, new[] { wall }, 1, 20);
        Assert.Equal((WallSnapKind.Grid, new PlanPoint(60, 100)), (g.Kind, g.Point));

        var none = WallGeometry.Snap(q, null, null, 1, 0);
        Assert.Equal((WallSnapKind.None, q), (none.Kind, none.Point));
    }

    [Fact]
    public void Units_CmToPx_PxToM()
    {
        Assert.Equal(7.5, WallGeometry.CmToPx(15, 50), 9);
        Assert.Equal(2, WallGeometry.PxToM(100, 50), 9);
    }

    [Fact]
    public void Validate_RejectsBadDrafts_AcceptsGoodOne()
    {
        var ok = new FloorPlanWallDraft(A, B);
        Assert.Null(WallGeometry.Validate(ok));
        Assert.NotNull(WallGeometry.Validate(null));
        Assert.NotNull(WallGeometry.Validate(ok with { P2 = A }));
        Assert.NotNull(WallGeometry.Validate(ok with { P1 = new PlanPoint(double.NaN, 0) }));
        Assert.NotNull(WallGeometry.Validate(ok with { SweepDeg = 181 }));
        Assert.NotNull(WallGeometry.Validate(ok with { ThicknessCm = 0 }));
        Assert.NotNull(WallGeometry.Validate(ok with { ThicknessCm = 201 }));
        Assert.NotNull(WallGeometry.Validate(ok with { HeightM = 0 }));
        Assert.NotNull(WallGeometry.Validate(ok with { Kind = (RackPulse.Contracts.Catalogs.WallKind)9 }));
        Assert.NotNull(WallGeometry.Validate(ok with { Label = new string('x', 129) }));
    }
}
