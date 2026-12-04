using RackPulse.Core.Canvas;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>Resultado cualitativo de <see cref="RoomUnion.Union"/> (ORC-267).</summary>
public enum RoomUnionOutcome
{
    /// <summary>Un único contorno simple y sin huecos.</summary>
    Ok,

    /// <summary>Las salas forman más de un cuerpo (no se tocan, o solo comparten una esquina).</summary>
    Disjoint,

    /// <summary>La unión encierra al menos un hueco (patio interior); las salas no admiten huecos.</summary>
    HasHoles,

    /// <summary>Entrada inválida: menos de 2 polígonos, polígonos no simples o coordenadas fuera de rango.</summary>
    InvalidInput,

    /// <summary>La unión no produce un polígono simple utilizable.</summary>
    Degenerate,
}

/// <summary>Resultado de la unión geométrica de salas.</summary>
/// <param name="Outcome">Resultado cualitativo.</param>
/// <param name="Outline">Contorno unificado (solo con <see cref="RoomUnionOutcome.Ok"/>; vacío en otro caso).</param>
/// <param name="ComponentCount">Contornos exteriores independientes detectados.</param>
/// <param name="HoleCount">Huecos detectados.</param>
public sealed record RoomUnionResult(
    RoomUnionOutcome Outcome,
    IReadOnlyList<PlanPoint> Outline,
    int ComponentCount,
    int HoleCount);

/// <summary>
/// Unión geométrica pura y determinista de polígonos simples (ORC-267, fusionar salas). C# puro: sin NuGet, sin UI, sin
/// mutar las entradas. Soporta polígonos rectangulares, solapados, en L, cadenas, diagonales y giros arbitrarios.
/// Pasos: validar → soldar vértices → cerrar uniones en T y holguras → arreglo plano → conservar solo aristas de
/// frontera (interior a un único lado) → trazar lazos (regla de cara mínima) → clasificar exteriores y huecos.
/// </summary>
public static class RoomUnion
{
    /// <summary>Tolerancia mínima aceptada (px).</summary>
    public const double MinTolerancePx = 0.01;

    /// <summary>Tolerancia máxima aceptada (px).</summary>
    public const double MaxTolerancePx = 10.0;

    private const double Exact = 1e-9;
    private const double OnEdgeEps = 1e-6;
    private const double ProbePx = 1e-3;

    /// <summary>Une las salas en un único contorno.</summary>
    /// <param name="polygons">Contornos (≥ 2). El primero se toma como sala base: fija el sentido del resultado.</param>
    /// <param name="tolerancePx">Tolerancia de soldadura y holgura en px (se acota a [0,01; 10]).</param>
    /// <returns>Resultado; <see cref="RoomUnionResult.Outline"/> solo es válido con <see cref="RoomUnionOutcome.Ok"/>.</returns>
    public static RoomUnionResult Union(IReadOnlyList<IReadOnlyList<PlanPoint>> polygons, double tolerancePx = 1.0)
    {
        // 1) Validación.
        if (polygons is null || polygons.Count < 2) return Fail(RoomUnionOutcome.InvalidInput);
        foreach (var p in polygons)
        {
            if (p is null || p.Count < 3 || !PlanCoordinates.AreValid(p) || !RoomGeometryHelper.IsSimplePolygon(p))
                return Fail(RoomUnionOutcome.InvalidInput);
        }

        var tol = double.IsFinite(tolerancePx) ? Math.Clamp(tolerancePx, MinTolerancePx, MaxTolerancePx) : 1.0;
        var baseNegative = SignedArea(polygons[0]) < 0;

        // Orden canónico: el resultado no depende del orden de entrada (la base solo fija el sentido).
        var polys = polygons.Select(p => p.ToList()).ToList();
        polys.Sort(ComparePolygons);

        // 2) Soldar vértices cercanos (representante = menor lexicográfico: conserva el snap a cuadrícula).
        if (!Weld(polys, tol)) return Fail(RoomUnionOutcome.InvalidInput);

        // 3) Cerrar uniones en T y holguras: los polígonos posteriores se acoplan a los anteriores.
        for (var i = 1; i < polys.Count; i++)
        {
            ProjectVertices(polys, i, tol);
            InsertNearbyVertices(polys, i, tol);
            if (polys[i].Count < 3) return Fail(RoomUnionOutcome.InvalidInput);
        }

        // 4) Arreglo plano.
        var segments = BuildArrangement(polys, tol, out var verts);

        // 5-6) Clasificar cada segmento atómico por sondeo a izquierda y derecha; conservar las fronteras.
        var directed = new List<(int A, int B)>();
        foreach (var (a, b) in segments)
        {
            var pa = verts[a];
            var pb = verts[b];
            double dx = pb.X - pa.X, dy = pb.Y - pa.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < Exact) continue;
            double nx = -dy / len, ny = dx / len;
            var mid = new PlanPoint((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2);
            var left = new PlanPoint(mid.X + nx * ProbePx, mid.Y + ny * ProbePx);
            var right = new PlanPoint(mid.X - nx * ProbePx, mid.Y - ny * ProbePx);
            var inL = polys.Any(p => RoomGeometryHelper.PointStrictlyInPolygon(p, left));
            var inR = polys.Any(p => RoomGeometryHelper.PointStrictlyInPolygon(p, right));
            if (inL == inR) continue; // pared interior compartida o exterior
            directed.Add(inL ? (a, b) : (b, a));
        }

        // 7) Trazar lazos con interior a la izquierda y regla de cara mínima (el giro más a la izquierda).
        if (!TraceLoops(directed, verts, out var loops)) return Fail(RoomUnionOutcome.Degenerate);

        // 8) Clasificar por área con signo, limpiar y redondear.
        var exteriors = new List<List<PlanPoint>>();
        var holes = 0;
        foreach (var loop in loops)
        {
            var pts = loop.Select(id => verts[id]).ToList();
            var clean = OctilinearPath.RemoveCollinear(pts)
                .Select(p => new PlanPoint(FloorPlanSnapshotHasher.Round(p.X), FloorPlanSnapshotHasher.Round(p.Y)))
                .ToList();
            if (clean.Count < 3) continue;
            var area = SignedArea(clean);
            if (Math.Abs(area) < Exact) continue;
            if (area > 0) exteriors.Add(clean);
            else holes++;
        }

        // 9) Evaluar.
        if (exteriors.Count == 0) return new RoomUnionResult(RoomUnionOutcome.Degenerate, Array.Empty<PlanPoint>(), 0, holes);
        if (exteriors.Count > 1) return new RoomUnionResult(RoomUnionOutcome.Disjoint, Array.Empty<PlanPoint>(), exteriors.Count, holes);
        if (holes > 0) return new RoomUnionResult(RoomUnionOutcome.HasHoles, Array.Empty<PlanPoint>(), 1, holes);

        var outline = exteriors[0];
        if (baseNegative) outline.Reverse();
        var start = 0;
        for (var i = 1; i < outline.Count; i++)
        {
            if (outline[i].Y < outline[start].Y || (outline[i].Y == outline[start].Y && outline[i].X < outline[start].X)) start = i;
        }
        var rotated = outline.Skip(start).Concat(outline.Take(start)).ToArray();
        if (!RoomGeometryHelper.IsSimplePolygon(rotated)) return new RoomUnionResult(RoomUnionOutcome.Degenerate, Array.Empty<PlanPoint>(), 1, 0);
        return new RoomUnionResult(RoomUnionOutcome.Ok, rotated, 1, 0);
    }

    private static RoomUnionResult Fail(RoomUnionOutcome outcome) => new(outcome, Array.Empty<PlanPoint>(), 0, 0);

    // ---------------------------------------------------------------- orden canónico

    private static int ComparePolygons(List<PlanPoint> a, List<PlanPoint> b)
    {
        var c = a.Min(p => p.X).CompareTo(b.Min(p => p.X));
        if (c != 0) return c;
        c = a.Min(p => p.Y).CompareTo(b.Min(p => p.Y));
        if (c != 0) return c;
        c = Math.Abs(SignedArea(a)).CompareTo(Math.Abs(SignedArea(b)));
        if (c != 0) return c;
        c = a.Count.CompareTo(b.Count);
        if (c != 0) return c;
        var sa = a.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        var sb = b.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        for (var i = 0; i < sa.Count; i++)
        {
            c = sa[i].X.CompareTo(sb[i].X);
            if (c != 0) return c;
            c = sa[i].Y.CompareTo(sb[i].Y);
            if (c != 0) return c;
        }
        return 0;
    }

    // ---------------------------------------------------------------- 2) soldadura de vértices

    private static bool Weld(List<List<PlanPoint>> polys, double tol)
    {
        var all = new List<(int Poly, int Idx, PlanPoint P)>();
        for (var i = 0; i < polys.Count; i++)
            for (var k = 0; k < polys[i].Count; k++) all.Add((i, k, polys[i][k]));

        var parent = Enumerable.Range(0, all.Count).ToArray();
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
                if (Dist(all[i].P, all[j].P) <= tol) parent[Find(j)] = Find(i);

        var rep = new Dictionary<int, PlanPoint>();
        for (var i = 0; i < all.Count; i++)
        {
            var r = Find(i);
            if (!rep.TryGetValue(r, out var cur) || Less(all[i].P, cur)) rep[r] = all[i].P;
        }
        for (var i = 0; i < all.Count; i++) polys[all[i].Poly][all[i].Idx] = rep[Find(i)];

        foreach (var p in polys)
        {
            DedupeRing(p);
            if (p.Count < 3 || Math.Abs(SignedArea(p)) < Exact || !RoomGeometryHelper.IsSimplePolygon(p)) return false;
        }
        return true;
    }

    private static bool Less(PlanPoint a, PlanPoint b) => a.X < b.X || (a.X == b.X && a.Y < b.Y);

    private static void DedupeRing(List<PlanPoint> p)
    {
        for (var i = p.Count - 1; i >= 0 && p.Count > 1; i--)
        {
            var next = p[(i + 1) % p.Count];
            if (Dist(p[i], next) <= Exact) p.RemoveAt(i);
        }
    }

    // ---------------------------------------------------------------- 3) uniones en T y holguras

    private static void ProjectVertices(List<List<PlanPoint>> polys, int i, double tol)
    {
        var poly = polys[i];
        for (var vi = 0; vi < poly.Count; vi++)
        {
            var v = poly[vi];
            var best = double.MaxValue;
            PlanPoint? target = null;
            var onGeometry = false;
            for (var j = 0; j < i && !onGeometry; j++)
            {
                var o = polys[j];
                for (var k = 0; k < o.Count; k++)
                {
                    var d = DistToSegment(v, o[k], o[(k + 1) % o.Count], out var proj);
                    if (d <= Exact) { onGeometry = true; break; }
                    if (d <= tol && d < best) { best = d; target = proj; }
                }
            }
            if (!onGeometry && target is { } t) poly[vi] = t;
        }
        DedupeRing(poly);
    }

    private static void InsertNearbyVertices(List<List<PlanPoint>> polys, int i, double tol)
    {
        var poly = polys[i];
        var result = new List<PlanPoint>();
        for (var k = 0; k < poly.Count; k++)
        {
            var a = poly[k];
            var b = poly[(k + 1) % poly.Count];
            result.Add(a);
            var extra = new List<(double T, PlanPoint P)>();
            for (var j = 0; j < i; j++)
            {
                foreach (var u in polys[j])
                {
                    if (Dist(u, a) <= Exact || Dist(u, b) <= Exact) continue;
                    var d = DistToSegment(u, a, b, out _);
                    if (d <= Exact || d > tol) continue;
                    if (extra.Any(e => Dist(e.P, u) <= Exact)) continue;
                    extra.Add((Param(u, a, b), u));
                }
            }
            result.AddRange(extra.OrderBy(e => e.T).ThenBy(e => e.P.X).ThenBy(e => e.P.Y).Select(e => e.P));
        }
        DedupeRing(result);
        poly.Clear();
        poly.AddRange(result);
    }

    // ---------------------------------------------------------------- 4) arreglo plano

    private static List<(int A, int B)> BuildArrangement(List<List<PlanPoint>> polys, double tol, out List<PlanPoint> verts)
    {
        var registry = new List<PlanPoint>();
        int Register(PlanPoint p, double snap)
        {
            for (var k = 0; k < registry.Count; k++)
                if (Dist(registry[k], p) <= snap) return k;
            registry.Add(p);
            return registry.Count - 1;
        }

        var edges = new List<(int A, int B)>();
        foreach (var poly in polys)
        {
            var ids = poly.Select(p => Register(p, Exact)).ToArray();
            for (var k = 0; k < ids.Length; k++)
            {
                var a = ids[k];
                var b = ids[(k + 1) % ids.Length];
                if (a != b) edges.Add((a, b));
            }
        }

        var splits = edges.Select(_ => new List<int>()).ToArray();
        for (var e = 0; e < edges.Count; e++)
        {
            for (var f = e + 1; f < edges.Count; f++)
            {
                var (ea, eb) = edges[e];
                var (fa, fb) = edges[f];
                foreach (var q in new[] { fa, fb })
                    if (q != ea && q != eb && DistToSegment(registry[q], registry[ea], registry[eb], out _) <= OnEdgeEps) splits[e].Add(q);
                foreach (var q in new[] { ea, eb })
                    if (q != fa && q != fb && DistToSegment(registry[q], registry[fa], registry[fb], out _) <= OnEdgeEps) splits[f].Add(q);

                if (ea == fa || ea == fb || eb == fa || eb == fb) continue;
                if (ProperCrossing(registry[ea], registry[eb], registry[fa], registry[fb], out var x))
                {
                    var id = Register(x, tol);
                    splits[e].Add(id);
                    splits[f].Add(id);
                }
            }
        }

        var seen = new HashSet<(int, int)>();
        var segments = new List<(int A, int B)>();
        for (var e = 0; e < edges.Count; e++)
        {
            var (a, b) = edges[e];
            var chain = splits[e].Where(id => id != a && id != b).Distinct()
                .OrderBy(id => Param(registry[id], registry[a], registry[b])).ThenBy(id => id).ToList();
            chain.Insert(0, a);
            chain.Add(b);
            for (var k = 0; k + 1 < chain.Count; k++)
            {
                var u = chain[k];
                var v = chain[k + 1];
                if (u == v) continue;
                if (seen.Add(u < v ? (u, v) : (v, u))) segments.Add((u, v));
            }
        }

        verts = registry;
        return segments;
    }

    private static bool ProperCrossing(PlanPoint a, PlanPoint b, PlanPoint c, PlanPoint d, out PlanPoint point)
    {
        point = default;
        double rx = b.X - a.X, ry = b.Y - a.Y, sx = d.X - c.X, sy = d.Y - c.Y;
        var den = rx * sy - ry * sx;
        if (Math.Abs(den) < 1e-12) return false;
        var t = ((c.X - a.X) * sy - (c.Y - a.Y) * sx) / den;
        var u = ((c.X - a.X) * ry - (c.Y - a.Y) * rx) / den;
        if (t <= Exact || t >= 1 - Exact || u <= Exact || u >= 1 - Exact) return false;
        point = new PlanPoint(a.X + t * rx, a.Y + t * ry);
        return true;
    }

    // ---------------------------------------------------------------- 7) lazos

    private static bool TraceLoops(List<(int A, int B)> directed, List<PlanPoint> verts, out List<List<int>> loops)
    {
        loops = new List<List<int>>();
        if (directed.Count == 0) return true;
        directed.Sort((x, y) => x.A != y.A ? x.A.CompareTo(y.A) : x.B.CompareTo(y.B));
        var outs = new Dictionary<int, List<int>>();
        foreach (var (a, b) in directed)
        {
            if (!outs.TryGetValue(a, out var l)) outs[a] = l = new List<int>();
            l.Add(b);
        }

        var used = new HashSet<(int, int)>();
        foreach (var start in directed)
        {
            if (used.Contains(start)) continue;
            var loop = new List<int>();
            var cur = start;
            var guard = directed.Count + 1;
            while (guard-- > 0)
            {
                if (!used.Add(cur)) return false;
                loop.Add(cur.A);
                var w = cur.B;
                if (!outs.TryGetValue(w, out var cands) || cands.Count == 0) return false;
                var din = (X: verts[w].X - verts[cur.A].X, Y: verts[w].Y - verts[cur.A].Y);
                var bestAng = double.MinValue;
                var next = -1;
                foreach (var x in cands)
                {
                    var dout = (X: verts[x].X - verts[w].X, Y: verts[x].Y - verts[w].Y);
                    var ang = Math.Atan2(din.X * dout.Y - din.Y * dout.X, din.X * dout.X + din.Y * dout.Y);
                    if (ang > bestAng + 1e-12 || (Math.Abs(ang - bestAng) <= 1e-12 && next >= 0 && Less(verts[x], verts[next])))
                    {
                        bestAng = ang;
                        next = x;
                    }
                }
                cur = (w, next);
                if (cur == start) break;
            }
            if (cur != start) return false;
            loops.Add(loop);
        }
        return true;
    }

    // ---------------------------------------------------------------- utilidades

    private static double Dist(PlanPoint a, PlanPoint b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double Param(PlanPoint p, PlanPoint a, PlanPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        var len2 = dx * dx + dy * dy;
        return len2 <= 0 ? 0 : ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2;
    }

    private static double DistToSegment(PlanPoint p, PlanPoint a, PlanPoint b, out PlanPoint projection)
    {
        var t = Math.Clamp(Param(p, a, b), 0, 1);
        projection = new PlanPoint(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
        return Dist(p, projection);
    }

    private static double SignedArea(IReadOnlyList<PlanPoint> poly)
    {
        double sum = 0;
        for (var i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2;
    }
}
