using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>
/// Validación de coordenadas de plano para el lienzo infinito (ORC-233). Cualquier coordenada finita, negativa o
/// positiva, es válida mientras su valor absoluto no supere <see cref="MaxAbs"/>: el tamaño de la imagen de fondo
/// ya no limita dónde se colocan racks, rosetas, salas o cables.
/// </summary>
public static class PlanCoordinates
{
    /// <summary>Valor absoluto máximo admitido (±10⁷ px): cordura numérica, no un límite del lienzo.</summary>
    public const double MaxAbs = 10_000_000;

    /// <summary>Indica si el punto tiene componentes finitas dentro de <c>[-MaxAbs, MaxAbs]</c>.</summary>
    /// <param name="p">Punto en px de plano.</param>
    /// <returns>Verdadero si es una coordenada válida.</returns>
    public static bool IsValid(PlanPoint p)
        => double.IsFinite(p.X) && double.IsFinite(p.Y) && Math.Abs(p.X) <= MaxAbs && Math.Abs(p.Y) <= MaxAbs;

    /// <summary>Indica si todos los puntos son válidos (una secuencia nula no es válida; una vacía sí).</summary>
    /// <param name="points">Puntos en px de plano.</param>
    /// <returns>Verdadero si todos cumplen <see cref="IsValid(PlanPoint)"/>.</returns>
    public static bool AreValid(IEnumerable<PlanPoint> points)
    {
        if (points is null) return false;
        foreach (var p in points)
        {
            if (!IsValid(p)) return false;
        }
        return true;
    }

    /// <summary>Sanea un punto: componentes no finitas → 0 y el resto acotado a <c>[-MaxAbs, MaxAbs]</c>.</summary>
    /// <param name="p">Punto de entrada.</param>
    /// <returns>Punto válido.</returns>
    public static PlanPoint Sanitize(PlanPoint p) => new(SanitizeComponent(p.X), SanitizeComponent(p.Y));

    private static double SanitizeComponent(double value)
        => double.IsFinite(value) ? Math.Clamp(value, -MaxAbs, MaxAbs) : 0.0;
}
