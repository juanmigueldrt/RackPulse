using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Rectángulo de obstáculo en coordenadas del plano (huecos, pilares, huellas que el cable no puede cruzar).</summary>
/// <param name="X">Borde izquierdo.</param>
/// <param name="Y">Borde superior.</param>
/// <param name="Width">Ancho.</param>
/// <param name="Height">Alto.</param>
public readonly record struct PlanRect(double X, double Y, double Width, double Height)
{
    /// <summary>Verdadero si el punto cae estrictamente dentro del rectángulo.</summary>
    public bool Contains(PlanPoint p) => p.X > X && p.X < X + Width && p.Y > Y && p.Y < Y + Height;
}

/// <summary>Resultado detallado de <see cref="OrthogonalCableRouter.RouteDetailed"/>.</summary>
/// <param name="Vertices">Vértices ortogonales limpios (sin tramos de longitud 0 ni vértices colineales redundantes).</param>
/// <param name="FirstBend">Orden del primer tramo en L (se guarda en <see cref="CableRunDto.FirstBend"/>).</param>
/// <param name="LegOrders">Orden elegido para cada tramo entre clics consecutivos.</param>
/// <param name="LegAutoFlipped">Por tramo: verdadero si el orden se invirtió automáticamente (obstáculo o carril ocupado).</param>
/// <param name="LegManualFlipped">Por tramo: verdadero si el usuario forzó la inversión (<c>Espacio</c>).</param>
/// <param name="ShiftedSegments">Número de desplazamientos de carril aplicados (paso de 3 px).</param>
/// <param name="Violations">Pares de segmentos paralelos con menos de 1 px libre frente a otros cables (0 = limpio).</param>
public sealed record CableRoute(
    IReadOnlyList<PlanPoint> Vertices,
    CableBendOrder FirstBend,
    IReadOnlyList<CableBendOrder> LegOrders,
    IReadOnlyList<bool> LegAutoFlipped,
    IReadOnlyList<bool> LegManualFlipped,
    int ShiftedSegments,
    int Violations)
{
    /// <summary>Verdadero si no queda ningún par paralelo con menos de 1 px libre.</summary>
    public bool IsClean => Violations == 0;

    /// <summary>Longitud total en píxeles del plano.</summary>
    public double LengthPx => OrthogonalCableRouter.MeasureLength(Vertices);
}

/// <summary>
/// Enrutador UTP ortogonal en «L» (ADR-002 §11.4, reglas de GATE-00 y <c>design/source/check_utp.py</c>).
/// Lógica pura y determinista, sin UI, para poder verificarla en pruebas.
/// </summary>
/// <remarks>
/// <para><b>Regla 1 — Solo H/V con codos de 90°.</b> Cada tramo entre dos clics A→B es una L con un único codo
/// en <c>(B.X, A.Y)</c> (<see cref="CableBendOrder.HorizontalFirst"/>) o en <c>(A.X, B.Y)</c>
/// (<see cref="CableBendOrder.VerticalFirst"/>). Nunca diagonales ni curvas.</para>
/// <para><b>Regla 2 — Inversión H→V / V→H.</b> El orden inicial lo marca el eje dominante
/// (<c>|dx| ≥ |dy|</c> → primero horizontal). Se invierte solo si el codo cae en un muro, en un obstáculo o en una
/// habitación ajena (ni la de A ni la de B; los pasillos son transitables), o si algún tramo de la L no encuentra
/// carril libre frente a otro cable. <c>manualFlips</c> fuerza la inversión (tecla <c>Espacio</c>).</para>
/// <para><b>Regla 3 — Separación exacta de 1 px.</b> Trazo de <see cref="StrokeWidth"/> = 2 px y paso entre carriles
/// <see cref="LanePitch"/> = 3 px: dos centros a 3 px dejan 3 − 2 = <b>1 px libre</b> entre bordes. Un segmento entra en
/// conflicto con otro paralelo de otro cable si su proyección solapada (contando media anchura de trazo en cada extremo,
/// como las cajas de <c>check_utp.py</c>) supera <see cref="OverlapThreshold"/> = 0,5 px y la distancia entre centros es
/// menor que 3 px (hueco &lt; 1 px). El segmento se desplaza al primer carril libre de la serie 0, +3, −3, +6, −6, …
/// moviendo sus dos vértices en perpendicular: los segmentos vecinos (perpendiculares) solo cambian de longitud, así que
/// la ruta sigue siendo ortogonal. Si el segmento toca un extremo, el ancla se desliza por el borde del equipo
/// (como los carriles del rack en D03). Los cruces perpendiculares están permitidos.</para>
/// </remarks>
public sealed class OrthogonalCableRouter
{
    /// <summary>Grosor del trazo del cable en el plano.</summary>
    public const double StrokeWidth = 2.0;

    /// <summary>Hueco libre mínimo (y exacto en carriles contiguos) entre bordes de cables paralelos.</summary>
    public const double MinClearance = 1.0;

    /// <summary>Paso de centro a centro entre carriles: 2 px de trazo + 1 px libre.</summary>
    public const double LanePitch = StrokeWidth + MinClearance;

    /// <summary>Solape mínimo de proyecciones para considerar que dos tramos comparten corredor.</summary>
    public const double OverlapThreshold = 0.5;

    /// <summary>Media anchura de muro: un codo a menos de esta distancia de un contorno de habitación cae «en el muro».</summary>
    public const double WallHalfThickness = 2.0;

    /// <summary>Carriles máximos a cada lado (±48 px): 33 carriles por corredor antes de declarar «sin carril libre».</summary>
    public const int MaxLaneIndex = 16;

    private const double Epsilon = 0.01;
    private const int MaxPasses = 8;

    private readonly IReadOnlyList<RoomDto> _rooms;
    private readonly IReadOnlyList<PlanRect> _obstacles;

    /// <summary>Crea un enrutador con las habitaciones y obstáculos del plano (ambos opcionales).</summary>
    public OrthogonalCableRouter(IReadOnlyList<RoomDto>? rooms = null, IReadOnlyList<PlanRect>? obstacles = null)
    {
        _rooms = rooms ?? Array.Empty<RoomDto>();
        _obstacles = obstacles ?? Array.Empty<PlanRect>();
    }

    /// <summary>Enrutador para un plano concreto (habitaciones como zonas prohibidas para codos).</summary>
    public static OrthogonalCableRouter ForPlan(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new OrthogonalCableRouter(plan.Rooms);
    }

    // ===================================================================== API pura

    /// <summary>Orden por eje dominante: <c>|dx| ≥ |dy|</c> → <see cref="CableBendOrder.HorizontalFirst"/>.</summary>
    public static CableBendOrder DominantOrder(PlanPoint a, PlanPoint b) =>
        Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y) ? CableBendOrder.HorizontalFirst : CableBendOrder.VerticalFirst;

    /// <summary>Invierte H→V ↔ V→H.</summary>
    public static CableBendOrder Invert(CableBendOrder order) =>
        order == CableBendOrder.HorizontalFirst ? CableBendOrder.VerticalFirst : CableBendOrder.HorizontalFirst;

    /// <summary>Codo de la L entre A y B: <c>(B.X, A.Y)</c> si H→V, <c>(A.X, B.Y)</c> si V→H.</summary>
    public static PlanPoint Elbow(PlanPoint a, PlanPoint b, CableBendOrder order) =>
        order == CableBendOrder.HorizontalFirst ? new PlanPoint(b.X, a.Y) : new PlanPoint(a.X, b.Y);

    /// <summary>Firma de ADR-002 §11.4: vértices ortogonales para una secuencia de clics.</summary>
    public IReadOnlyList<PlanPoint> Route(IReadOnlyList<PlanPoint> clicks, IReadOnlyList<CableRunDto> existing) =>
        RouteDetailed(clicks, existing).Vertices;

    /// <summary>
    /// Enruta la secuencia de clics (ancla, vértices fijados y destino o cursor) contra los cables existentes.
    /// </summary>
    /// <param name="clicks">Puntos fijados por el usuario, en orden. El primero es el ancla de origen.</param>
    /// <param name="existing">Cables ya trazados en la planta.</param>
    /// <param name="manualFlips">Por tramo, verdadero para forzar la inversión del orden automático.</param>
    /// <param name="ignoreRunId">Cable a ignorar (p. ej. el que se está re-trazando).</param>
    public CableRoute RouteDetailed(
        IReadOnlyList<PlanPoint> clicks,
        IReadOnlyList<CableRunDto> existing,
        IReadOnlyList<bool>? manualFlips = null,
        CableRunId? ignoreRunId = null)
    {
        ArgumentNullException.ThrowIfNull(clicks);
        ArgumentNullException.ThrowIfNull(existing);

        var others = CollectSegments(existing, ignoreRunId);

        if (clicks.Count < 2)
        {
            return new CableRoute(
                clicks.ToArray(),
                CableBendOrder.HorizontalFirst,
                Array.Empty<CableBendOrder>(),
                Array.Empty<bool>(),
                Array.Empty<bool>(),
                0,
                0);
        }

        var legCount = clicks.Count - 1;
        var orders = new CableBendOrder[legCount];
        var autoFlipped = new bool[legCount];
        var manual = new bool[legCount];
        var raw = new List<PlanPoint>(clicks.Count * 2) { clicks[0] };

        for (var i = 0; i < legCount; i++)
        {
            var a = clicks[i];
            var b = clicks[i + 1];
            var auto = DominantOrder(a, b);
            manual[i] = manualFlips is not null && i < manualFlips.Count && manualFlips[i];

            CableBendOrder chosen;
            if (manual[i])
            {
                chosen = Invert(auto);
            }
            else if (IsLegClear(a, b, auto, others))
            {
                chosen = auto;
            }
            else if (IsLegClear(a, b, Invert(auto), others))
            {
                chosen = Invert(auto);
                autoFlipped[i] = true;
            }
            else
            {
                // Ninguna L está limpia: se mantiene el eje dominante y el reparto de carriles hace el resto.
                chosen = auto;
            }

            orders[i] = chosen;
            raw.Add(Elbow(a, b, chosen));
            raw.Add(b);
        }

        var vertices = Simplify(raw);
        var shifted = AssignLanes(vertices, others);
        vertices = Simplify(vertices);

        return new CableRoute(
            vertices,
            orders[0],
            orders,
            autoFlipped,
            manual,
            shifted,
            CountViolations(vertices, others));
    }

    /// <summary>Verdadero si todos los tramos son estrictamente horizontales o verticales.</summary>
    public static bool IsOrthogonal(IReadOnlyList<PlanPoint> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        for (var i = 1; i < vertices.Count; i++)
        {
            var a = vertices[i - 1];
            var b = vertices[i];
            if (Math.Abs(a.X - b.X) > Epsilon && Math.Abs(a.Y - b.Y) > Epsilon)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Longitud de una polilínea ortogonal en píxeles.</summary>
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
    /// Misma comprobación que <c>check_utp.py</c>: pares de segmentos paralelos de la ruta frente a los cables existentes
    /// con solape &gt; 0,5 px y hueco libre &lt; 1 px. Los cruces perpendiculares no cuentan.
    /// </summary>
    public static int CountViolations(IReadOnlyList<PlanPoint> route, IReadOnlyList<CableRunDto> existing, CableRunId? ignoreRunId = null)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(existing);
        return CountViolations(route, CollectSegments(existing, ignoreRunId));
    }

    /// <summary>Violaciones entre todos los pares de cables distintos de un plano (verificación global).</summary>
    public static int CountViolations(IReadOnlyList<CableRunDto> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var total = 0;
        for (var i = 0; i < runs.Count; i++)
        {
            var mine = ToSegments(runs[i].Vertices);
            for (var j = i + 1; j < runs.Count; j++)
            {
                var theirs = ToSegments(runs[j].Vertices);
                foreach (var s in mine)
                {
                    foreach (var t in theirs)
                    {
                        if (Conflicts(s, s.C, t))
                        {
                            total++;
                        }
                    }
                }
            }
        }

        return total;
    }

    /// <summary>Verdadero si el codo cae en un muro, en un obstáculo o en una habitación ajena a A y B.</summary>
    public bool IsBendForbidden(PlanPoint bend, PlanPoint a, PlanPoint b)
    {
        if (SamePoint(bend, a) || SamePoint(bend, b))
        {
            return false; // L degenerada (A y B alineados): no hay codo real.
        }

        foreach (var obstacle in _obstacles)
        {
            if (obstacle.Contains(bend))
            {
                return true;
            }
        }

        if (_rooms.Count == 0)
        {
            return false;
        }

        foreach (var room in _rooms)
        {
            if (DistanceToOutline(room.Outline, bend) < WallHalfThickness)
            {
                return true; // En el muro.
            }
        }

        var bendRoom = RoomAt(bend);
        if (bendRoom is null || IsPassable(bendRoom))
        {
            return false;
        }

        var roomA = RoomAt(a);
        var roomB = RoomAt(b);
        return !ReferenceEquals(bendRoom, roomA) && !ReferenceEquals(bendRoom, roomB);
    }

    /// <summary>Habitación que contiene el punto, o nula.</summary>
    public RoomDto? RoomAt(PlanPoint p)
    {
        foreach (var room in _rooms)
        {
            if (ContainsPoint(room.Outline, p))
            {
                return room;
            }
        }

        return null;
    }

    // ===================================================================== Implementación

    private bool IsLegClear(PlanPoint a, PlanPoint b, CableBendOrder order, List<Segment> others)
    {
        var elbow = Elbow(a, b, order);
        if (IsBendForbidden(elbow, a, b))
        {
            return false;
        }

        // Cada tramo de la L debe tener algún carril libre (si no, «colisión colineal sin carril libre»).
        return HasFreeLane(a, elbow, others) && HasFreeLane(elbow, b, others);
    }

    private static bool HasFreeLane(PlanPoint p, PlanPoint q, List<Segment> others)
    {
        if (!TryMakeSegment(p, q, out var segment))
        {
            return true;
        }

        return FindLaneOffset(segment, others) is not null;
    }

    /// <summary>
    /// Reparto en carriles: cada segmento en conflicto se desplaza en perpendicular al primer carril libre
    /// (0, +3, −3, +6, −6, …). Itera hasta que no hay cambios (los vecinos cambian de longitud al desplazar).
    /// </summary>
    private static int AssignLanes(List<PlanPoint> pts, List<Segment> others)
    {
        if (others.Count == 0)
        {
            return 0;
        }

        var shifts = 0;
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var changed = false;
            for (var j = 0; j + 1 < pts.Count; j++)
            {
                if (!TryMakeSegment(pts[j], pts[j + 1], out var segment) || IsLaneFree(segment, segment.C, others))
                {
                    continue;
                }

                if (FindLaneOffset(segment, others) is not double offset || Math.Abs(offset) < Epsilon)
                {
                    continue;
                }

                if (segment.Horizontal)
                {
                    pts[j] = new PlanPoint(pts[j].X, pts[j].Y + offset);
                    pts[j + 1] = new PlanPoint(pts[j + 1].X, pts[j + 1].Y + offset);
                }
                else
                {
                    pts[j] = new PlanPoint(pts[j].X + offset, pts[j].Y);
                    pts[j + 1] = new PlanPoint(pts[j + 1].X + offset, pts[j + 1].Y);
                }

                shifts++;
                changed = true;
            }

            var simplified = Simplify(pts);
            pts.Clear();
            pts.AddRange(simplified);

            if (!changed)
            {
                break;
            }
        }

        return shifts;
    }

    /// <summary>Primer desplazamiento libre de la serie 0, +P, −P, +2P, −2P, … (P = 3 px), o nulo.</summary>
    private static double? FindLaneOffset(Segment segment, List<Segment> others)
    {
        for (var k = 0; k <= 2 * MaxLaneIndex; k++)
        {
            var lane = (k + 1) / 2;
            var sign = k % 2 == 1 ? 1 : -1;
            var offset = k == 0 ? 0 : sign * lane * LanePitch;
            if (IsLaneFree(segment, segment.C + offset, others))
            {
                return offset;
            }
        }

        return null;
    }

    private static bool IsLaneFree(Segment segment, double c, List<Segment> others)
    {
        foreach (var other in others)
        {
            if (Conflicts(segment, c, other))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Conflicto de corredor (equivalente a <c>check_utp.py</c>): mismos ejes, solape de cajas &gt; 0,5 px y
    /// hueco entre bordes = |Δc| − 2 px &lt; 1 px (con tolerancia de 0,01 px, como el <c>gap &lt; 0.99</c> del script).
    /// </summary>
    private static bool Conflicts(Segment s, double c, Segment t)
    {
        if (s.Horizontal != t.Horizontal)
        {
            return false; // Cruce perpendicular permitido.
        }

        // Cajas de trazo: cada extremo se extiende media anchura (StrokeWidth / 2) → +StrokeWidth en total.
        var overlap = Math.Min(s.Hi, t.Hi) - Math.Max(s.Lo, t.Lo) + StrokeWidth;
        if (overlap <= OverlapThreshold)
        {
            return false;
        }

        var gap = Math.Abs(c - t.C) - StrokeWidth;
        return gap < MinClearance - Epsilon;
    }

    private static int CountViolations(IReadOnlyList<PlanPoint> route, List<Segment> others)
    {
        var total = 0;
        foreach (var s in ToSegments(route))
        {
            foreach (var t in others)
            {
                if (Conflicts(s, s.C, t))
                {
                    total++;
                }
            }
        }

        return total;
    }

    private static List<Segment> CollectSegments(IReadOnlyList<CableRunDto> runs, CableRunId? ignore)
    {
        var list = new List<Segment>();
        foreach (var run in runs)
        {
            if (ignore is CableRunId skip && run.Id == skip)
            {
                continue;
            }

            list.AddRange(ToSegments(run.Vertices));
        }

        return list;
    }

    private static List<Segment> ToSegments(IReadOnlyList<PlanPoint> vertices)
    {
        var list = new List<Segment>(Math.Max(0, vertices.Count - 1));
        for (var i = 1; i < vertices.Count; i++)
        {
            if (TryMakeSegment(vertices[i - 1], vertices[i], out var segment))
            {
                list.Add(segment);
            }
        }

        return list;
    }

    /// <summary>Segmento H o V no degenerado; los diagonales (datos inválidos) se ignoran.</summary>
    private static bool TryMakeSegment(PlanPoint p, PlanPoint q, out Segment segment)
    {
        var dx = Math.Abs(p.X - q.X);
        var dy = Math.Abs(p.Y - q.Y);
        if (dx < Epsilon && dy < Epsilon)
        {
            segment = default;
            return false;
        }

        if (dy < Epsilon)
        {
            segment = new Segment(true, p.Y, Math.Min(p.X, q.X), Math.Max(p.X, q.X));
            return true;
        }

        if (dx < Epsilon)
        {
            segment = new Segment(false, p.X, Math.Min(p.Y, q.Y), Math.Max(p.Y, q.Y));
            return true;
        }

        segment = default;
        return false;
    }

    /// <summary>Quita vértices duplicados (tramos de longitud 0) y vértices intermedios colineales.</summary>
    private static List<PlanPoint> Simplify(IReadOnlyList<PlanPoint> input)
    {
        var dedup = new List<PlanPoint>(input.Count);
        foreach (var p in input)
        {
            if (dedup.Count == 0 || !SamePoint(dedup[^1], p))
            {
                dedup.Add(p);
            }
        }

        if (dedup.Count < 3)
        {
            return dedup;
        }

        var result = new List<PlanPoint>(dedup.Count) { dedup[0] };
        for (var i = 1; i < dedup.Count - 1; i++)
        {
            var prev = result[^1];
            var cur = dedup[i];
            var next = dedup[i + 1];
            var collinearH = Math.Abs(prev.Y - cur.Y) < Epsilon && Math.Abs(cur.Y - next.Y) < Epsilon;
            var collinearV = Math.Abs(prev.X - cur.X) < Epsilon && Math.Abs(cur.X - next.X) < Epsilon;
            if (!collinearH && !collinearV)
            {
                result.Add(cur);
            }
        }

        result.Add(dedup[^1]);
        return result;
    }

    private static bool SamePoint(PlanPoint a, PlanPoint b) => Math.Abs(a.X - b.X) < Epsilon && Math.Abs(a.Y - b.Y) < Epsilon;

    private static bool IsPassable(RoomDto room)
    {
        static bool IsCorridor(string s) =>
            s.Contains("pasillo", StringComparison.OrdinalIgnoreCase)
            || s.Contains("corridor", StringComparison.OrdinalIgnoreCase)
            || s.Contains("distribuidor", StringComparison.OrdinalIgnoreCase);

        return IsCorridor(room.Name) || IsCorridor(room.Category);
    }

    /// <summary>Punto en polígono (par-impar).</summary>
    private static bool ContainsPoint(IReadOnlyList<PlanPoint> polygon, PlanPoint p)
    {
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

    private static double DistanceToOutline(IReadOnlyList<PlanPoint> polygon, PlanPoint p)
    {
        var best = double.MaxValue;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            best = Math.Min(best, DistanceToSegment(p, polygon[j], polygon[i]));
        }

        return best;
    }

    private static double DistanceToSegment(PlanPoint p, PlanPoint a, PlanPoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len2 = (dx * dx) + (dy * dy);
        var t = len2 < Epsilon ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / len2, 0, 1);
        var cx = a.X + (t * dx) - p.X;
        var cy = a.Y + (t * dy) - p.Y;
        return Math.Sqrt((cx * cx) + (cy * cy));
    }

    /// <summary>Segmento ortogonal: eje, coordenada perpendicular (C) y extensión [Lo, Hi] a lo largo del eje.</summary>
    private readonly record struct Segment(bool Horizontal, double C, double Lo, double Hi);
}
