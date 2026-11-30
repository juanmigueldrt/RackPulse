using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;

namespace RackPulse.Core.Geometry;

/// <summary>
/// OPT-A1 · Lógica pura de solapes de salas compartida por el editor de planos (girar, duplicar/pegar, redimensionar y
/// editar vértices): código de error <c>RoomOverlap</c>, nombres de las salas solapadas y composición de etiquetas.
/// </summary>
public static class RoomOverlapLabels
{
    /// <summary>Código de error de solape devuelto por los comandos de salas (<c>RoomOverlap</c>).</summary>
    public const string OverlapErrorCode = "RoomOverlap";

    /// <summary>Indica si alguna incidencia es un solape de salas.</summary>
    /// <param name="errors">Incidencias del comando.</param>
    /// <returns>Verdadero si hay al menos un <c>RoomOverlap</c>.</returns>
    public static bool HasOverlap(IEnumerable<TopologyIssue> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return errors.Any(i => i.Code == OverlapErrorCode);
    }

    /// <summary>Mensajes de las incidencias <c>RoomOverlap</c>, en orden y sin filtrar duplicados.</summary>
    /// <param name="errors">Incidencias del comando.</param>
    /// <returns>Mensajes.</returns>
    public static IReadOnlyList<string> OverlapMessages(IEnumerable<TopologyIssue> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        return errors.Where(i => i.Code == OverlapErrorCode).Select(i => i.Message).ToArray();
    }

    /// <summary>Nombres entre comillas latinas unidos por <paramref name="separator"/> («A», «B»).</summary>
    /// <param name="names">Nombres.</param>
    /// <param name="separator">Separador.</param>
    /// <returns>Texto.</returns>
    public static string QuoteJoin(IEnumerable<string> names, string separator = ", ")
    {
        ArgumentNullException.ThrowIfNull(names);
        return string.Join(separator, names.Select(n => $"«{n}»"));
    }

    /// <summary>Une dos fragmentos de detalle con « · », omitiendo los vacíos.</summary>
    /// <param name="a">Primer fragmento.</param>
    /// <param name="b">Segundo fragmento.</param>
    /// <returns>Texto unido.</returns>
    public static string JoinDetail(string a, string b) =>
        string.IsNullOrWhiteSpace(a) ? b : string.IsNullOrWhiteSpace(b) ? a : $"{a} · {b}";

    /// <summary>Nombres (distintos, en orden de aparición) de las salas de <paramref name="others"/> que solapan con algún contorno.</summary>
    /// <param name="outlines">Contornos candidatos.</param>
    /// <param name="others">Salas existentes.</param>
    /// <returns>Nombres.</returns>
    public static IReadOnlyList<string> OverlappingRoomNames(IEnumerable<IReadOnlyList<PlanPoint>> outlines, IReadOnlyCollection<RoomDto> others)
    {
        ArgumentNullException.ThrowIfNull(outlines);
        ArgumentNullException.ThrowIfNull(others);
        return outlines
            .SelectMany(o => RoomGeometryHelper.FindOverlaps(o, others))
            .Select(r => r.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Nombres de las salas no seleccionadas (no DEFAULT, con contorno) con las que solaparían las salas
    /// <paramref name="ids"/> tras girarlas <paramref name="angleDeg"/> grados alrededor de <paramref name="pivot"/>.
    /// </summary>
    /// <param name="plan">Plano.</param>
    /// <param name="ids">Salas que giran.</param>
    /// <param name="angleDeg">Ángulo en grados.</param>
    /// <param name="pivot">Pivote.</param>
    /// <returns>Nombres distintos.</returns>
    public static IReadOnlyList<string> PredictRotationOverlapNames(FloorPlanDto plan, IReadOnlyCollection<RoomId> ids, double angleDeg, PlanPoint pivot)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(ids);
        var selected = ids.ToHashSet();
        var preview = RoomRotationPlanner.Preview(plan, ids, angleDeg, pivot);
        var others = plan.Rooms.Where(r => !r.IsDefault && !selected.Contains(r.Id) && r.Outline.Count >= 3).ToArray();
        return OverlappingRoomNames(
            preview.Rooms.Where(r => selected.Contains(r.Id) && !r.IsDefault && r.Outline.Count >= 3).Select(r => r.Outline),
            others);
    }
}
