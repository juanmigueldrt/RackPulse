using RackPulse.Contracts.Dtos;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Services;

/// <summary>Geometría de planos compartida por los servicios (mismas fórmulas que <c>MockWorkspaceStore</c>).</summary>
internal static class PlanGeometry
{
    /// <summary>Indica si un punto está dentro de un polígono (regla par-impar).</summary>
    public static bool Contains(IReadOnlyList<PlanVertex> poly, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Superficie en m² (fórmula del área de Gauss), redondeada a una decimal.</summary>
    public static double AreaM2(IReadOnlyList<PlanVertex> outline, double pxPerMeter)
    {
        if (outline.Count < 3 || pxPerMeter <= 0) return 0;
        double sum = 0;
        for (var i = 0; i < outline.Count; i++)
        {
            var a = outline[i];
            var b = outline[(i + 1) % outline.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Round(Math.Abs(sum) / 2 / (pxPerMeter * pxPerMeter), 1);
    }

    /// <summary>Habitación (de las dadas, en orden) que contiene el punto, o nulo.</summary>
    public static RoomEntity? RoomAt(IEnumerable<RoomEntity> rooms, double x, double y)
        => rooms.FirstOrDefault(r => Contains(r.Outline, x, y));

    /// <summary>Vértices persistidos → puntos de plano.</summary>
    public static IReadOnlyList<PlanPoint> ToPoints(IEnumerable<PlanVertex> vertices)
        => vertices.Select(v => new PlanPoint(v.X, v.Y)).ToArray();

    /// <summary>Puntos de plano → vértices persistidos.</summary>
    public static List<PlanVertex> ToVertices(IEnumerable<PlanPoint> points)
        => points.Select(p => new PlanVertex(p.X, p.Y)).ToList();
}
