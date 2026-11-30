using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;

namespace RackPulse.Tests;

/// <summary>ORC-237 · Geometría pura del editor de plano: acople a cuadrícula, trazado octilineal, duplicado, redimensionado y giro.</summary>
public sealed class UxFloorPlanGeometryTests
{
    private const double Tol = 1e-9;

    private static IReadOnlyList<PlanPoint> Rect(double x, double y, double w, double h)
        => RoomGeometryHelper.RectToPolygon(new PlanRect(x, y, w, h));

    private static RoomDto Room(string name, IReadOnlyList<PlanPoint> outline, bool isDefault = false)
        => new(new RoomId(Guid.NewGuid()), new FloorId(Guid.NewGuid()), name, "Técnica", outline, RoomShapeKind.Polygon, isDefault);

    private static void AssertPoint(PlanPoint expected, PlanPoint actual, double tol = Tol)
    {
        Assert.Equal(expected.X, actual.X, tol);
        Assert.Equal(expected.Y, actual.Y, tol);
    }

    private static PlanRect Bounds(IReadOnlyList<PlanPoint> pts) => RoomGeometryHelper.ComputeBoundingBox(pts);

    // ───────────────────────── GridSnap ─────────────────────────

    [Theory]
    [InlineData(13, 27, 10, 10, 30)]
    [InlineData(-13, -27, 10, -10, -30)]
    [InlineData(-25, 25, 10, -30, 30)] // empates lejos de cero
    [InlineData(0.04, -0.04, 0.1, 0, 0)]
    [InlineData(1234.5, -987.6, 20, 1240, -980)]
    public void GridSnap_Snap_RoundsPositiveAndNegative(double x, double y, double step, double ex, double ey)
    {
        var p = GridSnap.Snap(new PlanPoint(x, y), step);
        AssertPoint(new PlanPoint(ex, ey), p);
        Assert.True(GridSnap.IsOnGrid(p, step));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void GridSnap_InvalidStep_ReturnsPointUnchanged(double step)
    {
        var p = new PlanPoint(13.37, -4.2);
        Assert.Equal(p, GridSnap.Snap(p, step));
        Assert.Equal(p, GridSnap.SnapDelta(p, step));
        Assert.False(GridSnap.IsOnGrid(p, step));
    }

    [Fact]
    public void GridSnap_NaNPoint_DoesNotThrow_AndIsReturned()
    {
        var p = GridSnap.Snap(new PlanPoint(double.NaN, 5), 10);
        Assert.True(double.IsNaN(p.X));
        Assert.Equal(5, p.Y);
        Assert.False(GridSnap.IsOnGrid(p, 10));
    }

    [Theory]
    [InlineData(20, 0.5, 2)]     // clamp inferior base/10
    [InlineData(20, 4, 4)]       // dentro del rango
    [InlineData(20, 100, 20)]    // clamp superior base
    [InlineData(20, double.NaN, 20)]
    [InlineData(20, 0, 20)]
    [InlineData(5, 1, 2)]        // escala < 8 px/m → base por defecto 20
    [InlineData(100, 500, 100)]
    public void GridSnap_SnapStep_ClampsToBaseOverTenAndBase(double pxPerMeter, double visible, double expected)
        => Assert.Equal(expected, GridSnap.SnapStep(pxPerMeter, visible), Tol);

    [Fact]
    public void GridSnap_SnapTranslation_IsRigid_AndPutsVertex0OnGrid()
    {
        var outline = new[] { new PlanPoint(10, 10), new PlanPoint(30, 10), new PlanPoint(30, 20) };
        var delta = GridSnap.SnapTranslation(outline, new PlanPoint(7, 13), 10);
        AssertPoint(new PlanPoint(10, 10), delta);
        var moved = RoomGeometryHelper.Translate(outline, delta.X, delta.Y);
        Assert.All(moved, p => Assert.True(GridSnap.IsOnGrid(p, 10)));

        // Vértice 0 fuera de cuadrícula: queda en cuadrícula y la forma se conserva.
        var off = new[] { new PlanPoint(3, 4), new PlanPoint(53, 4), new PlanPoint(53, 44) };
        var d2 = GridSnap.SnapTranslation(off, new PlanPoint(-21, 18), 10);
        var moved2 = RoomGeometryHelper.Translate(off, d2.X, d2.Y);
        Assert.True(GridSnap.IsOnGrid(moved2[0], 10));
        Assert.Equal(RoomGeometryHelper.Distance(off[0], off[2]), RoomGeometryHelper.Distance(moved2[0], moved2[2]), Tol);

        // Contorno vacío → SnapDelta.
        AssertPoint(new PlanPoint(10, -20), GridSnap.SnapTranslation(Array.Empty<PlanPoint>(), new PlanPoint(7, -16), 10));
    }

    [Fact]
    public void GridSnap_IsOnGrid_RespectsTolerance()
    {
        Assert.True(GridSnap.IsOnGrid(new PlanPoint(-40, 60), 20));
        Assert.True(GridSnap.IsOnGrid(new PlanPoint(40 + 1e-9, 60), 20));
        Assert.False(GridSnap.IsOnGrid(new PlanPoint(41, 60), 20));
        Assert.True(GridSnap.IsOnGrid(new PlanPoint(41, 60), 20, eps: 1.5));
    }

    // ───────────────────────── OctilinearPath ─────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(135)]
    [InlineData(180)]
    [InlineData(225)]
    [InlineData(270)]
    [InlineData(315)]
    public void Octilinear_Constrain_EightDirections_LandOnGridIntersections(double screenDeg)
    {
        var anchor = new PlanPoint(20, -30);
        const double step = 10;
        var rad = screenDeg * Math.PI / 180;
        // Pantalla: arriba = −Y. Pequeño ruido para que no sea exacto.
        var cursor = new PlanPoint(anchor.X + 57 * Math.Cos(rad) + 1.3, anchor.Y - 57 * Math.Sin(rad) - 0.7);

        var p = OctilinearPath.Constrain(anchor, cursor, step);

        Assert.Equal(screenDeg, OctilinearPath.ScreenAngleDeg(anchor, p), 6);
        Assert.True(GridSnap.IsOnGrid(p, step), $"{p} no está en cuadrícula");
        Assert.True(OctilinearPath.IsOctilinear(anchor, p));
        var dx = Math.Abs(p.X - anchor.X);
        var dy = Math.Abs(p.Y - anchor.Y);
        if (screenDeg % 90 == 0)
        {
            Assert.Equal(60, Math.Max(dx, dy), Tol);
            Assert.Equal(0, Math.Min(dx, dy), Tol);
        }
        else
        {
            Assert.Equal(dx, dy, Tol); // 45° exactos
            Assert.Equal(40, dx, Tol);
        }
    }

    [Fact]
    public void Octilinear_Constrain_WithoutStep_ProjectsOnNearestDirection()
    {
        var a = new PlanPoint(0, 0);
        var p = OctilinearPath.Constrain(a, new PlanPoint(33, -29), 0);
        Assert.Equal(31, p.X, Tol);
        Assert.Equal(-31, p.Y, Tol);
        var h = OctilinearPath.Constrain(a, new PlanPoint(47.3, 5), double.NaN);
        AssertPoint(new PlanPoint(47.3, 0), h);
        Assert.Equal(a, OctilinearPath.Constrain(a, a, 10));
    }

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(10, -10, 45)]
    [InlineData(0, -10, 90)]
    [InlineData(-10, -10, 135)]
    [InlineData(-10, 0, 180)]
    [InlineData(-10, 10, 225)]
    [InlineData(0, 10, 270)]
    [InlineData(10, 10, 315)]
    [InlineData(0, 0, 0)]
    public void Octilinear_ScreenAngleDeg_UsesScreenConvention(double dx, double dy, double expected)
        => Assert.Equal(expected, OctilinearPath.ScreenAngleDeg(new PlanPoint(5, 5), new PlanPoint(5 + dx, 5 + dy)), 9);

    [Fact]
    public void Octilinear_LengthMeters_UsesScale()
    {
        Assert.Equal(2.5, OctilinearPath.LengthMeters(new PlanPoint(0, 0), new PlanPoint(30, 40), 20), Tol);
        Assert.Equal(0, OctilinearPath.LengthMeters(new PlanPoint(0, 0), new PlanPoint(30, 40), 0));
        Assert.Equal(0, OctilinearPath.LengthMeters(new PlanPoint(0, 0), new PlanPoint(30, 40), double.NaN));
    }

    [Fact]
    public void Octilinear_IsOctilinear_DetectsAxesAndDiagonals()
    {
        var o = new PlanPoint(0, 0);
        Assert.True(OctilinearPath.IsOctilinear(o, new PlanPoint(100, 0)));
        Assert.True(OctilinearPath.IsOctilinear(o, new PlanPoint(0, -100)));
        Assert.True(OctilinearPath.IsOctilinear(o, new PlanPoint(-70, 70)));
        Assert.False(OctilinearPath.IsOctilinear(o, new PlanPoint(100, 60)));
        Assert.False(OctilinearPath.IsOctilinear(o, new PlanPoint(100, 99)));
    }

    [Fact]
    public void Octilinear_RemoveCollinear_DropsDuplicatesAndStraightVertices()
    {
        var pts = new[]
        {
            new PlanPoint(0, 0), new PlanPoint(0, 0), new PlanPoint(50, 0), new PlanPoint(100, 0),
            new PlanPoint(100, 100), new PlanPoint(50, 100), new PlanPoint(0, 100), new PlanPoint(0, 0),
        };
        var clean = OctilinearPath.RemoveCollinear(pts);
        Assert.Equal(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(100, 100), new PlanPoint(0, 100) }, clean);

        // Diagonal partida en dos.
        var diag = OctilinearPath.RemoveCollinear(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(50, 50), new PlanPoint(0, 100) });
        Assert.Equal(3, diag.Count);
    }

    [Fact]
    public void Octilinear_TryClose_DirectClosure()
    {
        var closed = OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(50, 0), new PlanPoint(100, 0), new PlanPoint(100, 100), new PlanPoint(0, 100) }, 10);
        Assert.NotNull(closed);
        Assert.Equal(4, closed!.Count);
        Assert.True(RoomGeometryHelper.IsSimplePolygon(closed));

        // Cierre diagonal directo.
        var tri = OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(100, 100) }, 10);
        Assert.NotNull(tri);
        Assert.Equal(3, tri!.Count);
    }

    [Fact]
    public void Octilinear_TryClose_ElbowOrthogonalThenDiagonal()
    {
        // last=(100,60), first=(0,0): el codo diagonal-primero cae sobre la arista inicial → se usa ortogonal-primero (60,60).
        var closed = OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(100, 60) }, 20);
        Assert.NotNull(closed);
        Assert.Equal(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(100, 60), new PlanPoint(60, 60) }, closed);
        AssertAllOctilinear(closed!);
    }

    [Fact]
    public void Octilinear_TryClose_ElbowDiagonalThenOrthogonal()
    {
        // last=(60,100), first=(0,0): diagonal hasta (0,40) y vertical hasta el inicio.
        var closed = OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(100, 100), new PlanPoint(60, 100) }, 20);
        Assert.NotNull(closed);
        Assert.Equal(5, closed!.Count);
        AssertPoint(new PlanPoint(0, 40), closed[^1]);
        AssertAllOctilinear(closed);
        Assert.All(closed, p => Assert.True(GridSnap.IsOnGrid(p, 20)));
    }

    [Fact]
    public void Octilinear_TryClose_ReturnsNull_WhenNoSimpleClosure()
    {
        Assert.Null(OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0) }, 10));
        Assert.Null(OctilinearPath.TryClose(Array.Empty<PlanPoint>(), 10));
        // Ida y vuelta sobre la misma recta: degenerado.
        Assert.Null(OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(100, 0), new PlanPoint(50, 0) }, 10));
        // Pajarita (contorno en «8»).
        Assert.Null(OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(100, 100), new PlanPoint(100, 0), new PlanPoint(0, 100) }, 10));
        // NaN.
        Assert.Null(OctilinearPath.TryClose(new[] { new PlanPoint(0, 0), new PlanPoint(double.NaN, 0), new PlanPoint(0, 100) }, 10));
    }

    private static void AssertAllOctilinear(IReadOnlyList<PlanPoint> polygon)
    {
        for (var i = 0; i < polygon.Count; i++)
            Assert.True(OctilinearPath.IsOctilinear(polygon[i], polygon[(i + 1) % polygon.Count]), $"Arista {i} no octilineal");
    }

    // ───────────────────────── RoomCloneNaming ─────────────────────────

    [Theory]
    [InlineData("Barra", new[] { "Barra" }, "Barra 2")]
    [InlineData("Barra 2", new[] { "Barra", "Barra 2" }, "Barra 3")]
    [InlineData("Barra", new[] { "Barra", "Barra 2", "barra 3" }, "Barra 4")]
    [InlineData("Barra", new string[0], "Barra")]
    [InlineData("  Barra   Norte ", new[] { "Barra Norte" }, "Barra Norte 2")]
    [InlineData("Salón", new[] { "salon" }, "Salón 2")]
    [InlineData("SALON", new[] { "Salón", "Salón 2" }, "SALON 3")]
    [InlineData("Planta 1", new[] { "Planta 1" }, "Planta 1 2")] // 1 no es sufijo de copia
    public void CloneNaming_NextName_Increments_IgnoringCaseAndAccents(string baseName, string[] existing, string expected)
        => Assert.Equal(expected, RoomCloneNaming.NextName(baseName, existing));

    [Theory]
    [InlineData("DEFAULT", new string[0], "Sala")]
    [InlineData("default", new[] { "DEFAULT" }, "Sala")]
    [InlineData("Défault", new[] { "Sala" }, "Sala 2")]
    [InlineData("DEFAULT 2", new[] { "DEFAULT" }, "Sala 2")]
    [InlineData("", new string[0], "Sala")]
    [InlineData("   ", new[] { "sala" }, "Sala 2")]
    public void CloneNaming_NeverReturnsDefault(string baseName, string[] existing, string expected)
    {
        var name = RoomCloneNaming.NextName(baseName, existing);
        Assert.Equal(expected, name);
        Assert.False(RoomCloneNaming.IsReserved(name));
    }

    // ───────────────────────── RoomClonePlanner ─────────────────────────

    [Fact]
    public void ClonePlanner_PlacesCopiesOnGrid_WithoutOverlap()
    {
        var source = Room("Barra", Rect(0, 0, 100, 60));
        var placement = RoomClonePlanner.PlaceCopies(new[] { source }, new[] { source }, 20, 20);

        Assert.True(placement.OverlapFree);
        AssertPoint(new PlanPoint(60, 60), placement.Offset); // k = 3: justo tocando el borde inferior
        var copy = Assert.Single(placement.Outlines);
        Assert.All(copy, p => Assert.True(GridSnap.IsOnGrid(p, 20)));
        Assert.Empty(RoomGeometryHelper.FindOverlaps(copy, new[] { source }));
        Assert.Equal(RoomGeometryHelper.Area(source.Outline), RoomGeometryHelper.Area(copy), Tol);
    }

    [Fact]
    public void ClonePlanner_GroupCopies_KeepRelativeLayout_AndSkipDefault()
    {
        var a = Room("A", Rect(0, 0, 40, 40));
        var b = Room("B", Rect(60, 0, 40, 40));
        var def = Room("DEFAULT", Array.Empty<PlanPoint>(), isDefault: true);
        var placement = RoomClonePlanner.PlaceCopies(new[] { a, def, b }, new[] { a, b, def }, 20, 20);

        Assert.True(placement.OverlapFree);
        Assert.Equal(2, placement.Outlines.Count);
        Assert.Equal(a.Outline[0].X + placement.Offset.X, placement.Outlines[0][0].X, Tol);
        Assert.Equal(b.Outline[0].X + placement.Offset.X, placement.Outlines[1][0].X, Tol);
        Assert.True(RoomClonePlanner.IsFree(placement.Outlines, new[] { a, b }));
    }

    [Fact]
    public void ClonePlanner_ReportsNoFreeSpace_WithFirstOffset()
    {
        var source = Room("Barra", Rect(0, 0, 100, 60));
        var hall = Room("Nave", Rect(-10000, -10000, 20000, 20000));
        var placement = RoomClonePlanner.PlaceCopies(new[] { source }, new[] { source, hall }, 20, 20);

        Assert.False(placement.OverlapFree);
        AssertPoint(new PlanPoint(20, 20), placement.Offset);
        Assert.Single(placement.Outlines);
    }

    [Theory]
    [InlineData(20, 20, 20)]
    [InlineData(20, 50, 60)]  // 2.5 pasos → 3 (lejos de cero)
    [InlineData(50, 20, 50)]  // mínimo un paso
    [InlineData(0, 30, 30)]   // sin cuadrícula: 1 m
    [InlineData(0, 0, 20)]    // sin escala: 20 px
    public void ClonePlanner_BaseOffset_IsAboutOneMeterSnapped(double step, double pxPerMeter, double expected)
        => Assert.Equal(expected, RoomClonePlanner.BaseOffset(step, pxPerMeter), Tol);

    // ───────────────────────── RoomResizeMath ─────────────────────────

    [Fact]
    public void Resize_ComputeFrame_AndHandlePositions_AxisAligned()
    {
        var frame = RoomResizeMath.ComputeFrame(Rect(0, 0, 100, 50));
        Assert.Equal(100, frame.Width, Tol);
        Assert.Equal(50, frame.Height, Tol);
        Assert.Equal(0, frame.AngleRad, Tol);
        AssertPoint(new PlanPoint(50, 0), RoomResizeMath.HandlePosition(frame, ResizeHandle.N));
        AssertPoint(new PlanPoint(100, 0), RoomResizeMath.HandlePosition(frame, ResizeHandle.NE));
        AssertPoint(new PlanPoint(100, 25), RoomResizeMath.HandlePosition(frame, ResizeHandle.E));
        AssertPoint(new PlanPoint(100, 50), RoomResizeMath.HandlePosition(frame, ResizeHandle.SE));
        AssertPoint(new PlanPoint(50, 50), RoomResizeMath.HandlePosition(frame, ResizeHandle.S));
        AssertPoint(new PlanPoint(0, 50), RoomResizeMath.HandlePosition(frame, ResizeHandle.SW));
        AssertPoint(new PlanPoint(0, 25), RoomResizeMath.HandlePosition(frame, ResizeHandle.W));
        AssertPoint(new PlanPoint(0, 0), RoomResizeMath.HandlePosition(frame, ResizeHandle.NW));
    }

    [Theory]
    [InlineData(ResizeHandle.N, 50, -20, 0, -20, 100, 50)]
    [InlineData(ResizeHandle.NE, 130, -20, 0, -20, 130, 50)]
    [InlineData(ResizeHandle.E, 130, 999, 0, 0, 130, 50)]
    [InlineData(ResizeHandle.SE, 130, 70, 0, 0, 130, 70)]
    [InlineData(ResizeHandle.S, -999, 70, 0, 0, 100, 70)]
    [InlineData(ResizeHandle.SW, -30, 70, -30, 0, 100, 70)]
    [InlineData(ResizeHandle.W, -30, 25, -30, 0, 100, 50)]
    [InlineData(ResizeHandle.NW, -30, -20, -30, -20, 100, 50)]
    public void Resize_EightHandles_KeepOppositeSideFixed(ResizeHandle handle, double cx, double cy, double minX, double minY, double maxX, double maxY)
    {
        var outline = Rect(0, 0, 100, 50);
        var frame = RoomResizeMath.ComputeFrame(outline);
        var resized = RoomResizeMath.Resize(outline, frame, handle, new PlanPoint(cx, cy), keepAspect: false, step: 0, minSidePx: 1);
        var box = Bounds(resized);
        Assert.Equal(minX, box.X, Tol);
        Assert.Equal(minY, box.Y, Tol);
        Assert.Equal(maxX, box.Right, Tol);
        Assert.Equal(maxY, box.Bottom, Tol);
        Assert.Equal(4, resized.Count);
        Assert.True(RoomGeometryHelper.IsAxisAlignedRectangle(resized));
    }

    [Fact]
    public void Resize_SnapsDraggedEdgeToGrid_AxisAligned()
    {
        var outline = Rect(0, 0, 100, 50);
        var frame = RoomResizeMath.ComputeFrame(outline);
        var resized = RoomResizeMath.Resize(outline, frame, ResizeHandle.SE, new PlanPoint(137, 71), false, 20, 1);
        var box = Bounds(resized);
        Assert.Equal(140, box.Right, Tol);
        Assert.Equal(80, box.Bottom, Tol);
        Assert.Equal(0, box.X, Tol);
        Assert.All(resized, p => Assert.True(GridSnap.IsOnGrid(p, 20)));
    }

    [Fact]
    public void Resize_RespectsMinimumSide()
    {
        var outline = Rect(0, 0, 100, 50);
        var frame = RoomResizeMath.ComputeFrame(outline);
        var e = Bounds(RoomResizeMath.Resize(outline, frame, ResizeHandle.E, new PlanPoint(-500, 25), false, 0, 10));
        Assert.Equal(0, e.X, Tol);
        Assert.Equal(10, e.Width, Tol);
        var n = Bounds(RoomResizeMath.Resize(outline, frame, ResizeHandle.N, new PlanPoint(50, 900), false, 20, 10));
        Assert.Equal(50, n.Bottom, Tol);
        Assert.Equal(10, n.Height, Tol);
    }

    [Fact]
    public void Resize_KeepAspect_OnCornerHandles()
    {
        var outline = Rect(0, 0, 100, 50);
        var frame = RoomResizeMath.ComputeFrame(outline);
        var se = Bounds(RoomResizeMath.Resize(outline, frame, ResizeHandle.SE, new PlanPoint(200, 60), true, 0, 1));
        Assert.Equal(new PlanRect(0, 0, 200, 100), se);

        // Esquina NW: la esquina SE queda fija.
        var nw = Bounds(RoomResizeMath.Resize(outline, frame, ResizeHandle.NW, new PlanPoint(50, 40), true, 0, 1));
        Assert.Equal(100, nw.Right, Tol);
        Assert.Equal(50, nw.Bottom, Tol);
        Assert.Equal(2, nw.Width / nw.Height, Tol);

        // Con lado mínimo: se respeta y se conserva la proporción.
        var tiny = Bounds(RoomResizeMath.Resize(outline, frame, ResizeHandle.SE, new PlanPoint(1, 1), true, 0, 10));
        Assert.Equal(new PlanRect(0, 0, 20, 10), tiny);

        // En asas laterales keepAspect no aplica.
        var e = Bounds(RoomResizeMath.Resize(outline, frame, ResizeHandle.E, new PlanPoint(200, 25), true, 0, 1));
        Assert.Equal(new PlanRect(0, 0, 200, 50), e);
    }

    [Fact]
    public void Resize_RotatedFrame30_SnapsInLocalAxes_AndKeepsAngle()
    {
        var pivot = new PlanPoint(0, 0);
        var outline = RoomRotationMath.RotatePolygon(Rect(0, 0, 100, 50), pivot, 30);
        var frame = RoomResizeMath.ComputeFrame(outline);
        Assert.Equal(30, frame.AngleRad * 180 / Math.PI, 9);
        Assert.Equal(100, frame.Width, 9);
        Assert.Equal(50, frame.Height, 9);

        var e = RoomResizeMath.HandlePosition(frame, ResizeHandle.E);
        var cursor = new PlanPoint(e.X + frame.AxisU.X * 37 + frame.AxisV.X * 3, e.Y + frame.AxisU.Y * 37 + frame.AxisV.Y * 3);
        var resized = RoomResizeMath.Resize(outline, frame, ResizeHandle.E, cursor, false, 20, 1);

        var after = RoomResizeMath.ComputeFrame(resized);
        Assert.Equal(140, after.Width, 9);   // 37 → 40 (múltiplo del paso en el eje local)
        Assert.Equal(50, after.Height, 9);
        Assert.Equal(frame.AngleRad, after.AngleRad, 9);
        AssertPoint(outline[0], resized[0], 1e-9); // el borde W queda fijo
        AssertPoint(outline[3], resized[3], 1e-9);
    }

    [Fact]
    public void Resize_ReversedPolygon_FrameInteriorOnPositiveV()
    {
        // Mismo rectángulo trazado en sentido contrario.
        var outline = new[] { new PlanPoint(0, 0), new PlanPoint(0, 50), new PlanPoint(100, 50), new PlanPoint(100, 0) };
        var frame = RoomResizeMath.ComputeFrame(outline);
        Assert.Equal(50, frame.Width, Tol);
        Assert.Equal(100, frame.Height, Tol);
        var resized = RoomResizeMath.Resize(outline, frame, ResizeHandle.S, RoomResizeMath.HandlePosition(frame, ResizeHandle.S) with { X = 160 }, false, 0, 1);
        var box = Bounds(resized);
        Assert.Equal(new PlanRect(0, 0, 160, 50), box);
    }

    // ───────────────────────── RoomRotationMath.FrontAnchor ─────────────────────────

    private static void AssertOutward(FrontAnchorResult anchor, IReadOnlyList<PlanPoint> polygon)
    {
        Assert.Equal(1, Math.Sqrt(anchor.OutwardUnit.X * anchor.OutwardUnit.X + anchor.OutwardUnit.Y * anchor.OutwardUnit.Y), 9);
        var c = RoomRotationMath.Centroid(polygon);
        var dot = (anchor.EdgeMid.X - c.X) * anchor.OutwardUnit.X + (anchor.EdgeMid.Y - c.Y) * anchor.OutwardUnit.Y;
        Assert.True(dot > 0, "El asa debe apuntar hacia fuera de la sala.");
        Assert.True(RoomGeometryHelper.IsOnBoundary(polygon, anchor.EdgeMid) || polygon.Count == 0);
    }

    [Fact]
    public void FrontAnchor_SingleRoom_ZeroDegrees()
    {
        var room = Room("A", Rect(0, 0, 100, 50));
        var a = RoomRotationMath.FrontAnchor(new[] { room });
        AssertPoint(new PlanPoint(50, 0), a.EdgeMid);
        AssertPoint(new PlanPoint(0, -1), a.OutwardUnit);
        Assert.Equal(0, a.FrameAngleDeg, 9);
        AssertOutward(a, room.Outline);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(-90)]
    [InlineData(135)]
    public void FrontAnchor_SingleRoom_RotatesWithTheRoom(double deg)
    {
        var rect = Rect(0, 0, 100, 50);
        var center = new PlanPoint(50, 25);
        var room = Room("A", RoomRotationMath.RotatePolygon(rect, center, deg));
        var a = RoomRotationMath.FrontAnchor(new[] { room });

        AssertPoint(RoomRotationMath.RotatePoint(new PlanPoint(50, 0), center, deg), a.EdgeMid, 1e-9);
        AssertPoint(RoomRotationMath.RotatePoint(new PlanPoint(0, -1), new PlanPoint(0, 0), deg), a.OutwardUnit, 1e-9);
        Assert.Equal(RoomRotationMath.NormalizeSigned(deg), a.FrameAngleDeg, 9);
        AssertOutward(a, room.Outline);
    }

    [Fact]
    public void FrontAnchor_ReversedPolygon_StillPointsOutward()
    {
        var outline = new[] { new PlanPoint(0, 0), new PlanPoint(0, 50), new PlanPoint(100, 50), new PlanPoint(100, 0) };
        var a = RoomRotationMath.FrontAnchor(new[] { Room("A", outline) });
        AssertPoint(new PlanPoint(0, 25), a.EdgeMid);   // frente = lado de la arista 0
        AssertPoint(new PlanPoint(-1, 0), a.OutwardUnit);
        AssertOutward(a, outline);

        // Rectángulo estándar en sentido antihorario de pantalla y girado 30°.
        var ccw = RoomRotationMath.RotatePolygon(new[] { new PlanPoint(0, 50), new PlanPoint(100, 50), new PlanPoint(100, 0), new PlanPoint(0, 0) }, new PlanPoint(50, 25), 30);
        var b = RoomRotationMath.FrontAnchor(new[] { Room("B", ccw) });
        AssertOutward(b, ccw);
        AssertPoint(RoomRotationMath.RotatePoint(new PlanPoint(50, 50), new PlanPoint(50, 25), 30), b.EdgeMid, 1e-9);
    }

    [Fact]
    public void FrontAnchor_HomogeneousGroup_UsesCommonFrame()
    {
        var pivot = new PlanPoint(150, 40);
        var a = Room("A", RoomRotationMath.RotatePolygon(Rect(0, 0, 100, 50), pivot, 30));
        var b = Room("B", RoomRotationMath.RotatePolygon(Rect(200, 0, 100, 80), pivot, 30));
        var anchor = RoomRotationMath.FrontAnchor(new[] { a, b });

        AssertPoint(RoomRotationMath.RotatePoint(new PlanPoint(150, 0), pivot, 30), anchor.EdgeMid, 1e-9);
        AssertPoint(RoomRotationMath.RotatePoint(new PlanPoint(0, -1), new PlanPoint(0, 0), 30), anchor.OutwardUnit, 1e-9);
        Assert.Equal(30, anchor.FrameAngleDeg, 9);
        var c = RoomRotationMath.GroupPivot(new[] { a, b });
        Assert.True((anchor.EdgeMid.X - c.X) * anchor.OutwardUnit.X + (anchor.EdgeMid.Y - c.Y) * anchor.OutwardUnit.Y > 0);
    }

    [Fact]
    public void FrontAnchor_HomogeneousGroup_QuarterTurnsCountAsSameFrame()
    {
        // B tiene su arista 0 a 90° (vertical) pero comparte la retícula de A.
        var a = Room("A", Rect(0, 0, 100, 50));
        var b = Room("B", new[] { new PlanPoint(300, 0), new PlanPoint(300, 80), new PlanPoint(200, 80), new PlanPoint(200, 0) });
        var anchor = RoomRotationMath.FrontAnchor(new[] { a, b });
        AssertPoint(new PlanPoint(150, 0), anchor.EdgeMid);
        AssertPoint(new PlanPoint(0, -1), anchor.OutwardUnit);
    }

    [Fact]
    public void FrontAnchor_MixedGroup_FallsBackToAabbTopCenter()
    {
        var a = Room("A", Rect(0, 0, 100, 50));
        var b = Room("B", RoomRotationMath.RotatePolygon(Rect(200, 0, 100, 80), new PlanPoint(250, 40), 30));
        var def = Room("DEFAULT", Array.Empty<PlanPoint>(), isDefault: true);
        var anchor = RoomRotationMath.FrontAnchor(new[] { a, b, def });
        var box = RoomRotationMath.GroupBounds(new[] { a, b });
        AssertPoint(new PlanPoint(box.X + box.Width / 2, box.Y), anchor.EdgeMid);
        AssertPoint(new PlanPoint(0, -1), anchor.OutwardUnit);
        Assert.Equal(0, anchor.FrameAngleDeg);
    }

    [Fact]
    public void FrontAnchor_NoRotatableRooms_ReturnsDefault()
    {
        var anchor = RoomRotationMath.FrontAnchor(new[] { Room("DEFAULT", Array.Empty<PlanPoint>(), isDefault: true) });
        AssertPoint(new PlanPoint(0, -1), anchor.OutwardUnit);
        Assert.Equal(0, anchor.FrameAngleDeg);
    }

    // ───────────────────────── RoomRotationMath.WheelStep ─────────────────────────

    [Theory]
    [InlineData(120, false, false, 0, 5)]
    [InlineData(-120, false, false, 0, -5)]
    [InlineData(1, false, true, 10, 25)]
    [InlineData(-1, false, true, 10, -5)]
    [InlineData(120, true, false, 10, 11)]
    [InlineData(-120, true, false, 10, 9)]
    [InlineData(120, true, true, 10, 11)]   // Ctrl prevalece
    [InlineData(120, false, false, 178, -177)]
    [InlineData(-120, false, false, -178, 177)]
    [InlineData(120, false, true, 170, -175)]
    [InlineData(120, false, false, 175, 180)]
    [InlineData(0, false, false, 33, 33)]
    [InlineData(0, true, true, -12.5, -12.5)]
    public void WheelStep_StepsAndWraps(int delta, bool ctrl, bool shift, double current, double expected)
        => Assert.Equal(expected, RoomRotationMath.WheelStep(delta, ctrl, shift, current), 9);
}
