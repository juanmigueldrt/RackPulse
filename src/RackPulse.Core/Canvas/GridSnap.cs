using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Canvas;

/// <summary>
/// Acople a la cuadrícula del lienzo (ORC-237). Lógica pura: nunca lanza excepciones; entradas no finitas o pasos no
/// positivos devuelven el punto sin cambios. Coordenadas en px de plano (Y hacia abajo), válidas en negativo y positivo.
/// </summary>
public static class GridSnap
{
    /// <summary>
    /// Paso de acople para la escala y la rejilla visible: el paso menor visible acotado a
    /// <c>[base / 10, base]</c>, con <c>base = InfiniteGridMath.BaseStepFor(pxPerMeter)</c> (≈ 1 m).
    /// Evita pasos microscópicos a mucho zoom y pasos enormes al alejarse.
    /// </summary>
    /// <param name="pxPerMeter">Escala del plano en px por metro.</param>
    /// <param name="visibleMinorStepWorld">Paso menor visible de la rejilla (px de mundo).</param>
    /// <returns>Paso de acople (&gt; 0).</returns>
    public static double SnapStep(double pxPerMeter, double visibleMinorStepWorld)
    {
        var baseStep = InfiniteGridMath.BaseStepFor(pxPerMeter);
        if (!double.IsFinite(visibleMinorStepWorld) || visibleMinorStepWorld <= 0) return baseStep;
        return Math.Clamp(visibleMinorStepWorld, baseStep / 10.0, baseStep);
    }

    /// <summary>Acopla un punto a la intersección de cuadrícula más cercana (empates lejos de cero).</summary>
    /// <param name="p">Punto.</param>
    /// <param name="step">Paso (&gt; 0); si no es válido se devuelve <paramref name="p"/>.</param>
    /// <returns>Punto acoplado.</returns>
    public static PlanPoint Snap(PlanPoint p, double step)
    {
        if (!IsValidStep(step) || !double.IsFinite(p.X) || !double.IsFinite(p.Y)) return p;
        return new PlanPoint(SnapValue(p.X, step), SnapValue(p.Y, step));
    }

    /// <summary>Acopla un vector de desplazamiento a múltiplos del paso.</summary>
    /// <param name="delta">Desplazamiento.</param>
    /// <param name="step">Paso (&gt; 0).</param>
    /// <returns>Desplazamiento acoplado.</returns>
    public static PlanPoint SnapDelta(PlanPoint delta, double step) => Snap(delta, step);

    /// <summary>
    /// Desplazamiento rígido acoplado: traslada el vértice 0 con <paramref name="rawDelta"/>, lo acopla a la cuadrícula y
    /// devuelve <c>snappedV0 − outline[0]</c>. Aplicado a todos los vértices conserva la forma y deja el vértice 0 en
    /// cuadrícula (si ya lo estaba, todos los vértices en cuadrícula siguen en ella).
    /// </summary>
    /// <param name="outline">Contorno a mover.</param>
    /// <param name="rawDelta">Desplazamiento sin acoplar.</param>
    /// <param name="step">Paso (&gt; 0).</param>
    /// <returns>Desplazamiento a aplicar.</returns>
    public static PlanPoint SnapTranslation(IReadOnlyList<PlanPoint> outline, PlanPoint rawDelta, double step)
    {
        if (outline is null || outline.Count == 0) return SnapDelta(rawDelta, step);
        var v0 = outline[0];
        if (!IsValidStep(step) || !double.IsFinite(v0.X) || !double.IsFinite(v0.Y)) return rawDelta;
        var moved = new PlanPoint(v0.X + rawDelta.X, v0.Y + rawDelta.Y);
        var snapped = Snap(moved, step);
        return new PlanPoint(snapped.X - v0.X, snapped.Y - v0.Y);
    }

    /// <summary>Indica si el punto cae (a <paramref name="eps"/>) en una intersección de la cuadrícula.</summary>
    /// <param name="p">Punto.</param>
    /// <param name="step">Paso (&gt; 0); un paso no válido devuelve falso.</param>
    /// <param name="eps">Tolerancia en px.</param>
    /// <returns>Verdadero si está en cuadrícula.</returns>
    public static bool IsOnGrid(PlanPoint p, double step, double eps = 1e-6)
    {
        if (!IsValidStep(step) || !double.IsFinite(p.X) || !double.IsFinite(p.Y)) return false;
        return Math.Abs(p.X - SnapValue(p.X, step)) <= eps && Math.Abs(p.Y - SnapValue(p.Y, step)) <= eps;
    }

    internal static bool IsValidStep(double step) => double.IsFinite(step) && step > 0;

    internal static double SnapValue(double v, double step)
    {
        var r = Math.Round(v / step, MidpointRounding.AwayFromZero) * step;
        return r == 0 ? 0 : r; // sin -0
    }
}
