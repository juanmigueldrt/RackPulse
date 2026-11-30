namespace RackPulse.Core.Geometry;

/// <summary>
/// OPT-A1 · Búsqueda pura de huecos de U libres en un rack (extraída de <c>FloorPlanEditorViewModel</c>): sin UI ni
/// base de datos, determinista y testeable.
/// </summary>
public static class RackUnitSlots
{
    /// <summary>
    /// Primera posición libre empezando por arriba (U más alta) con <paramref name="heightU"/> unidades contiguas.
    /// Las ocupaciones fuera de <c>[1, rackHeightU]</c> se recortan al rack.
    /// </summary>
    /// <param name="rackHeightU">Altura del rack en U.</param>
    /// <param name="devices">Ocupación actual: U más baja y altura de cada equipo.</param>
    /// <param name="heightU">Unidades contiguas necesarias (≥ 1).</param>
    /// <returns>U más baja del hueco libre más alto, o nulo si no cabe.</returns>
    public static int? FirstFreeFromTop(int rackHeightU, IEnumerable<(int PositionU, int HeightU)> devices, int heightU)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (rackHeightU < 0)
        {
            return null;
        }

        var occupied = new bool[rackHeightU + 2];
        foreach (var (positionU, deviceHeightU) in devices)
        {
            for (var u = Math.Max(1, positionU); u < positionU + deviceHeightU && u <= rackHeightU; u++)
            {
                occupied[u] = true;
            }
        }

        for (var bottom = rackHeightU - heightU + 1; bottom >= 1; bottom--)
        {
            if (IsFree(occupied, bottom, heightU))
            {
                return bottom;
            }
        }

        return null;
    }

    private static bool IsFree(bool[] occupied, int bottom, int heightU)
    {
        for (var u = bottom; u < bottom + heightU; u++)
        {
            if (occupied[u])
            {
                return false;
            }
        }

        return true;
    }
}
