using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>
/// OPT-A1 · Matemática pura del trazado UTP ortogonal (D32 / L32, ADR-002 §11.4) extraída de
/// <c>OrthogonalCableRouter</c>: tramos en L a 90°, inversión H→V ↔ V→H y longitud. Sin UI; determinista.
/// </summary>
public static class OrthogonalRouteMath
{
    /// <summary>Tolerancia (px) para considerar un tramo horizontal o vertical.</summary>
    public const double AxisEpsilon = 0.01;

    /// <summary>Orden por eje dominante: <c>|dx| ≥ |dy|</c> → <see cref="CableBendOrder.HorizontalFirst"/>.</summary>
    /// <param name="a">Origen del tramo.</param>
    /// <param name="b">Destino del tramo.</param>
    /// <returns>Orden del codo.</returns>
    public static CableBendOrder DominantOrder(PlanPoint a, PlanPoint b) =>
        Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y) ? CableBendOrder.HorizontalFirst : CableBendOrder.VerticalFirst;

    /// <summary>Invierte H→V ↔ V→H.</summary>
    /// <param name="order">Orden.</param>
    /// <returns>Orden inverso.</returns>
    public static CableBendOrder Invert(CableBendOrder order) =>
        order == CableBendOrder.HorizontalFirst ? CableBendOrder.VerticalFirst : CableBendOrder.HorizontalFirst;

    /// <summary>Codo de la L entre A y B: <c>(B.X, A.Y)</c> si H→V, <c>(A.X, B.Y)</c> si V→H.</summary>
    /// <param name="a">Origen.</param>
    /// <param name="b">Destino.</param>
    /// <param name="order">Orden del codo.</param>
    /// <returns>Codo.</returns>
    public static PlanPoint Elbow(PlanPoint a, PlanPoint b, CableBendOrder order) =>
        order == CableBendOrder.HorizontalFirst ? new PlanPoint(b.X, a.Y) : new PlanPoint(a.X, b.Y);

    /// <summary>
    /// Regla de elección del orden de un tramo: la inversión manual manda; si no, el eje dominante si su L está libre;
    /// si no, la L invertida si está libre (inversión automática); si ninguna lo está, el eje dominante.
    /// </summary>
    /// <param name="auto">Orden por eje dominante.</param>
    /// <param name="manualFlip">El usuario forzó la inversión del tramo.</param>
    /// <param name="isClear">Indica si la L con un orden dado está libre (codo permitido y carriles libres).</param>
    /// <returns>Orden elegido y si se invirtió automáticamente.</returns>
    public static (CableBendOrder Order, bool AutoFlipped) ChooseLegOrder(CableBendOrder auto, bool manualFlip, Func<CableBendOrder, bool> isClear)
    {
        ArgumentNullException.ThrowIfNull(isClear);
        if (manualFlip)
        {
            return (Invert(auto), false);
        }

        if (isClear(auto))
        {
            return (auto, false);
        }

        var inverted = Invert(auto);
        if (isClear(inverted))
        {
            return (inverted, true);
        }

        // Ninguna L está limpia: se mantiene el eje dominante y el reparto de carriles hace el resto.
        return (auto, false);
    }

    /// <summary>Verdadero si todos los tramos son estrictamente horizontales o verticales (tolerancia <see cref="AxisEpsilon"/>).</summary>
    /// <param name="vertices">Vértices.</param>
    /// <returns>Verdadero si es ortogonal.</returns>
    public static bool IsOrthogonal(IReadOnlyList<PlanPoint> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        for (var i = 1; i < vertices.Count; i++)
        {
            var a = vertices[i - 1];
            var b = vertices[i];
            if (Math.Abs(a.X - b.X) > AxisEpsilon && Math.Abs(a.Y - b.Y) > AxisEpsilon)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Longitud (métrica Manhattan) de una polilínea ortogonal en píxeles.</summary>
    /// <param name="vertices">Vértices.</param>
    /// <returns>Longitud en px.</returns>
    public static double MeasureLength(IReadOnlyList<PlanPoint> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        var length = 0.0;
        for (var i = 1; i < vertices.Count; i++)
        {
            length += Math.Abs(vertices[i].X - vertices[i - 1].X) + Math.Abs(vertices[i].Y - vertices[i - 1].Y);
        }

        return length;
    }

    /// <summary>
    /// Punto en polígono por la regla par-impar SIN tratamiento de borde (los puntos sobre un lado pueden quedar dentro o
    /// fuera según la orientación del lado). Es la semántica histórica del enrutador de cables; NO equivale a
    /// <see cref="RoomGeometryHelper.PointInPolygon"/>, que cuenta el borde como dentro y exige al menos 3 vértices.
    /// </summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="p">Punto.</param>
    /// <returns>Verdadero si el rayo cruza un número impar de lados.</returns>
    public static bool ContainsPointEvenOdd(IReadOnlyList<PlanPoint> polygon, PlanPoint p)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var pi = polygon[i];
            var pj = polygon[j];
            if ((pi.Y > p.Y) != (pj.Y > p.Y)
                && p.X < ((pj.X - pi.X) * (p.Y - pi.Y) / (pj.Y - pi.Y)) + pi.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
