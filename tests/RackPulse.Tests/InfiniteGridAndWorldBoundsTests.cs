using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;

namespace RackPulse.Tests;

/// <summary>
/// ORC-233 · lienzo infinito: rejilla adaptativa (<see cref="InfiniteGridMath"/>), límites de mundo del contenido
/// (<see cref="PlanWorldBounds"/>), validación de coordenadas (<see cref="PlanCoordinates"/>) y comportamiento de
/// <see cref="InfiniteCanvasMath"/> con rectángulos totalmente negativos.
/// </summary>
public sealed class InfiniteGridAndWorldBoundsTests
{
    private const double Tol = 1e-6;

    private static void AssertClose(double expected, double actual, double tol = Tol)
        => Assert.True(Math.Abs(expected - actual) <= tol, $"Esperado {expected}, obtenido {actual}");

    /// <summary>Afirma que <paramref name="origin"/> − <paramref name="offset"/> es múltiplo entero de <paramref name="step"/>.</summary>
    private static void AssertAligned(double origin, double offset, double step)
    {
        double k = (origin - offset) / step;
        Assert.True(Math.Abs(k - Math.Round(k)) < 1e-6, $"origen {origin} no alineado con offset {offset} y paso {step} (k={k})");
    }

    private static void AssertInStep(double offset, double step)
        => Assert.True(offset >= 0 && offset < step, $"offset {offset} fuera de [0, {step})");

    // ================================================================ InfiniteGridMath

    [Theory]
    [InlineData(0.05)]
    [InlineData(0.25)]
    [InlineData(1.0)]
    [InlineData(4.0)]
    [InlineData(8.0)]
    public void Grid_MinorStepScreen_IsReadable_AndMajorIsMultiple(double zoom)
    {
        var spec = InfiniteGridMath.Compute(new CanvasViewport(zoom, 0, 0), 20);

        Assert.InRange(spec.Level, InfiniteGridMath.MinLevel, InfiniteGridMath.MaxLevel);
        Assert.True(spec.MinorStepScreen >= InfiniteGridMath.DefaultMinMinorScreenPx - Tol, $"paso menor {spec.MinorStepScreen} < 8 px");
        // ceil ⇒ el paso es el menor que cumple el mínimo: menos de un factor majorEvery por encima.
        Assert.True(spec.MinorStepScreen < InfiniteGridMath.DefaultMinMinorScreenPx * InfiniteGridMath.DefaultMajorEvery + Tol);
        AssertClose(spec.MinorStepWorld * InfiniteGridMath.DefaultMajorEvery, spec.MajorStepWorld);
        AssertClose(spec.MinorStepWorld * zoom, spec.MinorStepScreen);
        AssertClose(spec.MajorStepWorld * zoom, spec.MajorStepScreen);
        AssertClose(20 * Math.Pow(InfiniteGridMath.DefaultMajorEvery, spec.Level), spec.MinorStepWorld);
        Assert.InRange(spec.MinorOpacityFactor, 0, 1);
    }

    [Theory]
    [InlineData(0.05, 37.3, 91.1)]
    [InlineData(0.25, -1234.5, -77.25)]
    [InlineData(1.0, -13, 7)]
    [InlineData(4.0, 99999.9, -99999.9)]
    [InlineData(8.0, -0.001, 0.001)]
    public void Grid_Offsets_AreInRange_AndAlignedWithWorldOrigin(double zoom, double panX, double panY)
    {
        var vp = new CanvasViewport(zoom, panX, panY);
        var spec = InfiniteGridMath.Compute(vp, 20);

        AssertInStep(spec.MinorOffsetX, spec.MinorStepScreen);
        AssertInStep(spec.MinorOffsetY, spec.MinorStepScreen);
        AssertInStep(spec.MajorOffsetX, spec.MajorStepScreen);
        AssertInStep(spec.MajorOffsetY, spec.MajorStepScreen);

        // El origen de mundo (0,0) en pantalla debe caer exactamente sobre una línea menor y una mayor.
        var origin = InfiniteCanvasMath.WorldToScreen(vp, 0, 0);
        AssertClose(panX, origin.X);
        AssertClose(panY, origin.Y);
        AssertAligned(origin.X, spec.MinorOffsetX, spec.MinorStepScreen);
        AssertAligned(origin.Y, spec.MinorOffsetY, spec.MinorStepScreen);
        AssertAligned(origin.X, spec.MajorOffsetX, spec.MajorStepScreen);
        AssertAligned(origin.Y, spec.MajorOffsetY, spec.MajorStepScreen);

        // Cualquier múltiplo del paso mayor en mundo cae también sobre una línea mayor.
        var far = InfiniteCanvasMath.WorldToScreen(vp, -7 * spec.MajorStepWorld, 3 * spec.MajorStepWorld);
        AssertAligned(far.X, spec.MajorOffsetX, spec.MajorStepScreen);
        AssertAligned(far.Y, spec.MajorOffsetY, spec.MajorStepScreen);
    }

    [Fact]
    public void Grid_ZeroPan_HasZeroOffsets()
    {
        var spec = InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), 20);
        Assert.Equal(0, spec.Level);
        AssertClose(20, spec.MinorStepWorld);
        AssertClose(100, spec.MajorStepWorld);
        Assert.Equal(0, spec.MinorOffsetX);
        Assert.Equal(0, spec.MinorOffsetY);
        Assert.Equal(0, spec.MajorOffsetX);
        Assert.Equal(0, spec.MajorOffsetY);
        AssertClose(1, spec.MinorOpacityFactor);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(1.0)]
    [InlineData(8.0)]
    public void Grid_PanByOneStep_KeepsLevelAndOffsets(double zoom)
    {
        var baseSpec = InfiniteGridMath.Compute(new CanvasViewport(zoom, 123.4, -56.7), 20);
        foreach (var sign in new[] { -1.0, 1.0 })
        {
            var moved = InfiniteGridMath.Compute(new CanvasViewport(zoom, 123.4 + sign * baseSpec.MajorStepScreen, -56.7 + sign * baseSpec.MinorStepScreen * 5), 20);
            Assert.Equal(baseSpec.Level, moved.Level);
            AssertClose(baseSpec.MinorStepScreen, moved.MinorStepScreen);
            AssertClose(baseSpec.MinorOffsetX, moved.MinorOffsetX);
            AssertClose(baseSpec.MajorOffsetX, moved.MajorOffsetX);
            AssertClose(baseSpec.MinorOffsetY, moved.MinorOffsetY);
            AssertClose(baseSpec.MajorOffsetY, moved.MajorOffsetY);
        }
    }

    [Fact]
    public void Grid_InvalidInputs_FallBackToDefaults_WithoutThrowing()
    {
        var reference = InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), InfiniteGridMath.DefaultBaseStepWorld);

        foreach (var badStep in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0, -20 })
        {
            var spec = InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), badStep);
            Assert.Equal(reference, spec);
        }
        foreach (var badZoom in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0, -2 })
        {
            var spec = InfiniteGridMath.Compute(new CanvasViewport(badZoom, double.NaN, double.PositiveInfinity), 20);
            Assert.Equal(reference, spec);
        }
        Assert.Equal(reference, InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), 20, majorEvery: 1));
        Assert.Equal(reference, InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), 20, majorEvery: -3));
        Assert.Equal(reference, InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), 20, minMinorScreenPx: double.NaN));
        Assert.Equal(reference, InfiniteGridMath.Compute(new CanvasViewport(1, 0, 0), 20, minMinorScreenPx: -1));
        Assert.Equal(reference, InfiniteGridMath.Compute(default, double.NaN, 0, double.NegativeInfinity));
    }

    [Fact]
    public void Grid_ExtremeZooms_ClampToLevelRange()
    {
        var tiny = InfiniteGridMath.Compute(new CanvasViewport(1e-12, 0, 0), 20);
        Assert.Equal(InfiniteGridMath.MaxLevel, tiny.Level);
        Assert.True(double.IsFinite(tiny.MinorStepScreen) && tiny.MinorStepScreen > 0);

        var huge = InfiniteGridMath.Compute(new CanvasViewport(1e12, 0, 0), 20);
        Assert.Equal(InfiniteGridMath.MinLevel, huge.Level);
        AssertClose(20.0 / 25, huge.MinorStepWorld);
        AssertClose(1, huge.MinorOpacityFactor);
    }

    [Fact]
    public void Grid_MinorOpacity_FadesNearMinimum()
    {
        // base 20 · zoom 0.4 = 8 px exactos → opacidad 0; zoom 0.8 = 16 px → 1.
        Assert.Equal(0, InfiniteGridMath.Compute(new CanvasViewport(0.4, 0, 0), 20).MinorOpacityFactor, 9);
        Assert.Equal(1, InfiniteGridMath.Compute(new CanvasViewport(0.8, 0, 0), 20).MinorOpacityFactor, 9);
        Assert.Equal(0.5, InfiniteGridMath.Compute(new CanvasViewport(0.6, 0, 0), 20).MinorOpacityFactor, 9);
    }

    [Theory]
    [InlineData(40, 40)]
    [InlineData(8, 8)]
    [InlineData(7.9, InfiniteGridMath.DefaultBaseStepWorld)]
    [InlineData(0, InfiniteGridMath.DefaultBaseStepWorld)]
    [InlineData(double.NaN, InfiniteGridMath.DefaultBaseStepWorld)]
    [InlineData(double.PositiveInfinity, InfiniteGridMath.DefaultBaseStepWorld)]
    public void Grid_BaseStepFor_UsesMetersWhenReadable(double pxPerMeter, double expected)
        => Assert.Equal(expected, InfiniteGridMath.BaseStepFor(pxPerMeter));

    [Theory]
    [InlineData(7, 5, 2)]
    [InlineData(-7, 5, 3)]
    [InlineData(-5, 5, 0)]
    [InlineData(0, 5, 0)]
    [InlineData(-0.5, 0.25, 0)]
    [InlineData(-1e-20, 5, 0)]
    [InlineData(3, 0, 0)]
    [InlineData(3, -2, 0)]
    [InlineData(double.NaN, 5, 0)]
    [InlineData(3, double.PositiveInfinity, 0)]
    public void Grid_PositiveMod_IsInRange(double value, double modulus, double expected)
    {
        var r = InfiniteGridMath.PositiveMod(value, modulus);
        Assert.Equal(expected, r, 9);
        if (modulus > 0 && double.IsFinite(modulus)) AssertInStep(r, modulus);
    }

    // ================================================================ PlanCoordinates

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(-120, -80, true)]
    [InlineData(1e7, -1e7, true)]
    [InlineData(2e7, 0, false)]
    [InlineData(0, -2e7, false)]
    [InlineData(double.NaN, 0, false)]
    [InlineData(0, double.PositiveInfinity, false)]
    public void PlanCoordinates_IsValid(double x, double y, bool expected)
        => Assert.Equal(expected, PlanCoordinates.IsValid(new PlanPoint(x, y)));

    [Fact]
    public void PlanCoordinates_AreValid_AndSanitize()
    {
        Assert.True(PlanCoordinates.AreValid(Array.Empty<PlanPoint>()));
        Assert.True(PlanCoordinates.AreValid(new[] { new PlanPoint(-5, -5), new PlanPoint(5000, 3) }));
        Assert.False(PlanCoordinates.AreValid(new[] { new PlanPoint(-5, -5), new PlanPoint(double.NaN, 3) }));
        Assert.False(PlanCoordinates.AreValid(null!));

        Assert.Equal(new PlanPoint(0, 0), PlanCoordinates.Sanitize(new PlanPoint(double.NaN, double.NegativeInfinity)));
        Assert.Equal(new PlanPoint(PlanCoordinates.MaxAbs, -PlanCoordinates.MaxAbs), PlanCoordinates.Sanitize(new PlanPoint(3e7, -3e7)));
        Assert.Equal(new PlanPoint(-12.5, 7), PlanCoordinates.Sanitize(new PlanPoint(-12.5, 7)));
    }

    // ================================================================ PlanWorldBounds

    private static readonly FloorId Floor = new(Guid.NewGuid());

    private static FloorPlanDto Plan(
        IReadOnlyList<RoomDto>? rooms = null,
        IReadOnlyList<RackPlacementDto>? racks = null,
        IReadOnlyList<OutletPlacementDto>? outlets = null,
        IReadOnlyList<CableRunDto>? cables = null,
        FloorPlanImageDto? image = null,
        double width = 800,
        double height = 600)
        => new(Floor, "Sede", "P0", width, height, 20,
            rooms ?? Array.Empty<RoomDto>(),
            racks ?? Array.Empty<RackPlacementDto>(),
            outlets ?? Array.Empty<OutletPlacementDto>(),
            cables ?? Array.Empty<CableRunDto>(),
            image);

    private static RoomDto Room(IReadOnlyList<PlanPoint> outline, bool isDefault = false)
        => new(new RoomId(Guid.NewGuid()), Floor, isDefault ? "DEFAULT" : "Sala", "Oficinas", outline, IsDefault: isDefault);

    private static RackPlacementDto Rack(double x, double y, double rotation, double w = 44, double d = 56)
        => new(new RackId(Guid.NewGuid()), "R", new PlanPoint(x, y), rotation, w, d);

    private static OutletPlacementDto Outlet(double x, double y)
        => new(new OutletId(Guid.NewGuid()), "RJ", new PlanPoint(x, y), null);

    private static CableRunDto Cable(params PlanPoint[] vertices)
        => new(new CableRunId(Guid.NewGuid()), null, null, vertices, CableBendOrder.HorizontalFirst, "CAB");

    private static void AssertRect(CanvasRect expected, CanvasRect actual)
    {
        AssertClose(expected.X, actual.X);
        AssertClose(expected.Y, actual.Y);
        AssertClose(expected.Width, actual.Width);
        AssertClose(expected.Height, actual.Height);
        Assert.True(actual.IsValid);
    }

    private static FloorPlanDto MixedPlan(FloorPlanImageDto? image)
        => Plan(
            rooms: new[]
            {
                Room(P1TestHelpers.Rect(-300, -200, 100, 100)),
                Room(P1TestHelpers.Rect(-99999, -99999, 10, 10), isDefault: true), // DEFAULT: se ignora
            },
            racks: new[] { Rack(100, 100, 90) },
            outlets: new[] { Outlet(5000, -40) },
            cables: new[] { Cable(new PlanPoint(-400, 50), new PlanPoint(-400, -500), new PlanPoint(10, -500)) },
            image: image);

    [Fact]
    public void WorldBounds_MixedNegativeContent_WithoutImage_CoversEverything()
    {
        var b = PlanWorldBounds.Compute(MixedPlan(null));
        // minX = cable −400, minY = cable −500, maxX = roseta 5000 + 12, maxY = rack girado 100 + 22.
        AssertRect(new CanvasRect(-400, -500, 5412, 622), b);
    }

    [Fact]
    public void WorldBounds_WithPlanImage_IncludesImageFrame()
    {
        var b = PlanWorldBounds.Compute(MixedPlan(new FloorPlanImageDto("plan.png")));
        AssertRect(new CanvasRect(-400, -500, 5412, 1100), b); // la imagen llega hasta y = 600
    }

    [Fact]
    public void WorldBounds_ExtraPoints_ArePaddedAndIncluded()
    {
        var b = PlanWorldBounds.Compute(MixedPlan(null), new[] { new PlanPoint(-1000, 2000) });
        AssertRect(new CanvasRect(-1012, -500, 6024, 2512), b);

        var custom = PlanWorldBounds.Compute(null, new[] { new PlanPoint(-50, -50), new PlanPoint(50, 50) }, markerPaddingPx: 0);
        AssertRect(new CanvasRect(-50, -50, 100, 100), custom);
    }

    [Theory]
    [InlineData(0, 22, 28)]
    [InlineData(90, 28, 22)]
    [InlineData(180, 22, 28)]
    [InlineData(-90, 28, 22)]
    [InlineData(270, 28, 22)]
    public void WorldBounds_RackFootprint_FollowsRotation(double rotation, double halfW, double halfH)
    {
        var b = PlanWorldBounds.Compute(Plan(racks: new[] { Rack(-500, -300, rotation) }));
        AssertRect(new CanvasRect(-500 - halfW, -300 - halfH, 2 * halfW, 2 * halfH), b);
    }

    [Fact]
    public void WorldBounds_EmptyPlan_FallsBackToPlanSize_OrDefault()
    {
        AssertRect(new CanvasRect(0, 0, 800, 600), PlanWorldBounds.Compute(Plan()));
        AssertRect(new CanvasRect(0, 0, 1000, 1000), PlanWorldBounds.Compute(Plan(width: 0, height: 0)));
        AssertRect(new CanvasRect(0, 0, 1000, 1000), PlanWorldBounds.Compute(Plan(width: double.NaN, height: 600)));
        AssertRect(new CanvasRect(0, 0, 1000, 1000), PlanWorldBounds.Compute(null));
        // Solo la sala DEFAULT (sin geometría útil) cuenta como plano vacío.
        AssertRect(new CanvasRect(0, 0, 800, 600), PlanWorldBounds.Compute(Plan(rooms: new[] { Room(P1TestHelpers.Rect(-5, -5, 1, 1), isDefault: true) })));
    }

    [Fact]
    public void WorldBounds_ImageOnly_IsImageFrame()
        => AssertRect(new CanvasRect(0, 0, 800, 600), PlanWorldBounds.Compute(Plan(image: new FloorPlanImageDto("p.png"))));

    [Fact]
    public void WorldBounds_UnionAndFromPoints()
    {
        var a = new CanvasRect(-100, -50, 50, 25);
        var c = new CanvasRect(10, 20, 30, 40);
        AssertRect(new CanvasRect(-100, -50, 140, 110), PlanWorldBounds.Union(a, c));
        Assert.Equal(a, PlanWorldBounds.Union(a, default));
        Assert.Equal(c, PlanWorldBounds.Union(new CanvasRect(double.NaN, 0, 1, 1), c));
        Assert.False(PlanWorldBounds.Union(default, default).IsValid);

        AssertRect(new CanvasRect(-15, -25, 40, 40), PlanWorldBounds.FromPoints(new[] { new PlanPoint(-10, -20), new PlanPoint(20, 10) }, 5));
        Assert.False(PlanWorldBounds.FromPoints(Array.Empty<PlanPoint>()).IsValid);
        Assert.True(PlanWorldBounds.FromPoints(new[] { new PlanPoint(-3, -3) }).IsValid);
        Assert.False(PlanWorldBounds.FromPoints(new[] { new PlanPoint(double.NaN, 0) }).IsValid);
    }

    // ================================================================ InfiniteCanvasMath con coordenadas negativas

    [Fact]
    public void CanvasRect_Negative_IsValid()
    {
        Assert.True(new CanvasRect(-1200, -800, 600, 400).IsValid);
        Assert.False(new CanvasRect(-1200, -800, 0, 400).IsValid);
    }

    [Theory]
    [InlineData(1.0, 0, 0, -1200, -800)]
    [InlineData(0.37, -250.5, 913, -1e6, 3e5)]
    [InlineData(3.5, 1e4, -1e4, -0.001, -999999)]
    public void WorldScreen_Roundtrip_WithNegativeCoordinates(double zoom, double panX, double panY, double wx, double wy)
    {
        var vp = new CanvasViewport(zoom, panX, panY);
        var s = InfiniteCanvasMath.WorldToScreen(vp, wx, wy);
        var w = InfiniteCanvasMath.ScreenToWorld(vp, s.X, s.Y);
        AssertClose(wx, w.X, Math.Max(Tol, Math.Abs(wx) * 1e-12));
        AssertClose(wy, w.Y, Math.Max(Tol, Math.Abs(wy) * 1e-12));
    }

    [Fact]
    public void FitToBounds_FullyNegativeRect_IsVisibleAndCentered()
    {
        var bounds = new CanvasRect(-1200, -800, 600, 400);
        const double vw = 1000, vh = 800, pad = 24;
        var vp = InfiniteCanvasMath.FitToBounds(bounds, vw, vh, pad);

        AssertClose(Math.Min((vw - 2 * pad) / 600, (vh - 2 * pad) / 400), vp.Zoom);
        var tl = InfiniteCanvasMath.WorldToScreen(vp, bounds.X, bounds.Y);
        var br = InfiniteCanvasMath.WorldToScreen(vp, bounds.X + bounds.Width, bounds.Y + bounds.Height);
        Assert.InRange(tl.X, pad - Tol, vw - pad + Tol);
        Assert.InRange(tl.Y, pad - Tol, vh - pad + Tol);
        Assert.InRange(br.X, pad - Tol, vw - pad + Tol);
        Assert.InRange(br.Y, pad - Tol, vh - pad + Tol);

        var center = InfiniteCanvasMath.WorldToScreen(vp, -900, -600);
        AssertClose(vw / 2, center.X);
        AssertClose(vh / 2, center.Y);
    }

    [Fact]
    public void FitToBounds_WorldBoundsOfNegativePlan_ShowsAllContent()
    {
        var bounds = PlanWorldBounds.Compute(MixedPlan(null));
        var vp = InfiniteCanvasMath.FitToBounds(bounds, 1280, 720, 24, minZoom: 0.01, maxZoom: 8);
        foreach (var (x, y) in new[] { (-400.0, -500.0), (5012.0, 122.0), (-300.0, -200.0) })
        {
            var s = InfiniteCanvasMath.WorldToScreen(vp, x, y);
            Assert.InRange(s.X, -Tol, 1280 + Tol);
            Assert.InRange(s.Y, -Tol, 720 + Tol);
        }
    }
}
