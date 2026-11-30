using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;

namespace RackPulse.Core.Geometry;

/// <summary>Asa de redimensionado de una sala (ORC-237), en el marco local de la sala (N = lado de la arista 0).</summary>
public enum ResizeHandle
{
    /// <summary>Centro del borde superior (V mínimo).</summary>
    N,

    /// <summary>Esquina superior derecha.</summary>
    NE,

    /// <summary>Centro del borde derecho (U máximo).</summary>
    E,

    /// <summary>Esquina inferior derecha.</summary>
    SE,

    /// <summary>Centro del borde inferior (V máximo).</summary>
    S,

    /// <summary>Esquina inferior izquierda.</summary>
    SW,

    /// <summary>Centro del borde izquierdo (U mínimo).</summary>
    W,

    /// <summary>Esquina superior izquierda.</summary>
    NW,
}

/// <summary>
/// Caja orientada (OBB) de una sala en el marco de su arista 0. Un punto local <c>(u, v)</c> con
/// <c>u ∈ [0, Width]</c>, <c>v ∈ [0, Height]</c> está en <c>Origin + AxisU·u + AxisV·v</c>.
/// </summary>
/// <param name="Origin">Esquina <c>(u, v) = (0, 0)</c> en px de mundo.</param>
/// <param name="AxisU">Vector unitario en la dirección <c>v0 → v1</c> (eje X si la arista es degenerada).</param>
/// <param name="AxisV">Vector unitario perpendicular a <see cref="AxisU"/>, hacia el interior de la sala desde la arista 0.</param>
/// <param name="Width">Extensión en U (px).</param>
/// <param name="Height">Extensión en V (px).</param>
/// <param name="AngleRad">Ángulo de <see cref="AxisU"/>: <c>atan2(AxisU.Y, AxisU.X)</c> (positivo = horario en pantalla).</param>
public readonly record struct RoomFrame(PlanPoint Origin, PlanPoint AxisU, PlanPoint AxisV, double Width, double Height, double AngleRad);

/// <summary>
/// Redimensionado de salas con 8 asas (ORC-237). Lógica pura: el borde o la esquina opuestos al asa quedan fijos, el
/// borde arrastrado se acopla a la cuadrícula y se respeta un lado mínimo. Funciona con salas giradas (marco de la
/// arista 0) y con cualquier polígono (transformación afín local de todos los vértices).
/// </summary>
public static class RoomResizeMath
{
    /// <summary>Lado mínimo absoluto cuando el solicitado no es válido.</summary>
    public const double MinimumSide = 1e-3;

    /// <summary>Calcula la caja orientada en el marco de la arista 0.</summary>
    /// <param name="outline">Contorno (≥ 1 vértice).</param>
    /// <returns>Marco; vacío (ejes X/Y en el origen) sin vértices.</returns>
    public static RoomFrame ComputeFrame(IReadOnlyList<PlanPoint> outline)
    {
        if (outline is null || outline.Count == 0) return new RoomFrame(default, new PlanPoint(1, 0), new PlanPoint(0, 1), 0, 0, 0);

        var u = new PlanPoint(1, 0);
        if (outline.Count >= 2)
        {
            var ex = outline[1].X - outline[0].X;
            var ey = outline[1].Y - outline[0].Y;
            var len = Math.Sqrt(ex * ex + ey * ey);
            if (double.IsFinite(len) && len > RoomGeometryHelper.Epsilon) u = new PlanPoint(ex / len, ey / len);
        }
        var v = new PlanPoint(-u.Y, u.X);

        // El interior queda en +V desde la arista 0 (polígonos trazados en cualquier sentido).
        if (outline.Count >= 3)
        {
            var c = RoomRotationMath.Centroid(outline);
            if (Dot(new PlanPoint(c.X - outline[0].X, c.Y - outline[0].Y), v) < 0) v = new PlanPoint(-v.X, -v.Y);
        }

        double minU = double.MaxValue, maxU = double.MinValue, minV = double.MaxValue, maxV = double.MinValue;
        foreach (var p in outline)
        {
            var pu = Dot(p, u);
            var pv = Dot(p, v);
            minU = Math.Min(minU, pu);
            maxU = Math.Max(maxU, pu);
            minV = Math.Min(minV, pv);
            maxV = Math.Max(maxV, pv);
        }
        var origin = new PlanPoint(u.X * minU + v.X * minV, u.Y * minU + v.Y * minV);
        return new RoomFrame(origin, u, v, maxU - minU, maxV - minV, Math.Atan2(u.Y, u.X));
    }

    /// <summary>Posición en mundo del asa.</summary>
    /// <param name="frame">Marco de la sala.</param>
    /// <param name="handle">Asa.</param>
    /// <returns>Punto en px de mundo.</returns>
    public static PlanPoint HandlePosition(RoomFrame frame, ResizeHandle handle)
    {
        var (fu, fv) = Factors(handle);
        return ToWorld(frame, frame.Width * fu, frame.Height * fv);
    }

    /// <summary>Convierte coordenadas locales del marco a mundo.</summary>
    /// <param name="frame">Marco.</param>
    /// <param name="u">Coordenada U local.</param>
    /// <param name="v">Coordenada V local.</param>
    /// <returns>Punto en mundo.</returns>
    public static PlanPoint ToWorld(RoomFrame frame, double u, double v)
        => new(frame.Origin.X + frame.AxisU.X * u + frame.AxisV.X * v, frame.Origin.Y + frame.AxisU.Y * u + frame.AxisV.Y * v);

    /// <summary>Convierte un punto de mundo a coordenadas locales del marco.</summary>
    /// <param name="frame">Marco.</param>
    /// <param name="p">Punto en mundo.</param>
    /// <returns>Coordenadas <c>(u, v)</c>.</returns>
    public static (double U, double V) ToLocal(RoomFrame frame, PlanPoint p)
    {
        var d = new PlanPoint(p.X - frame.Origin.X, p.Y - frame.Origin.Y);
        return (Dot(d, frame.AxisU), Dot(d, frame.AxisV));
    }

    /// <summary>Redimensiona el contorno arrastrando un asa hasta <paramref name="cursor"/>.</summary>
    /// <param name="outline">Contorno original.</param>
    /// <param name="frame">Marco calculado con <see cref="ComputeFrame"/> al empezar el arrastre.</param>
    /// <param name="handle">Asa arrastrada.</param>
    /// <param name="cursor">Puntero en px de mundo.</param>
    /// <param name="keepAspect">Mantener la proporción (solo asas de esquina; Shift).</param>
    /// <param name="step">Paso de cuadrícula (≤ 0 = sin acople).</param>
    /// <param name="minSidePx">Lado mínimo en px.</param>
    /// <returns>Contorno redimensionado (mismo número y orden de vértices).</returns>
    public static IReadOnlyList<PlanPoint> Resize(
        IReadOnlyList<PlanPoint> outline, RoomFrame frame, ResizeHandle handle, PlanPoint cursor,
        bool keepAspect, double step, double minSidePx)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (outline.Count == 0 || !double.IsFinite(cursor.X) || !double.IsFinite(cursor.Y)) return outline.ToArray();
        var minSide = double.IsFinite(minSidePx) && minSidePx > MinimumSide ? minSidePx : MinimumSide;
        var snap = GridSnap.IsValidStep(step);
        var axisAligned = Math.Abs(Math.Sin(2 * frame.AngleRad)) < 1e-4;

        var (cu, cv) = ToLocal(frame, snap && axisAligned ? GridSnap.Snap(cursor, step) : cursor);
        double SnapLocal(double original, double target)
            => snap && !axisAligned ? original + Math.Round((target - original) / step, MidpointRounding.AwayFromZero) * step : target;

        double W = frame.Width, H = frame.Height;
        double minU = 0, maxU = W, minV = 0, maxV = H;
        var (fu, fv) = Factors(handle);
        var dragMaxU = fu == 1;
        var dragMinU = fu == 0;
        var dragMaxV = fv == 1;
        var dragMinV = fv == 0;

        if (dragMaxU) maxU = Math.Max(SnapLocal(W, cu), minU + minSide);
        if (dragMinU) minU = Math.Min(SnapLocal(0, cu), maxU - minSide);
        if (dragMaxV) maxV = Math.Max(SnapLocal(H, cv), minV + minSide);
        if (dragMinV) minV = Math.Min(SnapLocal(0, cv), maxV - minSide);

        var isCorner = fu != 0.5 && fv != 0.5;
        if (keepAspect && isCorner && W > RoomGeometryHelper.Epsilon && H > RoomGeometryHelper.Epsilon)
        {
            var aspect = W / H;
            var newW = maxU - minU;
            var newH = maxV - minV;
            if (Math.Abs(newW / W - 1) >= Math.Abs(newH / H - 1)) newH = newW / aspect;
            else newW = newH * aspect;
            if (newW < minSide)
            {
                newW = minSide;
                newH = newW / aspect;
            }
            if (newH < minSide)
            {
                newH = minSide;
                newW = newH * aspect;
            }
            if (dragMaxU) maxU = minU + newW;
            else minU = maxU - newW;
            if (dragMaxV) maxV = minV + newH;
            else minV = maxV - newH;
        }

        var newWidth = maxU - minU;
        var newHeight = maxV - minV;
        var result = new PlanPoint[outline.Count];
        for (var i = 0; i < outline.Count; i++)
        {
            var (u, v) = ToLocal(frame, outline[i]);
            var nu = W > RoomGeometryHelper.Epsilon ? minU + u / W * newWidth : u + minU;
            var nv = H > RoomGeometryHelper.Epsilon ? minV + v / H * newHeight : v + minV;
            result[i] = ToWorld(frame, nu, nv);
        }
        return result;
    }

    /// <summary>Factores <c>(u, v)</c> del asa en <c>{0, 0.5, 1}</c>.</summary>
    private static (double U, double V) Factors(ResizeHandle handle) => handle switch
    {
        ResizeHandle.N => (0.5, 0),
        ResizeHandle.NE => (1, 0),
        ResizeHandle.E => (1, 0.5),
        ResizeHandle.SE => (1, 1),
        ResizeHandle.S => (0.5, 1),
        ResizeHandle.SW => (0, 1),
        ResizeHandle.W => (0, 0.5),
        _ => (0, 0),
    };

    private static double Dot(PlanPoint a, PlanPoint b) => a.X * b.X + a.Y * b.Y;
}
