using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;

namespace RackPulse.Core.Geometry;

/// <summary>Colocación propuesta para las copias de salas (ORC-237).</summary>
/// <param name="Outlines">Contornos trasladados, uno por sala de origen con contorno (mismo orden).</param>
/// <param name="Offset">Desplazamiento rígido aplicado a todas las copias.</param>
/// <param name="OverlapFree">Verdadero si ninguna copia solapa con las salas de la planta ni con otra copia.</param>
public sealed record RoomClonePlacement(IReadOnlyList<IReadOnlyList<PlanPoint>> Outlines, PlanPoint Offset, bool OverlapFree);

/// <summary>
/// Planificador puro de la posición de salas duplicadas (ORC-237): desplaza las copias ≈ 1 m en diagonal (acoplado a la
/// cuadrícula) y busca el primer hueco sin solapes. Si no hay hueco devuelve el primer desplazamiento con
/// <c>OverlapFree = false</c>, para que la UI ofrezca «Guardar con solape» o «Cancelar».
/// </summary>
public static class RoomClonePlanner
{
    /// <summary>Paso por defecto cuando ni la cuadrícula ni la escala son válidas.</summary>
    public const double DefaultOffset = 20.0;

    /// <summary>Calcula dónde colocar las copias de <paramref name="sources"/>.</summary>
    /// <param name="sources">Salas a duplicar (la DEFAULT y las salas sin contorno se ignoran).</param>
    /// <param name="floorRooms">Salas de la planta contra las que se comprueban solapes.</param>
    /// <param name="step">Paso de cuadrícula (px).</param>
    /// <param name="pxPerMeter">Escala del plano.</param>
    /// <param name="maxTries">Intentos por dirección.</param>
    /// <returns>Colocación propuesta.</returns>
    public static RoomClonePlacement PlaceCopies(IReadOnlyList<RoomDto> sources, IReadOnlyList<RoomDto> floorRooms, double step, double pxPerMeter, int maxTries = 8)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var outlines = sources.Where(r => r is not null && !r.IsDefault && r.Outline is { Count: >= 3 }).Select(r => r.Outline).ToArray();
        var others = (floorRooms ?? Array.Empty<RoomDto>()).Where(r => r is not null && !r.IsDefault && r.Outline is { Count: >= 3 }).ToArray();
        var baseOffset = BaseOffset(step, pxPerMeter);
        var tries = Math.Max(1, maxTries);

        var candidates = new List<PlanPoint>();
        for (var k = 1; k <= tries; k++) candidates.Add(new PlanPoint(k * baseOffset, k * baseOffset));
        for (var k = 1; k <= tries; k++)
        {
            candidates.Add(new PlanPoint(k * baseOffset, 0));
            candidates.Add(new PlanPoint(0, k * baseOffset));
            candidates.Add(new PlanPoint(-k * baseOffset, k * baseOffset));
            candidates.Add(new PlanPoint(k * baseOffset, -k * baseOffset));
            candidates.Add(new PlanPoint(-k * baseOffset, 0));
            candidates.Add(new PlanPoint(0, -k * baseOffset));
            candidates.Add(new PlanPoint(-k * baseOffset, -k * baseOffset));
        }

        IReadOnlyList<IReadOnlyList<PlanPoint>>? firstOutlines = null;
        var firstOffset = default(PlanPoint);
        foreach (var raw in candidates)
        {
            var offset = outlines.Length > 0 ? GridSnap.SnapTranslation(outlines[0], raw, step) : GridSnap.SnapDelta(raw, step);
            var moved = outlines.Select(o => RoomGeometryHelper.Translate(o, offset.X, offset.Y)).ToArray();
            if (firstOutlines is null)
            {
                firstOutlines = moved;
                firstOffset = offset;
            }
            if (IsFree(moved, others)) return new RoomClonePlacement(moved, offset, true);
        }
        return new RoomClonePlacement(firstOutlines ?? Array.Empty<IReadOnlyList<PlanPoint>>(), firstOffset, false);
    }

    /// <summary>Desplazamiento base: ≈ 1 m acoplado al paso (mínimo un paso).</summary>
    /// <param name="step">Paso de cuadrícula.</param>
    /// <param name="pxPerMeter">Escala.</param>
    /// <returns>Desplazamiento en px (&gt; 0).</returns>
    public static double BaseOffset(double step, double pxPerMeter)
    {
        var meter = double.IsFinite(pxPerMeter) && pxPerMeter > 0 ? pxPerMeter : DefaultOffset;
        if (!GridSnap.IsValidStep(step)) return meter;
        return Math.Max(step, GridSnap.Snap(new PlanPoint(meter, meter), step).X);
    }

    /// <summary>Indica si los contornos no solapan con las salas dadas ni entre sí.</summary>
    /// <param name="outlines">Contornos candidatos.</param>
    /// <param name="others">Salas existentes.</param>
    /// <returns>Verdadero si no hay solapes.</returns>
    public static bool IsFree(IReadOnlyList<IReadOnlyList<PlanPoint>> outlines, IReadOnlyList<RoomDto> others)
    {
        for (var i = 0; i < outlines.Count; i++)
        {
            if (RoomGeometryHelper.FindOverlaps(outlines[i], others).Count > 0) return false;
            for (var j = i + 1; j < outlines.Count; j++)
            {
                if (RoomGeometryHelper.PolygonIntersects(outlines[i], outlines[j])) return false;
            }
        }
        return true;
    }
}
