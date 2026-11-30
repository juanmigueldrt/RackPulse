using RackPulse.Core.Canvas;

namespace RackPulse.Tests;

/// <summary>Pruebas de la matemática pura del canvas infinito (ORC-230B).</summary>
public sealed class InfiniteCanvasMathTests
{
    private const double Tol = 1e-9;

    private static void AssertClose(double expected, double actual, double tol = Tol)
        => Assert.True(Math.Abs(expected - actual) <= tol, $"Esperado {expected}, obtenido {actual}");

    private static void AssertFinite(CanvasViewport v)
    {
        Assert.True(double.IsFinite(v.Zoom) && v.Zoom > 0, $"Zoom no válido: {v.Zoom}");
        Assert.True(double.IsFinite(v.PanX), $"PanX no finito: {v.PanX}");
        Assert.True(double.IsFinite(v.PanY), $"PanY no finito: {v.PanY}");
    }

    // ------------------------------------------------------------ ClampZoom

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.1, 0.25)]
    [InlineData(10.0, 4.0)]
    [InlineData(0.25, 0.25)]
    [InlineData(4.0, 4.0)]
    [InlineData(0.0, 0.25)]
    [InlineData(-3.0, 0.25)]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 4.0)]
    [InlineData(double.NegativeInfinity, 0.25)]
    public void ClampZoom_AcotaAlRangoPorDefecto(double zoom, double expected)
        => Assert.Equal(expected, InfiniteCanvasMath.ClampZoom(zoom));

    [Fact]
    public void ClampZoom_LimitesInvalidosOInvertidosSonSeguros()
    {
        Assert.Equal(4.0, InfiniteCanvasMath.ClampZoom(100, double.NaN, double.PositiveInfinity));
        Assert.Equal(0.25, InfiniteCanvasMath.ClampZoom(0.01, -1, 0));
        // Invertidos: [3, 0.5] se trata como [0.5, 3].
        Assert.Equal(3.0, InfiniteCanvasMath.ClampZoom(10, 3, 0.5));
        Assert.Equal(0.5, InfiniteCanvasMath.ClampZoom(0.1, 3, 0.5));
    }

    // ------------------------------------------------------------ ScreenToWorld / WorldToScreen

    [Theory]
    [InlineData(1.0, 0, 0, 10, 20)]
    [InlineData(2.0, 100, -50, 333.3, -12.5)]
    [InlineData(0.37, -812.5, 44.1, 1e4, 7)]
    [InlineData(3.9, 0.5, 0.25, -400, -900)]
    public void ScreenWorld_RoundTrip(double zoom, double panX, double panY, double sx, double sy)
    {
        var v = new CanvasViewport(zoom, panX, panY);
        var world = InfiniteCanvasMath.ScreenToWorld(v, sx, sy);
        var back = InfiniteCanvasMath.WorldToScreen(v, world.X, world.Y);
        AssertClose(sx, back.X, 1e-7);
        AssertClose(sy, back.Y, 1e-7);
    }

    [Fact]
    public void WorldToScreen_SigueLaConvencion()
    {
        var p = InfiniteCanvasMath.WorldToScreen(new CanvasViewport(2, 10, -5), 3, 4);
        Assert.Equal(new CanvasPoint(16, 3), p);
    }

    [Fact]
    public void ScreenToWorld_ZoomInvalidoUsaIdentidad()
    {
        var p = InfiniteCanvasMath.ScreenToWorld(new CanvasViewport(0, 10, 10), 30, 40);
        Assert.Equal(new CanvasPoint(20, 30), p);
        var q = InfiniteCanvasMath.ScreenToWorld(new CanvasViewport(double.NaN, double.NaN, 0), 5, 6);
        Assert.Equal(new CanvasPoint(5, 6), q);
    }

    // ------------------------------------------------------------ ZoomAtPoint

    public static IEnumerable<object[]> ZoomInvariantCases()
    {
        double[] zooms = { 0.25, 0.5, 1.0, 1.7, 4.0 };
        double[] targets = { 0.3, 0.8, 1.0, 2.5, 3.99 };
        (double, double)[] pans = { (0, 0), (-120.5, 300), (812, -44) };
        (double, double)[] cursors = { (0, 0), (400, 300), (1919.5, 7.25) };
        foreach (var z in zooms)
            foreach (var t in targets)
                foreach (var (px, py) in pans)
                    foreach (var (cx, cy) in cursors)
                        yield return new object[] { z, t, px, py, cx, cy };
    }

    [Theory]
    [MemberData(nameof(ZoomInvariantCases))]
    public void ZoomAtPoint_PuntoBajoCursorEsInvariante(double zoom, double target, double panX, double panY, double cx, double cy)
    {
        var before = new CanvasViewport(zoom, panX, panY);
        var worldUnderCursor = InfiniteCanvasMath.ScreenToWorld(before, cx, cy);

        var after = InfiniteCanvasMath.ZoomAtPoint(before, target, cx, cy);

        AssertClose(target, after.Zoom);
        var screen = InfiniteCanvasMath.WorldToScreen(after, worldUnderCursor.X, worldUnderCursor.Y);
        AssertClose(cx, screen.X, 1e-6);
        AssertClose(cy, screen.Y, 1e-6);
    }

    [Fact]
    public void ZoomAtPoint_FormulaExacta()
    {
        var v = InfiniteCanvasMath.ZoomAtPoint(1.0, 2.0, 10, 20, 110, 220);
        // newPan = cursor - (cursor - pan) * 2
        Assert.Equal(new CanvasViewport(2.0, -90, -180), v);
    }

    [Fact]
    public void ZoomAtPoint_SobrecargasEquivalentes()
    {
        var a = InfiniteCanvasMath.ZoomAtPoint(1.3, 2.2, -5, 7, 300, 150);
        var b = InfiniteCanvasMath.ZoomAtPoint(new CanvasViewport(1.3, -5, 7), 2.2, 300, 150);
        Assert.Equal(a, b);
    }

    [Fact]
    public void ZoomAtPoint_ClampAMaxYAMin()
    {
        var max = InfiniteCanvasMath.ZoomAtPoint(new CanvasViewport(2, 0, 0), 50, 100, 100);
        Assert.Equal(4.0, max.Zoom);
        var min = InfiniteCanvasMath.ZoomAtPoint(new CanvasViewport(2, 0, 0), 0.01, 100, 100);
        Assert.Equal(0.25, min.Zoom);

        // El invariante se respeta también con el zoom acotado.
        var world = InfiniteCanvasMath.ScreenToWorld(new CanvasViewport(2, 0, 0), 100, 100);
        var s = InfiniteCanvasMath.WorldToScreen(max, world.X, world.Y);
        AssertClose(100, s.X);
        AssertClose(100, s.Y);
    }

    [Theory]
    [InlineData(4.0, 8.0)]
    [InlineData(0.25, 0.1)]
    public void ZoomAtPoint_EnElLimiteNoDerivaElPan(double zoom, double target)
    {
        var start = new CanvasViewport(zoom, 123.456789, -98.7654321);
        var v = start;
        for (int i = 0; i < 50; i++)
            v = InfiniteCanvasMath.ZoomAtPoint(v, target, 777.7, 333.3);
        Assert.Equal(start, v);
    }

    [Fact]
    public void ZoomAtPoint_LimitesPersonalizados()
    {
        var v = InfiniteCanvasMath.ZoomAtPoint(new CanvasViewport(1, 0, 0), 20, 0, 0, minZoom: 0.1, maxZoom: 10);
        Assert.Equal(10, v.Zoom);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ZoomAtPoint_CurrentZoomInvalidoEsSeguro(double current)
    {
        var v = InfiniteCanvasMath.ZoomAtPoint(current, 2.0, 15, -30, 400, 300);
        AssertFinite(v);
        Assert.Equal(2.0, v.Zoom);
        Assert.Equal(15, v.PanX);
        Assert.Equal(-30, v.PanY);
    }

    [Fact]
    public void ZoomAtPoint_EntradasNoFinitasEsSeguro()
    {
        AssertFinite(InfiniteCanvasMath.ZoomAtPoint(1.0, double.NaN, 0, 0, 10, 10));
        Assert.Equal(1.5, InfiniteCanvasMath.ZoomAtPoint(1.5, double.NaN, 0, 0, 10, 10).Zoom);
        AssertFinite(InfiniteCanvasMath.ZoomAtPoint(1.0, double.PositiveInfinity, double.NaN, double.PositiveInfinity, double.NaN, double.NegativeInfinity));
        AssertFinite(InfiniteCanvasMath.ZoomAtPoint(1.0, 2.0, 0, 0, 10, 10, double.NaN, double.NaN));
    }

    // ------------------------------------------------------------ StepZoom

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.6)]
    [InlineData(2.2)]
    public void StepZoom_MasUnoMenosUnoEsSimetrico(double zoom)
    {
        double up = InfiniteCanvasMath.StepZoom(zoom, 1);
        AssertClose(zoom * 1.25, up);
        AssertClose(zoom, InfiniteCanvasMath.StepZoom(up, -1), 1e-12);

        double down = InfiniteCanvasMath.StepZoom(zoom, -1);
        AssertClose(zoom, InfiniteCanvasMath.StepZoom(down, 1), 1e-12);
    }

    [Fact]
    public void StepZoom_SaturaEnLosLimites()
    {
        Assert.Equal(4.0, InfiniteCanvasMath.StepZoom(3.9, 5));
        Assert.Equal(4.0, InfiniteCanvasMath.StepZoom(4.0, 1));
        Assert.Equal(0.25, InfiniteCanvasMath.StepZoom(0.3, -5));
        Assert.Equal(0.25, InfiniteCanvasMath.StepZoom(0.25, -1));
        Assert.Equal(4.0, InfiniteCanvasMath.StepZoom(1.0, int.MaxValue));
        Assert.Equal(0.25, InfiniteCanvasMath.StepZoom(1.0, int.MinValue));
    }

    [Fact]
    public void StepZoom_CeroPasosYFactorInvalido()
    {
        Assert.Equal(1.7, InfiniteCanvasMath.StepZoom(1.7, 0));
        AssertClose(1.25, InfiniteCanvasMath.StepZoom(1.0, 1, double.NaN));
        AssertClose(1.25, InfiniteCanvasMath.StepZoom(1.0, 1, 1.0));
        AssertClose(1.25, InfiniteCanvasMath.StepZoom(1.0, 1, -2));
        AssertClose(2.0, InfiniteCanvasMath.StepZoom(1.0, 1, 0.5)); // factor < 1 se invierte
        Assert.Equal(1.0, InfiniteCanvasMath.StepZoom(double.NaN, 0));
    }

    // ------------------------------------------------------------ FitToBounds

    [Fact]
    public void FitToBounds_PlanoAnchoLimitaPorAncho()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(0, 0, 2000, 500), 1000, 1000, padding: 0);
        AssertClose(0.5, v.Zoom);
        // Centrado: 1000 px de ancho ocupados, 250 de alto → offset vertical (1000-250)/2.
        AssertClose(0, v.PanX);
        AssertClose(375, v.PanY);
    }

    [Fact]
    public void FitToBounds_PlanoAltoLimitaPorAlto()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(0, 0, 400, 1600), 1000, 800, padding: 0);
        AssertClose(0.5, v.Zoom);
        AssertClose(400, v.PanX);
        AssertClose(0, v.PanY);
    }

    [Fact]
    public void FitToBounds_CentraElRectanguloEnElViewport()
    {
        var bounds = new CanvasRect(-300, 120, 900, 450);
        var v = InfiniteCanvasMath.FitToBounds(bounds, 1280, 720, padding: 40);
        var center = InfiniteCanvasMath.WorldToScreen(v, bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
        AssertClose(640, center.X, 1e-7);
        AssertClose(360, center.Y, 1e-7);
        // Cabe dentro del área con padding.
        Assert.True(bounds.Width * v.Zoom <= 1280 - 80 + 1e-9);
        Assert.True(bounds.Height * v.Zoom <= 720 - 80 + 1e-9);
    }

    [Fact]
    public void FitToBounds_RespetaPadding()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(0, 0, 1000, 1000), 1048, 1048, padding: 24);
        AssertClose(1.0, v.Zoom);
        AssertClose(24, v.PanX);
        AssertClose(24, v.PanY);
    }

    [Fact]
    public void FitToBounds_PlanoPequenoRespetaMaxZoom()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(10, 10, 20, 20), 1000, 1000);
        Assert.Equal(4.0, v.Zoom);
        var c = InfiniteCanvasMath.WorldToScreen(v, 20, 20);
        AssertClose(500, c.X);
        AssertClose(500, c.Y);
    }

    [Fact]
    public void FitToBounds_PlanoEnormeRespetaMinZoom()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(0, 0, 100_000, 50_000), 1000, 800);
        Assert.Equal(0.25, v.Zoom);
        var c = InfiniteCanvasMath.WorldToScreen(v, 50_000, 25_000);
        AssertClose(500, c.X);
        AssertClose(400, c.Y);
    }

    [Fact]
    public void FitToBounds_PaddingExcesivoSeIgnora()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(0, 0, 100, 100), 100, 100, padding: 500);
        AssertClose(1.0, v.Zoom);
        AssertClose(0, v.PanX);
        AssertClose(0, v.PanY);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 800, 600)]
    [InlineData(0, 0, -10, 50, 800, 600)]
    [InlineData(double.NaN, 0, 100, 100, 800, 600)]
    [InlineData(0, 0, double.PositiveInfinity, 100, 800, 600)]
    [InlineData(0, 0, 100, 100, 0, 600)]
    [InlineData(0, 0, 100, 100, double.NaN, double.NaN)]
    [InlineData(0, 0, 100, 100, -5, 600)]
    public void FitToBounds_DegeneradosDevuelvenZoomUnoSeguro(double x, double y, double w, double h, double vw, double vh)
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(x, y, w, h), vw, vh);
        AssertFinite(v);
        Assert.Equal(1.0, v.Zoom);
    }

    [Fact]
    public void FitToBounds_DegeneradoCentraElOrigenDeLosLimites()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(10, 20, 0, 0), 800, 600);
        Assert.Equal(new CanvasViewport(1.0, 390, 280), v);
    }

    [Fact]
    public void FitToBounds_DegeneradoRespetaLimitesDeZoom()
    {
        var v = InfiniteCanvasMath.FitToBounds(new CanvasRect(0, 0, 0, 0), 800, 600, minZoom: 2, maxZoom: 3);
        Assert.Equal(2.0, v.Zoom);
    }

    // ------------------------------------------------------------ Pan

    [Fact]
    public void Pan_EsAditivo()
    {
        var v = new CanvasViewport(1.5, 10, 20);
        var a = InfiniteCanvasMath.Pan(InfiniteCanvasMath.Pan(v, 5, -7), -12, 3);
        Assert.Equal(new CanvasViewport(1.5, 3, 16), a);
        Assert.Equal(InfiniteCanvasMath.Pan(v, -7, -4), a);
    }

    [Fact]
    public void Pan_DeltasNoFinitosSeIgnoran()
    {
        var v = InfiniteCanvasMath.Pan(new CanvasViewport(1, 10, 20), double.NaN, double.PositiveInfinity);
        Assert.Equal(new CanvasViewport(1, 10, 20), v);
    }

    // ------------------------------------------------------------ SoftClampPan

    private static readonly CanvasRect Plan = new(0, 0, 1000, 800);

    [Theory]
    [InlineData(1.0, 0, 0)]
    [InlineData(1.0, 100, 50)]
    [InlineData(1.0, -300, -200)]
    [InlineData(0.5, 200, 100)]
    [InlineData(2.0, -1500, -900)]
    public void SoftClampPan_NoTocaViewportsValidos(double zoom, double panX, double panY)
    {
        var v = new CanvasViewport(zoom, panX, panY);
        Assert.Equal(v, InfiniteCanvasMath.SoftClampPan(v, Plan, 1200, 900));
    }

    [Fact]
    public void SoftClampPan_PermiteEspacioNegativoLibreAlrededor()
    {
        // Plano desplazado muy a la derecha/abajo: queda espacio vacío (sin bordes duros en 0).
        var right = new CanvasViewport(1, 1000, 700);
        Assert.Equal(right, InfiniteCanvasMath.SoftClampPan(right, Plan, 1200, 900));

        // Plano casi fuera por la izquierda/arriba, pero con 64 px aún visibles.
        var left = new CanvasViewport(1, -936, -736);
        Assert.Equal(left, InfiniteCanvasMath.SoftClampPan(left, Plan, 1200, 900));
    }

    [Fact]
    public void SoftClampPan_FrenaCuandoElPlanoSaldriaPorCompleto()
    {
        var farLeft = InfiniteCanvasMath.SoftClampPan(new CanvasViewport(1, -5000, -5000), Plan, 1200, 900);
        // Borde derecho/inferior del plano a exactamente 64 px dentro del viewport.
        AssertClose(64, Plan.Width + farLeft.PanX);
        AssertClose(64, Plan.Height + farLeft.PanY);

        var farRight = InfiniteCanvasMath.SoftClampPan(new CanvasViewport(1, 5000, 5000), Plan, 1200, 900);
        AssertClose(1200 - 64, farRight.PanX);
        AssertClose(900 - 64, farRight.PanY);
        Assert.Equal(1.0, farRight.Zoom);
    }

    [Fact]
    public void SoftClampPan_RespetaZoom()
    {
        var v = InfiniteCanvasMath.SoftClampPan(new CanvasViewport(2, -10_000, 0), Plan, 1200, 900);
        // Borde derecho en pantalla = 1000*2 + panX = 64.
        AssertClose(64, Plan.Width * 2 + v.PanX);
        Assert.Equal(0, v.PanY);
    }

    [Fact]
    public void SoftClampPan_ContenidoMenorQueMinVisible()
    {
        var small = new CanvasRect(0, 0, 20, 10);
        var v = InfiniteCanvasMath.SoftClampPan(new CanvasViewport(1, -500, 5000), small, 1200, 900);
        // Debe quedar el plano entero visible: borde derecho >= 20 y borde superior <= 900-10.
        AssertClose(0, v.PanX);
        AssertClose(890, v.PanY);
    }

    [Fact]
    public void SoftClampPan_EntradasDegeneradasNoModificanLaVista()
    {
        var v = new CanvasViewport(1, -99_999, 99_999);
        Assert.Equal(v, InfiniteCanvasMath.SoftClampPan(v, new CanvasRect(0, 0, 0, 0), 1200, 900));
        Assert.Equal(v, InfiniteCanvasMath.SoftClampPan(v, Plan, 0, 900));
        Assert.Equal(v, InfiniteCanvasMath.SoftClampPan(v, Plan, double.NaN, 900));
        AssertFinite(InfiniteCanvasMath.SoftClampPan(new CanvasViewport(double.NaN, double.NaN, 0), Plan, 1200, 900));
    }

    [Fact]
    public void SoftClampPan_MinVisibleCeroSoloExigeTocarElViewport()
    {
        var v = InfiniteCanvasMath.SoftClampPan(new CanvasViewport(1, -5000, 0), Plan, 1200, 900, minVisiblePx: 0);
        AssertClose(-1000, v.PanX);
    }

    // ------------------------------------------------------------ ToScrollOffsets

    [Theory]
    [InlineData(-120, -45, 120, 45)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(50, 80, 0, 0)]
    [InlineData(-10, 30, 10, 0)]
    [InlineData(double.NaN, double.NegativeInfinity, 0, 0)]
    public void ToScrollOffsets_ConviertePanNegativoAOffsetsPositivos(double panX, double panY, double h, double v)
    {
        var (ho, vo) = InfiniteCanvasMath.ToScrollOffsets(new CanvasViewport(1.5, panX, panY));
        Assert.Equal(h, ho);
        Assert.Equal(v, vo);
    }
}
