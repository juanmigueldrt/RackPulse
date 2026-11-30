using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Commands;

// ORC-234 · Giro libre de salas (ISiteCommandService.RotateRoomsAsync).

/// <summary>Petición de giro de una o varias salas de una planta.</summary>
/// <param name="RoomIds">Salas a girar (la DEFAULT y las salas sin contorno se ignoran).</param>
/// <param name="AngleDeg">Ángulo en grados; positivo = sentido horario en pantalla (eje Y hacia abajo).</param>
/// <param name="Pivot">Pivote; nulo = centroide común ponderado por área (<c>RoomRotationMath.GroupPivot</c>).</param>
/// <param name="RejectOverlaps">Si es verdadero, un solape con una sala no seleccionada es error (rollback); si no, aviso.</param>
/// <param name="ReassignElements">Reasignar racks y rosetas de la planta a habitaciones tras el giro.</param>
public sealed record RoomRotationDraft(
    IReadOnlyList<RoomId> RoomIds,
    double AngleDeg,
    PlanPoint? Pivot = null,
    bool RejectOverlaps = true,
    bool ReassignElements = false);

/// <summary>Resultado de <see cref="ISiteCommandService.RotateRoomsAsync"/>.</summary>
/// <param name="FloorId">Planta.</param>
/// <param name="AngleDeg">Ángulo aplicado, normalizado a <c>(-180, 180]</c>.</param>
/// <param name="Pivot">Pivote usado.</param>
/// <param name="Rooms">Salas giradas (estado final).</param>
/// <param name="RacksMoved">Racks girados con sus salas.</param>
/// <param name="OutletsMoved">Rosetas giradas con sus salas.</param>
/// <param name="AssignmentsMoved">Asignaciones de red (marcadores del plano) giradas.</param>
/// <param name="CableRunsRerouted">Tendidos de cable recalculados.</param>
/// <param name="OverlappingRooms">Salas no seleccionadas con las que solapan las salas giradas (solo si se admiten solapes).</param>
/// <param name="Reassignment">Reasignación aplicada, o nulo si no se pidió.</param>
public sealed record RoomRotationResultDto(
    FloorId FloorId,
    double AngleDeg,
    PlanPoint Pivot,
    IReadOnlyList<RoomDto> Rooms,
    int RacksMoved,
    int OutletsMoved,
    int AssignmentsMoved,
    int CableRunsRerouted,
    IReadOnlyList<RoomId> OverlappingRooms,
    RoomReassignmentDto? Reassignment);
