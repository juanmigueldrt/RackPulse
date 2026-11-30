using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>Anclaje del asa de giro (ORC-237).</summary>
/// <param name="EdgeMid">Punto medio del borde frontal (px de mundo).</param>
/// <param name="OutwardUnit">Normal unitaria del frente, hacia fuera de la sala o del grupo.</param>
/// <param name="FrameAngleDeg">Ángulo del marco (arista 0) en grados, en <c>(-180, 180]</c>.</param>
public readonly record struct FrontAnchorResult(PlanPoint EdgeMid, PlanPoint OutwardUnit, double FrameAngleDeg);

/// <summary>
/// Matemática pura del giro libre de salas (ORC-234). Convención: eje Y hacia abajo y <b>ángulo positivo = sentido
/// horario en pantalla</b> (igual que <c>RotateTransform.Angle</c> y la tecla <c>R</c> de los racks).
/// <para>
/// Fórmula: <c>dx = p.X − pivot.X</c>, <c>dy = p.Y − pivot.Y</c>, <c>x' = pivot.X + c·dx − s·dy</c>,
/// <c>y' = pivot.Y + s·dx + c·dy</c>. En múltiplos exactos de 90° se usan <c>(c, s)</c> exactos en {−1, 0, 1} para
/// evitar deriva trigonométrica. Los polígonos (rectángulos incluidos) se giran vértice a vértice, de modo que se
/// conservan área y distancias en cualquier ángulo.
/// </para>
/// </summary>
public static class RoomRotationMath
{
    /// <summary>Paso del ajuste angular (Shift al arrastrar el asa de giro).</summary>
    public const double SnapStepDeg = 15;

    /// <summary>Tolerancia angular en grados.</summary>
    public const double AngleEpsilon = 1e-9;

    /// <summary>Normaliza a <c>(-180, 180]</c>; un valor no finito pasa a 0.</summary>
    /// <param name="deg">Ángulo en grados.</param>
    /// <returns>Ángulo normalizado.</returns>
    public static double NormalizeSigned(double deg)
    {
        if (!double.IsFinite(deg)) return 0;
        var r = deg % 360;
        if (r <= -180) r += 360;
        else if (r > 180) r -= 360;
        return r == 0 ? 0 : r; // sin -0
    }

    /// <summary>Normaliza a <c>[0, 360)</c>; un valor no finito pasa a 0.</summary>
    /// <param name="deg">Ángulo en grados.</param>
    /// <returns>Ángulo normalizado.</returns>
    public static double Normalize360(double deg)
    {
        if (!double.IsFinite(deg)) return 0;
        var r = deg % 360;
        if (r < 0) r += 360;
        if (r >= 360) r -= 360;
        return r == 0 ? 0 : r;
    }

    /// <summary>Redondea al múltiplo de <paramref name="step"/> más cercano (empates lejos de cero).</summary>
    /// <param name="deg">Ángulo en grados.</param>
    /// <param name="step">Paso (&gt; 0); si no es válido se devuelve el ángulo sin cambios.</param>
    /// <returns>Ángulo ajustado.</returns>
    public static double Snap(double deg, double step = SnapStepDeg)
    {
        if (!double.IsFinite(deg)) return 0;
        if (!double.IsFinite(step) || step <= 0) return deg;
        var r = Math.Round(deg / step, MidpointRounding.AwayFromZero) * step;
        return r == 0 ? 0 : r;
    }

    /// <summary>Indica si el ángulo es (a <see cref="AngleEpsilon"/>) un múltiplo exacto de 90°.</summary>
    /// <param name="deg">Ángulo en grados.</param>
    /// <returns>Verdadero para 0°, ±90°, ±180°, 270°, 360°…</returns>
    public static bool IsQuarterTurn(double deg)
    {
        if (!double.IsFinite(deg)) return false;
        var q = deg / 90;
        return Math.Abs(q - Math.Round(q)) * 90 < AngleEpsilon;
    }

    /// <summary>Gira un punto alrededor de <paramref name="pivot"/>.</summary>
    /// <param name="p">Punto.</param>
    /// <param name="pivot">Pivote.</param>
    /// <param name="deg">Ángulo (positivo = horario en pantalla).</param>
    /// <returns>Punto girado.</returns>
    public static PlanPoint RotatePoint(PlanPoint p, PlanPoint pivot, double deg)
    {
        var (c, s) = CosSin(deg);
        return Rotate(p, pivot, c, s);
    }

    /// <summary>Gira todos los vértices de un polígono (o polilínea) alrededor de <paramref name="pivot"/>.</summary>
    /// <param name="polygon">Vértices.</param>
    /// <param name="pivot">Pivote.</param>
    /// <param name="deg">Ángulo (positivo = horario en pantalla).</param>
    /// <returns>Nuevos vértices (mismo número y orden).</returns>
    public static IReadOnlyList<PlanPoint> RotatePolygon(IReadOnlyList<PlanPoint> polygon, PlanPoint pivot, double deg)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        var (c, s) = CosSin(deg);
        var result = new PlanPoint[polygon.Count];
        for (var i = 0; i < polygon.Count; i++) result[i] = Rotate(polygon[i], pivot, c, s);
        return result;
    }

    /// <summary>
    /// Centroide de área (fórmula de Gauss); si el área es despreciable (&lt; 1e-9), la media aritmética de los vértices.
    /// </summary>
    /// <param name="polygon">Vértices.</param>
    /// <returns>Centroide (origen si no hay vértices).</returns>
    public static PlanPoint Centroid(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon is null || polygon.Count == 0) return default;
        var signed = SignedArea(polygon);
        if (Math.Abs(signed) < 1e-9) return Mean(polygon);

        // Coordenadas relativas al primer vértice para reducir el error de cancelación.
        var o = polygon[0];
        double cx = 0, cy = 0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            double ax = a.X - o.X, ay = a.Y - o.Y, bx = b.X - o.X, by = b.Y - o.Y;
            var cross = ax * by - bx * ay;
            cx += (ax + bx) * cross;
            cy += (ay + by) * cross;
        }
        var f = 1 / (6 * signed);
        return new PlanPoint(o.X + cx * f, o.Y + cy * f);
    }

    /// <summary>
    /// Pivote común de un grupo: centroide de los centroides ponderado por área. Excluye la sala DEFAULT y las salas sin
    /// contorno (&lt; 3 vértices). Si todas tienen área nula, media de sus centroides; sin salas, el origen.
    /// </summary>
    /// <param name="rooms">Salas.</param>
    /// <returns>Pivote.</returns>
    public static PlanPoint GroupPivot(IEnumerable<RoomDto> rooms)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        double sx = 0, sy = 0, sw = 0, mx = 0, my = 0;
        var n = 0;
        foreach (var room in Rotatable(rooms))
        {
            var c = Centroid(room.Outline);
            var w = RoomGeometryHelper.Area(room.Outline);
            sx += c.X * w;
            sy += c.Y * w;
            sw += w;
            mx += c.X;
            my += c.Y;
            n++;
        }
        if (n == 0) return default;
        return sw > 1e-9 ? new PlanPoint(sx / sw, sy / sw) : new PlanPoint(mx / n, my / n);
    }

    /// <summary>Caja envolvente (AABB) de las salas giratorias del grupo (excluye DEFAULT y sin contorno); vacía si no hay.</summary>
    /// <param name="rooms">Salas.</param>
    /// <returns>Rectángulo envolvente.</returns>
    public static PlanRect GroupBounds(IEnumerable<RoomDto> rooms)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        var any = false;
        foreach (var room in Rotatable(rooms))
        {
            foreach (var p in room.Outline)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
                any = true;
            }
        }
        return any ? new PlanRect(minX, minY, maxX - minX, maxY - minY) : default;
    }

    /// <summary>Ángulo de <paramref name="p"/> visto desde <paramref name="pivot"/>: <c>atan2(dy, dx)</c> en grados.</summary>
    /// <param name="pivot">Pivote.</param>
    /// <param name="p">Punto.</param>
    /// <returns>Ángulo en <c>(-180, 180]</c> (positivo = horario en pantalla, por el eje Y hacia abajo).</returns>
    public static double AngleAt(PlanPoint pivot, PlanPoint p)
        => Math.Atan2(p.Y - pivot.Y, p.X - pivot.X) * 180 / Math.PI;

    /// <summary>Giro (normalizado a <c>(-180, 180]</c>) al arrastrar el asa de <paramref name="start"/> a <paramref name="current"/>.</summary>
    /// <param name="pivot">Pivote.</param>
    /// <param name="start">Punto donde empezó el arrastre.</param>
    /// <param name="current">Punto actual del puntero.</param>
    /// <returns>Ángulo delta en grados.</returns>
    public static double DragDelta(PlanPoint pivot, PlanPoint start, PlanPoint current)
        => NormalizeSigned(AngleAt(pivot, current) - AngleAt(pivot, start));

    /// <summary>
    /// Orientación de un rack tras girar su sala: el múltiplo de 90° más cercano a <c>current + delta</c>, en
    /// <c>[0, 360)</c> (0, 90, 180 o 270). Los racks se mantienen ortogonales aunque la sala gire libremente.
    /// </summary>
    /// <param name="currentDeg">Orientación actual del rack.</param>
    /// <param name="deltaDeg">Giro aplicado a la sala.</param>
    /// <returns>Nueva orientación.</returns>
    public static double RackOrientationAfter(double currentDeg, double deltaDeg)
    {
        var total = (double.IsFinite(currentDeg) ? currentDeg : 0) + (double.IsFinite(deltaDeg) ? deltaDeg : 0);
        var quarter = Math.Round(total / 90, MidpointRounding.AwayFromZero);
        var k = (int)(((quarter % 4) + 4) % 4);
        return k * 90;
    }

    /// <summary>Tolerancia (grados) para considerar que varias salas comparten marco (ángulo de la arista 0 mod 90°).</summary>
    public const double SharedFrameToleranceDeg = 0.5;

    /// <summary>
    /// Anclaje del asa de giro en el centro del frente (ORC-237). Una sala: el frente es el lado de su arista 0 en su
    /// marco (<see cref="RoomResizeMath.ComputeFrame"/>), con la normal hacia fuera; gira solidario con la sala. Un grupo
    /// con el mismo marco (±0.5° mod 90°): el frente de la caja orientada común. Grupo con ángulos mixtos (o sin salas):
    /// centro superior de la AABB con normal <c>(0, −1)</c> y marco 0°.
    /// </summary>
    /// <param name="rooms">Salas seleccionadas (la DEFAULT y las salas sin contorno se ignoran).</param>
    /// <returns>Punto medio del frente, normal unitaria hacia fuera y ángulo del marco en grados.</returns>
    public static FrontAnchorResult FrontAnchor(IReadOnlyList<RoomDto> rooms)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        var list = Rotatable(rooms).ToList();
        if (list.Count == 0) return new FrontAnchorResult(default, new PlanPoint(0, -1), 0);

        var frame = RoomResizeMath.ComputeFrame(list[0].Outline);
        if (list.Count > 1)
        {
            var reference = Edge0AngleMod90(list[0].Outline);
            foreach (var room in list.Skip(1))
            {
                var diff = Math.Abs(Edge0AngleMod90(room.Outline) - reference) % 90;
                if (Math.Min(diff, 90 - diff) > SharedFrameToleranceDeg)
                {
                    var box = GroupBounds(list);
                    return new FrontAnchorResult(new PlanPoint(box.X + box.Width / 2, box.Y), new PlanPoint(0, -1), 0);
                }
            }

            // Marco común: ejes de la primera sala, extensión de todo el grupo.
            double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
            foreach (var p in list.SelectMany(r => r.Outline))
            {
                var pu = p.X * frame.AxisU.X + p.Y * frame.AxisU.Y;
                var pv = p.X * frame.AxisV.X + p.Y * frame.AxisV.Y;
                minU = Math.Min(minU, pu);
                maxU = Math.Max(maxU, pu);
                minV = Math.Min(minV, pv);
                maxV = Math.Max(maxV, pv);
            }
            var origin = new PlanPoint(frame.AxisU.X * minU + frame.AxisV.X * minV, frame.AxisU.Y * minU + frame.AxisV.Y * minV);
            frame = frame with { Origin = origin, Width = maxU - minU, Height = maxV - minV };
        }

        var mid = RoomResizeMath.HandlePosition(frame, ResizeHandle.N);
        var outward = new PlanPoint(-frame.AxisV.X, -frame.AxisV.Y);
        return new FrontAnchorResult(mid, outward, NormalizeSigned(frame.AngleRad * 180 / Math.PI));
    }

    /// <summary>
    /// Giro con la rueda del ratón (ORC-237): ±5° por muesca, ±15° con Shift y ±1° con Ctrl (Ctrl prevalece), normalizado
    /// a <c>(-180, 180]</c>. Un delta 0 devuelve el ángulo actual.
    /// </summary>
    /// <param name="wheelDelta">Delta de la rueda (solo cuenta el signo; positivo = suma).</param>
    /// <param name="ctrl">Ctrl pulsado (paso fino 1°).</param>
    /// <param name="shift">Shift pulsado (paso grueso 15°).</param>
    /// <param name="currentAngleDeg">Ángulo actual en grados.</param>
    /// <returns>Nuevo ángulo.</returns>
    public static double WheelStep(int wheelDelta, bool ctrl, bool shift, double currentAngleDeg)
    {
        var sign = Math.Sign(wheelDelta);
        if (sign == 0) return currentAngleDeg;
        var step = ctrl ? 1.0 : (shift ? 15.0 : 5.0);
        return NormalizeSigned((double.IsFinite(currentAngleDeg) ? currentAngleDeg : 0) + sign * step);
    }

    private static double Edge0AngleMod90(IReadOnlyList<PlanPoint> outline)
    {
        var deg = Math.Atan2(outline[1].Y - outline[0].Y, outline[1].X - outline[0].X) * 180 / Math.PI;
        var r = deg % 90;
        return r < 0 ? r + 90 : r;
    }

    internal static IEnumerable<RoomDto> Rotatable(IEnumerable<RoomDto> rooms)
        => rooms.Where(r => r is not null && !r.IsDefault && r.Outline is { Count: >= 3 });

    private static (double C, double S) CosSin(double deg)
    {
        if (!double.IsFinite(deg)) return (1, 0);
        if (IsQuarterTurn(deg))
        {
            var k = (int)(((Math.Round(deg / 90) % 4) + 4) % 4);
            return k switch
            {
                0 => (1, 0),
                1 => (0, 1),
                2 => (-1, 0),
                _ => (0, -1),
            };
        }
        var rad = NormalizeSigned(deg) * Math.PI / 180;
        return (Math.Cos(rad), Math.Sin(rad));
    }

    private static PlanPoint Rotate(PlanPoint p, PlanPoint pivot, double c, double s)
    {
        var dx = p.X - pivot.X;
        var dy = p.Y - pivot.Y;
        return new PlanPoint(pivot.X + c * dx - s * dy, pivot.Y + s * dx + c * dy);
    }

    private static double SignedArea(IReadOnlyList<PlanPoint> polygon)
    {
        if (polygon.Count < 3) return 0;
        var o = polygon[0];
        double sum = 0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            sum += (a.X - o.X) * (b.Y - o.Y) - (b.X - o.X) * (a.Y - o.Y);
        }
        return sum / 2;
    }

    private static PlanPoint Mean(IReadOnlyList<PlanPoint> points)
    {
        double x = 0, y = 0;
        foreach (var p in points)
        {
            x += p.X;
            y += p.Y;
        }
        return new PlanPoint(x / points.Count, y / points.Count);
    }
}
