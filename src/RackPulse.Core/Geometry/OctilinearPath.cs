using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;

namespace RackPulse.Core.Geometry;

/// <summary>
/// Trazado octilineal de salas (ORC-237): segmentos restringidos a 8 direcciones (múltiplos de 45°), al estilo de un
/// editor de construcción. Lógica pura en px de plano (Y hacia abajo); nunca lanza excepciones por entradas no finitas.
/// </summary>
public static class OctilinearPath
{
    /// <summary>
    /// Restringe el cursor a la dirección octilineal más cercana desde <paramref name="anchor"/>. En las ortogonales la
    /// longitud es <c>k · step</c>; en las diagonales <c>|dx| = |dy| = k · step</c>, de modo que si el ancla está en una
    /// intersección de la cuadrícula el resultado también lo está (y a 45° exactos). Con <paramref name="step"/> no
    /// válido se proyecta sin cuantizar.
    /// </summary>
    /// <param name="anchor">Último vértice fijado.</param>
    /// <param name="cursor">Posición del puntero.</param>
    /// <param name="step">Paso de cuadrícula (px).</param>
    /// <returns>Punto restringido.</returns>
    public static PlanPoint Constrain(PlanPoint anchor, PlanPoint cursor, double step)
    {
        if (!Finite(anchor) || !Finite(cursor)) return anchor;
        var dx = cursor.X - anchor.X;
        var dy = cursor.Y - anchor.Y;
        if (dx == 0 && dy == 0) return anchor;
        var quantize = GridSnap.IsValidStep(step);

        var oct = (int)Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4), MidpointRounding.AwayFromZero);
        oct = ((oct % 8) + 8) % 8;
        var (sx, sy) = oct switch
        {
            0 => (1, 0),
            1 => (1, 1),
            2 => (0, 1),
            3 => (-1, 1),
            4 => (-1, 0),
            5 => (-1, -1),
            6 => (0, -1),
            _ => (1, -1),
        };

        if (sx == 0 || sy == 0)
        {
            var proj = sx * dx + sy * dy;
            var len = quantize ? Math.Round(proj / step, MidpointRounding.AwayFromZero) * step : proj;
            return new PlanPoint(anchor.X + sx * len, anchor.Y + sy * len);
        }

        // Diagonal: |dx| = |dy| = t; t = (sx·dx + sy·dy) / 2 es la proyección exacta sobre la diagonal.
        var t = (sx * dx + sy * dy) / 2.0;
        var leg = quantize ? Math.Round(t / step, MidpointRounding.AwayFromZero) * step : t;
        return new PlanPoint(anchor.X + sx * leg, anchor.Y + sy * leg);
    }

    /// <summary>
    /// Ángulo de pantalla de <c>a → b</c> en grados <c>[0, 360)</c>: 0° derecha, 90° arriba, 180° izquierda, 270° abajo
    /// (Y del plano hacia abajo). Si <c>a == b</c>, 0.
    /// </summary>
    /// <param name="a">Origen.</param>
    /// <param name="b">Destino.</param>
    /// <returns>Ángulo en grados.</returns>
    public static double ScreenAngleDeg(PlanPoint a, PlanPoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || (dx == 0 && dy == 0)) return 0;
        var deg = Math.Round(Math.Atan2(-dy, dx) * 180.0 / Math.PI, 9);
        return RoomRotationMath.Normalize360(deg);
    }

    /// <summary>Longitud en metros del segmento (px / <paramref name="pxPerMeter"/>); 0 si la escala no es válida (≤ 0).</summary>
    /// <param name="a">Inicio.</param>
    /// <param name="b">Fin.</param>
    /// <param name="pxPerMeter">Escala del plano.</param>
    /// <returns>Longitud en metros.</returns>
    public static double LengthMeters(PlanPoint a, PlanPoint b, double pxPerMeter)
    {
        if (!double.IsFinite(pxPerMeter) || pxPerMeter <= 0) return 0;
        var d = RoomGeometryHelper.Distance(a, b);
        return double.IsFinite(d) ? d / pxPerMeter : 0;
    }

    /// <summary>Indica si el segmento es horizontal, vertical o diagonal a 45° (tolerancia relativa).</summary>
    /// <param name="a">Inicio.</param>
    /// <param name="b">Fin.</param>
    /// <param name="eps">Tolerancia.</param>
    /// <returns>Verdadero si es octilineal.</returns>
    public static bool IsOctilinear(PlanPoint a, PlanPoint b, double eps = 1e-4)
    {
        var dx = Math.Abs(b.X - a.X);
        var dy = Math.Abs(b.Y - a.Y);
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
        if (dx <= eps || dy <= eps) return true;
        return Math.Abs(dx - dy) <= eps * Math.Max(1.0, Math.Max(dx, dy));
    }

    /// <summary>
    /// Limpia un polígono cerrado: elimina vértices consecutivos repetidos (incluido el cierre último → primero) y los
    /// vértices estrictamente colineales situados entre sus vecinos.
    /// </summary>
    /// <param name="pts">Vértices.</param>
    /// <param name="eps">Tolerancia (px para duplicados; relativa para colinealidad).</param>
    /// <returns>Vértices limpios.</returns>
    public static IReadOnlyList<PlanPoint> RemoveCollinear(IReadOnlyList<PlanPoint> pts, double eps = 1e-6)
    {
        if (pts is null || pts.Count == 0) return Array.Empty<PlanPoint>();
        var list = new List<PlanPoint>(pts.Count);
        foreach (var p in pts)
        {
            if (list.Count > 0 && Same(list[^1], p, eps)) continue;
            list.Add(p);
        }
        while (list.Count > 1 && Same(list[^1], list[0], eps)) list.RemoveAt(list.Count - 1);

        var changed = true;
        while (changed && list.Count >= 3)
        {
            changed = false;
            for (var i = 0; i < list.Count; i++)
            {
                var prev = list[(i - 1 + list.Count) % list.Count];
                var cur = list[i];
                var next = list[(i + 1) % list.Count];
                double ax = cur.X - prev.X, ay = cur.Y - prev.Y, bx = next.X - cur.X, by = next.Y - cur.Y;
                var la = Math.Sqrt(ax * ax + ay * ay);
                var lb = Math.Sqrt(bx * bx + by * by);
                var cross = ax * by - ay * bx;
                var dot = ax * bx + ay * by;
                if (la <= eps || lb <= eps || (Math.Abs(cross) <= eps * la * lb && dot > 0))
                {
                    list.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }
        return list.ToArray();
    }

    /// <summary>
    /// Cierra un trazado octilineal. Si el tramo de cierre <c>último → primero</c> ya es octilineal, devuelve el polígono
    /// limpio; si no, inserta un codo (diagonal + ortogonal, u ortogonal + diagonal) que mantiene todos los tramos a
    /// múltiplos de 45°. Devuelve nulo con menos de 3 puntos o si ninguna opción produce un polígono simple.
    /// </summary>
    /// <param name="pts">Vértices trazados (sin repetir el primero).</param>
    /// <param name="step">Paso de cuadrícula para acoplar el codo (≤ 0 = sin acople).</param>
    /// <returns>Polígono cerrado, o nulo.</returns>
    public static IReadOnlyList<PlanPoint>? TryClose(IReadOnlyList<PlanPoint> pts, double step)
    {
        if (pts is null || pts.Count < 3) return null;
        foreach (var p in pts)
        {
            if (!Finite(p)) return null;
        }
        var first = pts[0];
        var last = pts[^1];

        if (IsOctilinear(last, first))
            return Valid(RemoveCollinear(pts));

        var dx = first.X - last.X;
        var dy = first.Y - last.Y;
        var diag = Math.Min(Math.Abs(dx), Math.Abs(dy));
        var sx = Math.Sign(dx);
        var sy = Math.Sign(dy);
        var elbow1 = new PlanPoint(last.X + sx * diag, last.Y + sy * diag);   // diagonal primero, luego ortogonal
        var elbow2 = new PlanPoint(first.X - sx * diag, first.Y - sy * diag); // ortogonal primero, luego diagonal
        foreach (var raw in new[] { elbow1, elbow2 })
        {
            var elbow = GridSnap.IsValidStep(step) ? GridSnap.Snap(raw, step) : raw;
            var candidate = new List<PlanPoint>(pts) { elbow };
            if (Valid(RemoveCollinear(candidate)) is { } closed) return closed;
        }
        return null;
    }

    private static IReadOnlyList<PlanPoint>? Valid(IReadOnlyList<PlanPoint> polygon)
        => polygon.Count >= 3 && RoomGeometryHelper.IsSimplePolygon(polygon) ? polygon : null;

    private static bool Same(PlanPoint a, PlanPoint b, double eps)
        => Math.Abs(a.X - b.X) <= eps && Math.Abs(a.Y - b.Y) <= eps;

    private static bool Finite(PlanPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
}
