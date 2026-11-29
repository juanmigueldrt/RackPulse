using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>
/// Geometría 2D pura de salas sobre el plano (P1 · ORC-212). Sin dependencias de UI ni de SQLite: la usan los comandos
/// de <c>ISiteCommandService</c>, la evaluación de permisos y el editor de plano.
/// Convenciones: coordenadas en px de plano, Y crece hacia abajo, polígonos sin repetir el primer vértice.
/// Dos salas que solo comparten borde (paredes contiguas) NO se consideran solapadas.
/// </summary>
public static class RoomGeometryHelper
{
    /// <summary>Tolerancia en px para considerar un punto sobre un borde.</summary>
    public const double Epsilon = 1e-6;

    /// <summary>Indica si el punto está dentro del polígono (regla par-impar; los puntos del borde cuentan como dentro).</summary>
    /// <param name="polygon">Vértices (≥ 3).</param>
    /// <param name="point">Punto.</param>
    /// <returns>Verdadero si está dentro o sobre el borde.</returns>
    public static bool PointInPolygon(IReadOnlyList<PlanPoint> polygon, PlanPoint point)
    {
        if (polygon is null || polygon.Count < 3) return false;
        if (IsOnBoundary(polygon, point)) return true;
        return Crossings(polygon, point);
    }

    /// <summary>Indica si el punto está estrictamente dentro (no sobre el borde).</summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="point">Punto.</param>
    /// <returns>Verdadero si está en el interior.</returns>
    public static bool PointStrictlyInPolygon(IReadOnlyList<PlanPoint> polygon, PlanPoint point)
        => polygon is { Count: >= 3 } && !IsOnBoundary(polygon, point) && Crossings(polygon, point);

    /// <summary>Indica si el punto cae sobre algún borde del polígono.</summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="point">Punto.</param>
    /// <returns>Verdadero si está sobre un borde.</returns>
    public static bool IsOnBoundary(IReadOnlyList<PlanPoint> polygon, PlanPoint point)
    {
        if (polygon is null || polygon.Count < 2) return false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            if (OnSegment(polygon[j], polygon[i], point)) return true;
        }
        return false;
    }

    /// <summary>
    /// Indica si dos polígonos se solapan con área positiva (compartir un borde o un vértice no cuenta).
    /// </summary>
    /// <param name="a">Primer polígono.</param>
    /// <param name="b">Segundo polígono.</param>
    /// <returns>Verdadero si sus interiores se cortan.</returns>
    public static bool PolygonIntersects(IReadOnlyList<PlanPoint> a, IReadOnlyList<PlanPoint> b)
    {
        if (a is null || b is null || a.Count < 3 || b.Count < 3) return false;
        var ba = ComputeBoundingBox(a);
        var bb = ComputeBoundingBox(b);
        if (ba.Right <= bb.X + Epsilon || bb.Right <= ba.X + Epsilon || ba.Bottom <= bb.Y + Epsilon || bb.Bottom <= ba.Y + Epsilon)
            return false;

        // 1) Cruce propio de aristas (se cortan en un punto interior de ambas).
        for (int i = 0, j = a.Count - 1; i < a.Count; j = i++)
        {
            for (int k = 0, l = b.Count - 1; k < b.Count; l = k++)
            {
                if (SegmentsProperlyCross(a[j], a[i], b[l], b[k])) return true;
            }
        }

        // 2) Vértices, puntos medios de aristas o un punto interior de uno estrictamente dentro del otro
        //    (cubre contención total y polígonos idénticos).
        return AnyProbeInside(a, b) || AnyProbeInside(b, a);
    }

    /// <summary>Rectángulo → polígono de 4 vértices en sentido horario (sup-izq, sup-der, inf-der, inf-izq).</summary>
    /// <param name="rect">Rectángulo.</param>
    /// <returns>Vértices.</returns>
    public static IReadOnlyList<PlanPoint> RectToPolygon(PlanRect rect) => new[]
    {
        new PlanPoint(rect.X, rect.Y),
        new PlanPoint(rect.Right, rect.Y),
        new PlanPoint(rect.Right, rect.Bottom),
        new PlanPoint(rect.X, rect.Bottom),
    };

    /// <summary>Caja envolvente de un conjunto de puntos (vacía si no hay puntos).</summary>
    /// <param name="points">Puntos.</param>
    /// <returns>Rectángulo envolvente.</returns>
    public static PlanRect ComputeBoundingBox(IReadOnlyList<PlanPoint> points)
    {
        if (points is null || points.Count == 0) return default;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }
        return new PlanRect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>Indica si el polígono es un rectángulo alineado con los ejes (4 vértices).</summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Verdadero si es un rectángulo alineado.</returns>
    public static bool IsAxisAlignedRectangle(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon is null || polygon.Count != 4) return false;
        var box = ComputeBoundingBox(polygon);
        if (box.IsEmpty) return false;
        var corners = RectToPolygon(box);
        return polygon.All(p => corners.Any(c => Math.Abs(c.X - p.X) < Epsilon && Math.Abs(c.Y - p.Y) < Epsilon))
            && corners.All(c => polygon.Any(p => Math.Abs(c.X - p.X) < Epsilon && Math.Abs(c.Y - p.Y) < Epsilon));
    }

    /// <summary>Forma que corresponde a un contorno.</summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Rectángulo si es un rectángulo alineado; si no, polígono.</returns>
    public static RoomShapeKind ShapeOf(IReadOnlyList<PlanPoint> polygon)
        => IsAxisAlignedRectangle(polygon) ? RoomShapeKind.Rectangle : RoomShapeKind.Polygon;

    /// <summary>Área del polígono en px² (fórmula de Gauss, siempre positiva).</summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Área.</returns>
    public static double Area(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon is null || polygon.Count < 3) return 0;
        double sum = 0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) / 2;
    }

    /// <summary>
    /// Sala que contiene el punto: la primera habitación no DEFAULT (en el orden dado) cuyo contorno lo contiene; si
    /// ninguna, la sala DEFAULT; si tampoco hay, nulo.
    /// </summary>
    /// <param name="rooms">Habitaciones de la planta (en orden de presentación).</param>
    /// <param name="point">Punto.</param>
    /// <returns>La habitación, o nulo.</returns>
    public static RoomDto? FindContainingRoom(IEnumerable<RoomDto> rooms, PlanPoint point)
        => FindContainingRoom(rooms, r => r.Outline, r => r.IsDefault, point);

    /// <summary>Versión genérica de <see cref="FindContainingRoom(IEnumerable{RoomDto}, PlanPoint)"/> (entidades, ViewModels…).</summary>
    /// <typeparam name="TRoom">Tipo de habitación.</typeparam>
    /// <param name="rooms">Habitaciones.</param>
    /// <param name="outline">Contorno de una habitación.</param>
    /// <param name="isDefault">Indica si es la sala DEFAULT.</param>
    /// <param name="point">Punto.</param>
    /// <returns>La habitación, o el valor por defecto.</returns>
    public static TRoom? FindContainingRoom<TRoom>(IEnumerable<TRoom> rooms, Func<TRoom, IReadOnlyList<PlanPoint>> outline, Func<TRoom, bool> isDefault, PlanPoint point)
        where TRoom : class
    {
        ArgumentNullException.ThrowIfNull(rooms);
        TRoom? fallback = null;
        foreach (var room in rooms)
        {
            if (isDefault(room))
            {
                fallback ??= room;
                continue;
            }
            if (PointInPolygon(outline(room), point)) return room;
        }
        return fallback;
    }

    /// <summary>Habitaciones (no DEFAULT, distintas de la propia) que solapan con el polígono.</summary>
    /// <param name="polygon">Polígono candidato.</param>
    /// <param name="others">Demás habitaciones de la planta.</param>
    /// <returns>Las que solapan.</returns>
    public static IReadOnlyList<RoomDto> FindOverlaps(IReadOnlyList<PlanPoint> polygon, IEnumerable<RoomDto> others)
        => others.Where(r => !r.IsDefault && PolygonIntersects(polygon, r.Outline)).ToArray();

    /// <summary>Un punto estrictamente interior del polígono (centro de la primera cuerda horizontal), o nulo.</summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Punto interior, o nulo si el polígono es degenerado.</returns>
    public static PlanPoint? InteriorPoint(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon is null || polygon.Count < 3) return null;
        var box = ComputeBoundingBox(polygon);
        if (box.IsEmpty) return null;
        // Varias líneas de barrido evitando la Y exacta de los vértices.
        foreach (var t in new[] { 0.5, 0.37, 0.63, 0.21, 0.79, 0.11, 0.89 })
        {
            var y = box.Y + box.Height * t;
            if (polygon.Any(p => Math.Abs(p.Y - y) < Epsilon)) y += box.Height * 0.0013;
            var xs = new List<double>();
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[i];
                var b = polygon[j];
                if ((a.Y > y) != (b.Y > y)) xs.Add((b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X);
            }
            xs.Sort();
            for (var k = 0; k + 1 < xs.Count; k += 2)
            {
                if (xs[k + 1] - xs[k] > Epsilon * 10)
                {
                    var candidate = new PlanPoint((xs[k] + xs[k + 1]) / 2, y);
                    if (PointStrictlyInPolygon(polygon, candidate)) return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Indica si el polígono es simple: ≥ 3 vértices, sin vértices consecutivos repetidos y sin aristas no contiguas que se
    /// crucen (un contorno en «8» no es una sala válida).
    /// </summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Verdadero si es simple.</returns>
    public static bool IsSimplePolygon(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon is null || polygon.Count < 3) return false;
        var n = polygon.Count;
        for (var i = 0; i < n; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % n];
            if (Math.Abs(a.X - b.X) < Epsilon && Math.Abs(a.Y - b.Y) < Epsilon) return false;
        }

        if (n == 3) return Area(polygon) > Epsilon;
        for (var i = 0; i < n; i++)
        {
            var a1 = polygon[i];
            var a2 = polygon[(i + 1) % n];
            for (var j = i + 1; j < n; j++)
            {
                // Aristas contiguas (comparten vértice) no cuentan.
                if (j == i || (j + 1) % n == i || (i + 1) % n == j) continue;
                var b1 = polygon[j];
                var b2 = polygon[(j + 1) % n];
                if (SegmentsProperlyCross(a1, a2, b1, b2)) return false;
                if (OnSegment(a1, a2, b1) || OnSegment(a1, a2, b2) || OnSegment(b1, b2, a1) || OnSegment(b1, b2, a2)) return false;
            }
        }

        return true;
    }

    /// <summary>Traslada todos los vértices.</summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="dx">Desplazamiento X (px).</param>
    /// <param name="dy">Desplazamiento Y (px).</param>
    /// <returns>Nuevo polígono.</returns>
    public static IReadOnlyList<PlanPoint> Translate(IReadOnlyList<PlanPoint> polygon, double dx, double dy)
        => polygon.Select(p => new PlanPoint(p.X + dx, p.Y + dy)).ToArray();

    /// <summary>Inserta un vértice tras <paramref name="edgeStart"/> (en la arista <c>edgeStart → edgeStart+1</c>).</summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="edgeStart">Índice del vértice inicial de la arista.</param>
    /// <param name="point">Nuevo vértice.</param>
    /// <returns>Nuevo polígono.</returns>
    public static IReadOnlyList<PlanPoint> InsertVertex(IReadOnlyList<PlanPoint> polygon, int edgeStart, PlanPoint point)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        if (edgeStart < 0 || edgeStart >= polygon.Count) throw new ArgumentOutOfRangeException(nameof(edgeStart));
        var list = polygon.ToList();
        list.Insert(edgeStart + 1, point);
        return list;
    }

    /// <summary>Quita un vértice si quedan al menos 3; si no, devuelve el polígono sin cambios.</summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="index">Índice del vértice.</param>
    /// <returns>Nuevo polígono.</returns>
    public static IReadOnlyList<PlanPoint> RemoveVertex(IReadOnlyList<PlanPoint> polygon, int index)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        if (polygon.Count <= 3 || index < 0 || index >= polygon.Count) return polygon;
        var list = polygon.ToList();
        list.RemoveAt(index);
        return list;
    }

    /// <summary>Punto medio de cada arista (la i-ésima es la de <c>i → i+1</c>).</summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Puntos medios.</returns>
    public static IReadOnlyList<PlanPoint> EdgeMidpoints(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon is null || polygon.Count < 2) return Array.Empty<PlanPoint>();
        var result = new PlanPoint[polygon.Count];
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            result[i] = new PlanPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        }
        return result;
    }

    /// <summary>Distancia euclídea entre dos puntos.</summary>
    /// <param name="a">A.</param>
    /// <param name="b">B.</param>
    /// <returns>Distancia (px).</returns>
    public static double Distance(PlanPoint a, PlanPoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    private static bool AnyProbeInside(IReadOnlyList<PlanPoint> probe, IReadOnlyList<PlanPoint> container)
    {
        for (int i = 0, j = probe.Count - 1; i < probe.Count; j = i++)
        {
            if (PointStrictlyInPolygon(container, probe[i])) return true;
            var mid = new PlanPoint((probe[i].X + probe[j].X) / 2, (probe[i].Y + probe[j].Y) / 2);
            if (PointStrictlyInPolygon(container, mid)) return true;
        }
        return InteriorPoint(probe) is { } inner && PointStrictlyInPolygon(container, inner);
    }

    private static bool Crossings(IReadOnlyList<PlanPoint> polygon, PlanPoint p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    private static double Cross(PlanPoint o, PlanPoint a, PlanPoint b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool OnSegment(PlanPoint a, PlanPoint b, PlanPoint p)
    {
        var len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        if (len < Epsilon) return Math.Abs(p.X - a.X) < Epsilon && Math.Abs(p.Y - a.Y) < Epsilon;
        if (Math.Abs(Cross(a, b, p)) / len > Epsilon) return false;
        return p.X >= Math.Min(a.X, b.X) - Epsilon && p.X <= Math.Max(a.X, b.X) + Epsilon
            && p.Y >= Math.Min(a.Y, b.Y) - Epsilon && p.Y <= Math.Max(a.Y, b.Y) + Epsilon;
    }

    private static bool SegmentsProperlyCross(PlanPoint p1, PlanPoint p2, PlanPoint q1, PlanPoint q2)
    {
        var d1 = Cross(q1, q2, p1);
        var d2 = Cross(q1, q2, p2);
        var d3 = Cross(p1, p2, q1);
        var d4 = Cross(p1, p2, q2);
        return ((d1 > Epsilon && d2 < -Epsilon) || (d1 < -Epsilon && d2 > Epsilon))
            && ((d3 > Epsilon && d4 < -Epsilon) || (d3 < -Epsilon && d4 > Epsilon));
    }
}
