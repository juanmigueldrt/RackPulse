using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Commands;

// ORC-237 · Copiar / duplicar salas (ISiteCommandService.CloneRoomsAsync).

/// <summary>Una copia de sala a crear.</summary>
/// <param name="SourceRoomId">Sala de origen (opcional; si se indica debe existir en la planta y no ser la DEFAULT).</param>
/// <param name="BaseName">Nombre base; el servidor calcula el nombre único final («Barra» → «Barra 2»).</param>
/// <param name="Category">Categoría de la sala.</param>
/// <param name="ShapeKind">Forma declarada (informativa; el servidor la recalcula con el contorno).</param>
/// <param name="Outline">Contorno ya colocado (≥ 3 vértices, polígono simple, coordenadas válidas).</param>
/// <param name="ResponsiblePerson">Responsable propio (nulo o vacío = hereda de la planta).</param>
public sealed record RoomCloneItem(
    RoomId? SourceRoomId,
    string BaseName,
    string Category,
    RoomShapeKind ShapeKind,
    IReadOnlyList<PlanPoint> Outline,
    string? ResponsiblePerson = null);

/// <summary>Petición de duplicado de salas.</summary>
/// <param name="Items">Copias a crear (al menos una).</param>
/// <param name="RejectOverlaps">Si es verdadero, cualquier solape es error (rollback completo); si no, aviso.</param>
/// <param name="ReassignElements">Reasignar a habitaciones los racks y rosetas de la planta con asignación obsoleta.</param>
public sealed record RoomCloneDraft(
    IReadOnlyList<RoomCloneItem> Items,
    bool RejectOverlaps = true,
    bool ReassignElements = false);

/// <summary>Resultado de <see cref="ISiteCommandService.CloneRoomsAsync"/>.</summary>
/// <param name="FloorId">Planta.</param>
/// <param name="Created">Salas creadas, en el orden de los ítems.</param>
/// <param name="OverlappingRooms">Salas (existentes o copias del lote) con las que solapan las copias (solo si se admiten solapes).</param>
public sealed record RoomCloneResultDto(
    FloorId FloorId,
    IReadOnlyList<RoomDto> Created,
    IReadOnlyList<RoomId> OverlappingRooms);
