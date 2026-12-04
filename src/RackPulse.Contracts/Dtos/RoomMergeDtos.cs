namespace RackPulse.Contracts.Dtos;

// ORC-267 · Fusionar salas seleccionadas en una sola (ISiteCommandService.MergeRoomsAsync).

/// <summary>Petición de fusión de salas.</summary>
/// <param name="RoomIds">Salas a fusionar (≥ 2 distintas, de la misma planta, ninguna DEFAULT).</param>
/// <param name="TargetRoomId">Sala base que sobrevive y conserva su Id (debe estar en <paramref name="RoomIds"/>).</param>
/// <param name="Name">Nombre de la sala resultante (único en la planta, no reservado).</param>
/// <param name="Code">Código corto (≤ 32).</param>
/// <param name="Category">Categoría (≤ 64).</param>
/// <param name="Notes">Notas (≤ 1000).</param>
/// <param name="ResponsiblePerson">Responsable: nulo = conservar el de la sala base; vacío = heredar de la planta.</param>
/// <param name="TolerancePx">Tolerancia geométrica de soldadura (px; el servidor la acota a [0,01; 10]).</param>
public sealed record RoomMergeDraft(
    IReadOnlyList<RoomId> RoomIds,
    RoomId TargetRoomId,
    string Name,
    string Code,
    string Category,
    string Notes,
    string? ResponsiblePerson,
    double TolerancePx = 1.0)
{
    /// <summary>Código de error: las salas no forman un único espacio continuo.</summary>
    public const string RoomMergeDisjoint = "RoomMergeDisjoint";

    /// <summary>Código de error: la unión encierra un hueco (patio interior).</summary>
    public const string RoomMergeHoles = "RoomMergeHoles";

    /// <summary>Código de error: la unión no produce un contorno válido.</summary>
    public const string RoomMergeInvalid = "RoomMergeInvalid";
}

/// <summary>Resultado de una fusión.</summary>
/// <param name="Merged">Sala resultante (la base, con el contorno unificado).</param>
/// <param name="RemovedRoomIds">Salas absorbidas y eliminadas.</param>
/// <param name="RacksMoved">Racks reasignados a la sala resultante.</param>
/// <param name="OutletsMoved">Rosetas reasignadas.</param>
/// <param name="FurnitureMoved">Mobiliario reasignado (ORC-268).</param>
/// <param name="Overlapping">Salas no fusionadas que ya solapaban con el resultado (informativo).</param>
public sealed record RoomMergeResultDto(
    RoomDto Merged,
    IReadOnlyList<RoomId> RemovedRoomIds,
    int RacksMoved,
    int OutletsMoved,
    int FurnitureMoved,
    IReadOnlyList<RoomId> Overlapping);
