using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Commands;

/// <summary>
/// Geometría pura de los trazados UTP ortogonales del plano. La usan tanto la persistencia (<see cref="ISiteCommandService"/>)
/// como la vista previa de la UI, para que lo que se dibuja al arrastrar sea exactamente lo que se guarda.
/// </summary>
public static class CableRouteBuilder
{
    /// <summary>Tolerancia (px) para considerar un tramo horizontal o vertical.</summary>
    public const double Tolerance = 0.01;

    /// <summary>
    /// Construye una L ortogonal de <paramref name="start"/> a <paramref name="end"/>.
    /// <list type="bullet">
    /// <item><see cref="CableBendOrder.HorizontalFirst"/> (H→V): codo en (end.X, start.Y).</item>
    /// <item><see cref="CableBendOrder.VerticalFirst"/> (V→H): codo en (start.X, end.Y).</item>
    /// </list>
    /// Con <paramref name="separationPx"/> ≠ 0 el cable discurre por un carril paralelo desplazado esa distancia
    /// (el tramo largo se aparta y se añaden pequeños quiebros de entrada/salida), de forma que varios cables con la misma
    /// ruta no se pisen. Siempre se eliminan vértices duplicados y colineales.
    /// </summary>
    /// <param name="start">Inicio.</param>
    /// <param name="end">Fin.</param>
    /// <param name="firstBend">Orden del primer tramo.</param>
    /// <param name="separationPx">Separación del carril (px).</param>
    /// <returns>Vértices (al menos 2).</returns>
    public static IReadOnlyList<PlanPoint> BuildL(PlanPoint start, PlanPoint end, CableBendOrder firstBend, double separationPx = 0)
    {
        var s = separationPx;
        var points = new List<PlanPoint> { start };
        if (firstBend == CableBendOrder.HorizontalFirst)
        {
            // Tramo horizontal desplazado en Y y tramo vertical desplazado en X.
            if (s != 0) points.Add(new PlanPoint(start.X, start.Y + s));
            points.Add(new PlanPoint(end.X + s, start.Y + s));
            if (s != 0) points.Add(new PlanPoint(end.X + s, end.Y));
        }
        else
        {
            if (s != 0) points.Add(new PlanPoint(start.X + s, start.Y));
            points.Add(new PlanPoint(start.X + s, end.Y + s));
            if (s != 0) points.Add(new PlanPoint(end.X, end.Y + s));
        }
        points.Add(end);
        return Simplify(points);
    }

    /// <summary>Indica si todos los tramos son horizontales o verticales.</summary>
    /// <param name="vertices">Vértices.</param>
    /// <param name="badSegment">Índice (1-based) del primer tramo oblicuo, o 0.</param>
    /// <returns>Verdadero si es ortogonal y tiene al menos 2 vértices.</returns>
    public static bool IsOrthogonal(IReadOnlyList<PlanPoint> vertices, out int badSegment)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        badSegment = 0;
        if (vertices.Count < 2) return false;
        for (var i = 1; i < vertices.Count; i++)
        {
            var a = vertices[i - 1];
            var b = vertices[i];
            if (Math.Abs(a.X - b.X) > Tolerance && Math.Abs(a.Y - b.Y) > Tolerance)
            {
                badSegment = i;
                return false;
            }
        }
        return true;
    }

    /// <summary>Longitud total en px.</summary>
    /// <param name="vertices">Vértices.</param>
    /// <returns>Longitud.</returns>
    public static double LengthPx(IReadOnlyList<PlanPoint> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        double total = 0;
        for (var i = 1; i < vertices.Count; i++)
        {
            total += Math.Abs(vertices[i].X - vertices[i - 1].X) + Math.Abs(vertices[i].Y - vertices[i - 1].Y);
        }
        return total;
    }

    /// <summary>Quita vértices repetidos y los intermedios colineales.</summary>
    /// <param name="points">Vértices.</param>
    /// <returns>Vértices simplificados (se conservan siempre el primero y el último).</returns>
    public static IReadOnlyList<PlanPoint> Simplify(IReadOnlyList<PlanPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var dedup = new List<PlanPoint>(points.Count);
        foreach (var p in points)
        {
            if (dedup.Count == 0 || !Same(dedup[^1], p)) dedup.Add(p);
        }
        if (dedup.Count == 1 && points.Count > 1) dedup.Add(points[^1]);
        if (dedup.Count <= 2) return dedup;

        var result = new List<PlanPoint>(dedup.Count) { dedup[0] };
        for (var i = 1; i < dedup.Count - 1; i++)
        {
            var a = result[^1];
            var b = dedup[i];
            var c = dedup[i + 1];
            var collinear = (Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(b.X - c.X) <= Tolerance)
                || (Math.Abs(a.Y - b.Y) <= Tolerance && Math.Abs(b.Y - c.Y) <= Tolerance);
            if (!collinear) result.Add(b);
        }
        result.Add(dedup[^1]);
        return result;
    }

    private static bool Same(PlanPoint a, PlanPoint b) => Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(a.Y - b.Y) <= Tolerance;
}
