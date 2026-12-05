using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.FloorPlan;

namespace RackPulse.Core.Canvas;

/// <summary>
/// Límites de mundo del contenido real de un plano (ORC-233): la unión de salas, huellas de rack, rosetas, cables,
/// marco de la imagen de fondo (si la hay) y puntos extra. Admite coordenadas negativas y fuera del marco del plano
/// sin recortarlas; sirve para «Encuadrar todo» y para el límite suave del pan del lienzo infinito.
/// </summary>
public static class PlanWorldBounds
{
    /// <summary>Margen por defecto (px de mundo) alrededor de marcadores puntuales (rosetas, puntos extra).</summary>
    public const double DefaultMarkerPaddingPx = 12;

    private const double FallbackSize = 1000;

    /// <summary>Calcula los límites de mundo del contenido del plano.</summary>
    /// <param name="plan">Plano (nulo → <c>(0, 0, 1000, 1000)</c>).</param>
    /// <param name="extraPoints">Puntos adicionales (p. ej. marcadores de puertos), o nulo.</param>
    /// <param name="markerPaddingPx">Margen alrededor de marcadores puntuales (no válido → 0).</param>
    /// <returns>
    /// Rectángulo envolvente válido. Sin contenido ni imagen de fondo: <c>(0, 0, PlanWidthPx, PlanHeightPx)</c> si ambos
    /// son positivos y finitos; si no, <c>(0, 0, 1000, 1000)</c>.
    /// </returns>
    public static CanvasRect Compute(
        FloorPlanDto? plan,
        IEnumerable<PlanPoint>? extraPoints = null,
        double markerPaddingPx = DefaultMarkerPaddingPx)
    {
        double pad = double.IsFinite(markerPaddingPx) && markerPaddingPx > 0 ? markerPaddingPx : 0;
        var acc = new Accumulator();

        if (plan is not null)
        {
            foreach (var room in plan.Rooms ?? [])
            {
                if (room is null || room.IsDefault || room.Outline is null) continue;
                foreach (var p in room.Outline) acc.Add(p.X, p.Y, 0, 0);
            }

            foreach (var rack in plan.Racks ?? [])
            {
                if (rack is null) continue;
                double w = Positive(rack.WidthPx);
                double d = Positive(rack.DepthPx);
                double rad = (double.IsFinite(rack.RotationDeg) ? rack.RotationDeg : 0) * Math.PI / 180.0;
                double cos = Math.Abs(Math.Cos(rad));
                double sin = Math.Abs(Math.Sin(rad));
                double halfW = (w / 2) * cos + (d / 2) * sin;
                double halfH = (w / 2) * sin + (d / 2) * cos;
                acc.Add(rack.Position.X, rack.Position.Y, halfW, halfH);
            }

            foreach (var outlet in plan.Outlets ?? [])
            {
                if (outlet is null) continue;
                acc.Add(outlet.Position.X, outlet.Position.Y, pad, pad);
            }

            foreach (var run in plan.CableRuns ?? [])
            {
                if (run?.Vertices is null) continue;
                foreach (var v in run.Vertices) acc.Add(v.X, v.Y, 0, 0);
            }

            var ppm = plan.PxPerMeter > 0 && double.IsFinite(plan.PxPerMeter) ? plan.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;
            foreach (var wall in plan.Walls ?? [])
            {
                if (wall is null) continue;
                var b = WallGeometry.Bounds(wall.P1, wall.P2, wall.SweepDeg, WallGeometry.CmToPx(wall.ThicknessCm, ppm) / 2);
                if (!b.IsValid) continue;
                acc.Add(b.X, b.Y, 0, 0);
                acc.Add(b.X + b.Width, b.Y + b.Height, 0, 0);
            }

            if (plan.PlanImage is not null && IsPositiveFinite(plan.PlanWidthPx) && IsPositiveFinite(plan.PlanHeightPx))
            {
                acc.Add(0, 0, 0, 0);
                acc.Add(plan.PlanWidthPx, plan.PlanHeightPx, 0, 0);
            }
        }

        if (extraPoints is not null)
        {
            foreach (var p in extraPoints) acc.Add(p.X, p.Y, pad, pad);
        }

        if (acc.TryGetRect(out var rect)) return rect;

        return plan is not null && IsPositiveFinite(plan.PlanWidthPx) && IsPositiveFinite(plan.PlanHeightPx)
            ? new CanvasRect(0, 0, plan.PlanWidthPx, plan.PlanHeightPx)
            : new CanvasRect(0, 0, FallbackSize, FallbackSize);
    }

    /// <summary>Unión de dos rectángulos. Si uno no es válido devuelve el otro; si ninguno lo es, <c>default</c>.</summary>
    /// <param name="a">Primer rectángulo.</param>
    /// <param name="b">Segundo rectángulo.</param>
    /// <returns>Rectángulo envolvente.</returns>
    public static CanvasRect Union(CanvasRect a, CanvasRect b)
    {
        if (!a.IsValid) return b.IsValid ? b : default;
        if (!b.IsValid) return a;
        double minX = Math.Min(a.X, b.X);
        double minY = Math.Min(a.Y, b.Y);
        double maxX = Math.Max(a.X + a.Width, b.X + b.Width);
        double maxY = Math.Max(a.Y + a.Height, b.Y + b.Height);
        return new CanvasRect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>
    /// Rectángulo envolvente de los puntos (ignorando los no finitos), ampliado <paramref name="padding"/> por cada lado.
    /// Sin puntos devuelve <c>default</c> (no válido). Un único punto sin margen produce un rectángulo de 1×1 centrado.
    /// </summary>
    /// <param name="points">Puntos.</param>
    /// <param name="padding">Margen por lado (no válido → 0).</param>
    /// <returns>Rectángulo envolvente.</returns>
    public static CanvasRect FromPoints(IEnumerable<PlanPoint> points, double padding = 0)
    {
        double pad = double.IsFinite(padding) && padding > 0 ? padding : 0;
        var acc = new Accumulator();
        if (points is not null)
        {
            foreach (var p in points) acc.Add(p.X, p.Y, pad, pad);
        }
        return acc.TryGetRect(out var rect) ? rect : default;
    }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;

    private static double Positive(double value) => IsPositiveFinite(value) ? value : 0;

    private struct Accumulator
    {
        private double _minX, _minY, _maxX, _maxY;
        private bool _any;

        public void Add(double x, double y, double halfW, double halfH)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            double l = x - halfW, r = x + halfW, t = y - halfH, b = y + halfH;
            if (!_any)
            {
                _minX = l; _maxX = r; _minY = t; _maxY = b;
                _any = true;
                return;
            }
            if (l < _minX) _minX = l;
            if (r > _maxX) _maxX = r;
            if (t < _minY) _minY = t;
            if (b > _maxY) _maxY = b;
        }

        public readonly bool TryGetRect(out CanvasRect rect)
        {
            if (!_any)
            {
                rect = default;
                return false;
            }
            double minX = _minX, maxX = _maxX, minY = _minY, maxY = _maxY;
            // Contenido degenerado (un punto o una línea): se garantiza un tamaño mínimo de 1 px por eje.
            if (maxX - minX <= 0) { minX -= 0.5; maxX += 0.5; }
            if (maxY - minY <= 0) { minY -= 0.5; maxY += 0.5; }
            rect = new CanvasRect(minX, minY, maxX - minX, maxY - minY);
            return rect.IsValid;
        }
    }
}
