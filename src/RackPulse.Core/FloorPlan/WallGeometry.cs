using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;

namespace RackPulse.Core.FloorPlan;

/// <summary>Segmento de pared: extremos y barrido del arco (0 = recta).</summary>
/// <param name="P1">Primer extremo (px de plano).</param>
/// <param name="P2">Segundo extremo (px de plano).</param>
/// <param name="SweepDeg">Barrido en grados [-180, 180].</param>
public readonly record struct WallSegment(PlanPoint P1, PlanPoint P2, double SweepDeg);

/// <summary>Descripción geométrica exacta de una pared.</summary>
/// <param name="IsStraight">Tratada como recta (|barrido| &lt; <see cref="WallGeometry.StraightEpsilonDeg"/> o cuerda nula).</param>
/// <param name="Chord">Longitud de la cuerda P1→P2.</param>
/// <param name="Center">Centro del arco (en una recta, el punto medio).</param>
/// <param name="Radius">Radio del arco (en una recta, 0).</param>
/// <param name="Sagitta">Flecha del arco, sin signo (en una recta, 0).</param>
/// <param name="Handle">Punto medio del arco (tirador central; en una recta, el punto medio).</param>
/// <param name="Length">Longitud de arco (en una recta, la cuerda).</param>
public readonly record struct WallArcInfo(
    bool IsStraight, double Chord, PlanPoint Center, double Radius, double Sagitta, PlanPoint Handle, double Length);

/// <summary>Tipo de acople encontrado por <see cref="WallGeometry.Snap"/>.</summary>
public enum WallSnapKind
{
    /// <summary>Sin acople.</summary>
    None,
    /// <summary>Vértice o extremo de otra pared.</summary>
    Vertex,
    /// <summary>Punto sobre una pared.</summary>
    Wall,
    /// <summary>Intersección de la rejilla.</summary>
    Grid,
}

/// <summary>Resultado de <see cref="WallGeometry.Snap"/>.</summary>
/// <param name="Point">Punto resultante.</param>
/// <param name="Kind">Tipo de acople.</param>
public readonly record struct WallSnapResult(PlanPoint Point, WallSnapKind Kind);

/// <summary>Modo de acople del barrido al arrastrar el tirador de curvatura.</summary>
public enum WallSweepSnap
{
    /// <summary>Sin acople (Alt).</summary>
    None,
    /// <summary>A los presets {0, ±30, ±45, ±60, ±90, ±180} si está a menos de 3°.</summary>
    Presets,
    /// <summary>A múltiplos de 15° (Mayús).</summary>
    Step15,
}

/// <summary>
/// Geometría pura de paredes del plano (recta o arco circular de P1 a P2). Coordenadas en px de plano (Y hacia abajo).
/// Convención: <c>u = (P2 − P1)/c</c>, <c>n = (−u.y, u.x)</c>; un barrido positivo curva hacia <c>+n</c> (la flecha cae a la derecha
/// del avance en pantalla) y se recorre en sentido antihorario en pantalla. Nunca lanza por entradas degeneradas.
/// </summary>
public static class WallGeometry
{
    /// <summary>Por debajo de este barrido (grados) la pared se trata como recta.</summary>
    public const double StraightEpsilonDeg = 0.01;
    /// <summary>Cuerda mínima (px).</summary>
    public const double MinChordPx = 1;
    /// <summary>Grosor mínimo (cm).</summary>
    public const double MinThicknessCm = 1;
    /// <summary>Grosor máximo (cm).</summary>
    public const double MaxThicknessCm = 200;
    /// <summary>Grosor por defecto (cm).</summary>
    public const double DefaultThicknessCm = 15;
    /// <summary>Altura por defecto (m).</summary>
    public const double DefaultHeightM = 2.80;
    /// <summary>Altura máxima (m).</summary>
    public const double MaxHeightM = 20;
    /// <summary>Longitud máxima de la etiqueta.</summary>
    public const int MaxLabelLength = 128;
    /// <summary>Distancia angular (grados) a un preset para acoplar el barrido.</summary>
    public const double PresetSnapToleranceDeg = 3;
    /// <summary>Paso del acople con Mayús (grados).</summary>
    public const double ShiftStepDeg = 15;

    /// <summary>Presets de grosor (cm).</summary>
    public static readonly IReadOnlyList<double> ThicknessPresetsCm = new double[] { 8, 10, 15, 25, 35 };
    /// <summary>Presets de barrido para los chips de la UI (grados).</summary>
    public static readonly IReadOnlyList<double> SweepPresetsDeg = new double[] { 0, 30, 60, 90, 180 };

    private static readonly double[] SnapPresetsDeg = { 0, 30, 45, 60, 90, 180 };

    /// <summary>Indica si el barrido se trata como recta.</summary>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <returns>Verdadero si es recta.</returns>
    public static bool IsStraight(double sweepDeg) => !double.IsFinite(sweepDeg) || Math.Abs(sweepDeg) < StraightEpsilonDeg;

    /// <summary>Convierte cm físicos a px de plano.</summary>
    /// <param name="cm">Centímetros.</param>
    /// <param name="pxPerMeter">Escala saneada (&gt; 0).</param>
    /// <returns>Píxeles de plano.</returns>
    public static double CmToPx(double cm, double pxPerMeter) => cm / 100.0 * pxPerMeter;

    /// <summary>Convierte px de plano a metros.</summary>
    /// <param name="px">Píxeles de plano.</param>
    /// <param name="pxPerMeter">Escala saneada (&gt; 0).</param>
    /// <returns>Metros.</returns>
    public static double PxToM(double px, double pxPerMeter) => px / pxPerMeter;

    /// <summary>Calcula centro, radio, flecha, tirador y longitud de arco.</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <returns>Descripción geométrica.</returns>
    public static WallArcInfo Describe(PlanPoint p1, PlanPoint p2, double sweepDeg)
    {
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var c = Math.Sqrt(dx * dx + dy * dy);
        var m = new PlanPoint((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2);
        if (c <= 0 || IsStraight(sweepDeg)) return new WallArcInfo(true, c, m, 0, 0, m, c);

        var sweep = Math.Clamp(sweepDeg, -180.0, 180.0);
        var theta = Math.Abs(sweep) * Math.PI / 180.0;
        var sign = Math.Sign(sweep);
        var nx = -dy / c;
        var ny = dx / c;
        var a = c / 2;
        var r = a / Math.Sin(theta / 2);
        var s = r * (1 - Math.Cos(theta / 2));
        var h = new PlanPoint(m.X + nx * sign * s, m.Y + ny * sign * s);
        var d = r * Math.Cos(theta / 2);
        var center = new PlanPoint(m.X - nx * sign * d, m.Y - ny * sign * d);
        return new WallArcInfo(false, c, center, r, s, h, r * theta);
    }

    /// <summary>Sentido de dibujo del arco en pantalla (Y hacia abajo) para <c>SweepDirection</c> de WinUI.</summary>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <returns>Verdadero si el recorrido P1→P2 es horario en pantalla (barrido negativo).</returns>
    public static bool IsClockwiseOnScreen(double sweepDeg) => sweepDeg < 0;

    /// <summary>Punto de la pared en el parámetro <paramref name="t"/> ∈ [0,1] (P(0)=P1, P(1)=P2, P(0.5)=tirador).</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <param name="t">Parámetro.</param>
    /// <returns>Punto.</returns>
    public static PlanPoint PointAt(PlanPoint p1, PlanPoint p2, double sweepDeg, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        var info = Describe(p1, p2, sweepDeg);
        if (info.IsStraight) return new PlanPoint(p1.X + (p2.X - p1.X) * t, p1.Y + (p2.Y - p1.Y) * t);
        var theta = Math.Clamp(sweepDeg, -180.0, 180.0) * Math.PI / 180.0;
        var phi1 = Math.Atan2(p1.Y - info.Center.Y, p1.X - info.Center.X);
        var phi = phi1 - theta * t;
        return new PlanPoint(info.Center.X + info.Radius * Math.Cos(phi), info.Center.Y + info.Radius * Math.Sin(phi));
    }

    /// <summary>Muestrea la pared en <paramref name="segments"/> tramos (devuelve segments+1 puntos, de P1 a P2).</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <param name="segments">Número de tramos (≥ 1).</param>
    /// <returns>Puntos.</returns>
    public static IReadOnlyList<PlanPoint> Sample(PlanPoint p1, PlanPoint p2, double sweepDeg, int segments = 32)
    {
        segments = Math.Max(1, segments);
        var pts = new PlanPoint[segments + 1];
        for (var i = 0; i <= segments; i++) pts[i] = PointAt(p1, p2, sweepDeg, (double)i / segments);
        pts[0] = p1;
        pts[segments] = p2;
        return pts;
    }

    /// <summary>Barrido (grados) a partir de la posición del tirador central.</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="handle">Posición del tirador.</param>
    /// <param name="snap">Modo de acople (Alt = ninguno, Mayús = 15°).</param>
    /// <returns>Barrido en [-180, 180].</returns>
    public static double SweepFromHandle(PlanPoint p1, PlanPoint p2, PlanPoint handle, WallSweepSnap snap = WallSweepSnap.Presets)
    {
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var c = Math.Sqrt(dx * dx + dy * dy);
        if (c < MinChordPx || !double.IsFinite(handle.X) || !double.IsFinite(handle.Y)) return 0;
        var nx = -dy / c;
        var ny = dx / c;
        var a = c / 2;
        var h = Math.Clamp((handle.X - (p1.X + p2.X) / 2) * nx + (handle.Y - (p1.Y + p2.Y) / 2) * ny, -a, a);
        var theta = 4 * Math.Atan(h / a) * 180.0 / Math.PI;
        switch (snap)
        {
            case WallSweepSnap.Step15:
                theta = Math.Round(theta / ShiftStepDeg, MidpointRounding.AwayFromZero) * ShiftStepDeg;
                break;
            case WallSweepSnap.Presets:
                foreach (var p in SnapPresetsDeg)
                {
                    foreach (var cand in p == 0 ? new[] { 0.0 } : new[] { p, -p })
                    {
                        if (Math.Abs(theta - cand) <= PresetSnapToleranceDeg) return cand;
                    }
                }
                break;
        }
        theta = Math.Clamp(theta, -180.0, 180.0);
        return theta == 0 ? 0 : theta;
    }

    /// <summary>Barrido (grados) para un radio dado, conservando el signo actual. Solo arco menor (≤ 180°).</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="radiusPx">Radio deseado (px).</param>
    /// <param name="currentSweepDeg">Barrido actual (aporta el signo; 0 cuenta como positivo).</param>
    /// <returns>Barrido en [-180, 180].</returns>
    public static double SweepFromRadius(PlanPoint p1, PlanPoint p2, double radiusPx, double currentSweepDeg)
    {
        var sign = currentSweepDeg < 0 ? -1.0 : 1.0;
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var a = Math.Sqrt(dx * dx + dy * dy) / 2;
        if (a <= 0) return 0;
        if (!double.IsFinite(radiusPx) || radiusPx <= a) return sign * 180.0;
        return sign * 2 * Math.Asin(a / radiusPx) * 180.0 / Math.PI;
    }

    /// <summary>Nuevo P2 para que la longitud (de arco si es curva) sea <paramref name="length"/>; conserva P1, dirección y barrido.</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <param name="length">Longitud deseada (px, &gt; 0).</param>
    /// <returns>Nuevo P2 (sin cambios si la entrada no es válida).</returns>
    public static PlanPoint WithLength(PlanPoint p1, PlanPoint p2, double sweepDeg, double length)
    {
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var c = Math.Sqrt(dx * dx + dy * dy);
        if (c <= 0 || !double.IsFinite(length) || length <= 0) return p2;
        var cNew = length;
        if (!IsStraight(sweepDeg))
        {
            var theta = Math.Abs(Math.Clamp(sweepDeg, -180.0, 180.0)) * Math.PI / 180.0;
            cNew = length * 2 * Math.Sin(theta / 2) / theta;
        }
        return new PlanPoint(p1.X + dx / c * cNew, p1.Y + dy / c * cNew);
    }

    /// <summary>Divide la pared en el parámetro <paramref name="t"/> conservando la curvatura de cada mitad.</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <param name="t">Parámetro de corte, acotado a [0,1].</param>
    /// <returns>Primera y segunda mitad.</returns>
    public static (WallSegment A, WallSegment B) SplitAt(PlanPoint p1, PlanPoint p2, double sweepDeg, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        var s = PointAt(p1, p2, sweepDeg, t);
        if (IsStraight(sweepDeg)) return (new WallSegment(p1, s, 0), new WallSegment(s, p2, 0));
        var sw = Math.Clamp(sweepDeg, -180.0, 180.0);
        return (new WallSegment(p1, s, sw * t), new WallSegment(s, p2, sw * (1 - t)));
    }

    /// <summary>Prueba de impacto: el punto cae dentro del grosor de la pared más la tolerancia.</summary>
    /// <param name="q">Punto a probar.</param>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <param name="halfThicknessPx">Medio grosor en px de plano.</param>
    /// <param name="tolerancePx">Tolerancia en px de plano.</param>
    /// <returns>Verdadero si hay impacto.</returns>
    public static bool HitTest(PlanPoint q, PlanPoint p1, PlanPoint p2, double sweepDeg, double halfThicknessPx, double tolerancePx)
        => DistanceTo(q, p1, p2, sweepDeg) <= halfThicknessPx + tolerancePx;

    /// <summary>Distancia del punto a la línea central de la pared (arco o segmento).</summary>
    /// <param name="q">Punto.</param>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <returns>Distancia en px.</returns>
    public static double DistanceTo(PlanPoint q, PlanPoint p1, PlanPoint p2, double sweepDeg)
    {
        var cp = ClosestPoint(q, p1, p2, sweepDeg);
        var dx = q.X - cp.X;
        var dy = q.Y - cp.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Punto de la línea central de la pared más cercano a <paramref name="q"/>.</summary>
    /// <param name="q">Punto.</param>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <returns>Punto más cercano.</returns>
    public static PlanPoint ClosestPoint(PlanPoint q, PlanPoint p1, PlanPoint p2, double sweepDeg)
    {
        var info = Describe(p1, p2, sweepDeg);
        if (info.IsStraight)
        {
            var dx = p2.X - p1.X;
            var dy = p2.Y - p1.Y;
            var len2 = dx * dx + dy * dy;
            if (len2 <= 0) return p1;
            var t = Math.Clamp(((q.X - p1.X) * dx + (q.Y - p1.Y) * dy) / len2, 0.0, 1.0);
            return new PlanPoint(p1.X + dx * t, p1.Y + dy * t);
        }

        var vx = q.X - info.Center.X;
        var vy = q.Y - info.Center.Y;
        var vlen = Math.Sqrt(vx * vx + vy * vy);
        if (vlen > 1e-12)
        {
            var sw = Math.Clamp(sweepDeg, -180.0, 180.0) * Math.PI / 180.0;
            var phi1 = Math.Atan2(p1.Y - info.Center.Y, p1.X - info.Center.X);
            var phiQ = Math.Atan2(vy, vx);
            // Avance angular desde P1 en el sentido del barrido (el ángulo decrece con barrido positivo).
            var d = Normalize((phi1 - phiQ) * Math.Sign(sw));
            if (d <= Math.Abs(sw))
                return new PlanPoint(info.Center.X + vx / vlen * info.Radius, info.Center.Y + vy / vlen * info.Radius);
        }

        var d1 = Dist2(q, p1);
        var d2 = Dist2(q, p2);
        return d1 <= d2 ? p1 : p2;
    }

    /// <summary>Acople con prioridad vértice &gt; pared &gt; rejilla.</summary>
    /// <param name="q">Punto sin acoplar.</param>
    /// <param name="vertices">Extremos de otras paredes y vértices de sala.</param>
    /// <param name="walls">Paredes candidatas para acoplar sobre su línea central.</param>
    /// <param name="radiusPx">Radio de captura en px de plano (la UI pasa <c>10 / zoom</c>).</param>
    /// <param name="gridStep">Paso de rejilla (≤ 0 = sin rejilla).</param>
    /// <returns>Punto y tipo de acople.</returns>
    public static WallSnapResult Snap(
        PlanPoint q, IEnumerable<PlanPoint>? vertices, IEnumerable<WallSegment>? walls, double radiusPx, double gridStep = 0)
    {
        var r2 = radiusPx * radiusPx;
        if (vertices is not null)
        {
            PlanPoint? best = null;
            var bestD = double.MaxValue;
            foreach (var v in vertices)
            {
                var d = Dist2(q, v);
                if (d <= r2 && d < bestD) { best = v; bestD = d; }
            }
            if (best is { } b) return new WallSnapResult(b, WallSnapKind.Vertex);
        }

        if (walls is not null)
        {
            PlanPoint? best = null;
            var bestD = double.MaxValue;
            foreach (var w in walls)
            {
                var cp = ClosestPoint(q, w.P1, w.P2, w.SweepDeg);
                var d = Dist2(q, cp);
                if (d <= r2 && d < bestD) { best = cp; bestD = d; }
            }
            if (best is { } b) return new WallSnapResult(b, WallSnapKind.Wall);
        }

        if (gridStep > 0 && double.IsFinite(gridStep)) return new WallSnapResult(GridSnap.Snap(q, gridStep), WallSnapKind.Grid);
        return new WallSnapResult(q, WallSnapKind.None);
    }

    /// <summary>Caja envolvente de la pared (línea central más medio grosor por cada lado).</summary>
    /// <param name="p1">Primer extremo.</param>
    /// <param name="p2">Segundo extremo.</param>
    /// <param name="sweepDeg">Barrido en grados.</param>
    /// <param name="halfThicknessPx">Medio grosor en px de plano.</param>
    /// <returns>Rectángulo envolvente.</returns>
    public static CanvasRect Bounds(PlanPoint p1, PlanPoint p2, double sweepDeg, double halfThicknessPx)
    {
        var minX = Math.Min(p1.X, p2.X);
        var maxX = Math.Max(p1.X, p2.X);
        var minY = Math.Min(p1.Y, p2.Y);
        var maxY = Math.Max(p1.Y, p2.Y);
        var info = Describe(p1, p2, sweepDeg);
        if (!info.IsStraight)
        {
            var sw = Math.Clamp(sweepDeg, -180.0, 180.0) * Math.PI / 180.0;
            var phi1 = Math.Atan2(p1.Y - info.Center.Y, p1.X - info.Center.X);
            for (var k = 0; k < 4; k++)
            {
                var card = k * Math.PI / 2;
                if (Normalize((phi1 - card) * Math.Sign(sw)) > Math.Abs(sw)) continue;
                var x = info.Center.X + info.Radius * Math.Cos(card);
                var y = info.Center.Y + info.Radius * Math.Sin(card);
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        }
        var half = double.IsFinite(halfThicknessPx) && halfThicknessPx > 0 ? halfThicknessPx : 0;
        return new CanvasRect(minX - half, minY - half, maxX - minX + 2 * half, maxY - minY + 2 * half);
    }

    /// <summary>Validación pura de un borrador de pared (nulo si es válido).</summary>
    /// <param name="d">Borrador.</param>
    /// <returns>Mensaje de error o nulo.</returns>
    public static string? Validate(FloorPlanWallDraft? d)
    {
        if (d is null) return "Falta la pared.";
        if (!PlanCoordinates.IsValid(d.P1) || !PlanCoordinates.IsValid(d.P2))
            return "La pared queda fuera de las coordenadas válidas del plano.";
        var dx = d.P2.X - d.P1.X;
        var dy = d.P2.Y - d.P1.Y;
        if (!(Math.Sqrt(dx * dx + dy * dy) >= MinChordPx)) return $"La pared debe medir al menos {MinChordPx} px.";
        if (!double.IsFinite(d.SweepDeg) || Math.Abs(d.SweepDeg) > 180) return "La curvatura debe estar entre -180° y 180°.";
        if (!double.IsFinite(d.ThicknessCm) || d.ThicknessCm < MinThicknessCm || d.ThicknessCm > MaxThicknessCm)
            return $"El grosor debe estar entre {MinThicknessCm} y {MaxThicknessCm} cm.";
        if (!double.IsFinite(d.HeightM) || d.HeightM <= 0 || d.HeightM > MaxHeightM)
            return $"La altura debe ser positiva y de {MaxHeightM} m como máximo.";
        if (!Enum.IsDefined(d.Kind)) return "El tipo de pared no es válido.";
        if ((d.Label ?? string.Empty).Trim().Length > MaxLabelLength) return $"La etiqueta no puede superar {MaxLabelLength} caracteres.";
        return null;
    }

    private static double Normalize(double angle)
    {
        var tau = 2 * Math.PI;
        var r = angle % tau;
        return r < 0 ? r + tau : r;
    }

    private static double Dist2(PlanPoint a, PlanPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }
}
