using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Hierarchy;

// P3 · ORC-223 — Mover sala → otra planta, planta → otro sitio, sitio → otra organización.
// Servicio separado de ISiteCommandService para no tocar SqliteWorkspaceCommandService en paralelo con otras tareas.
// Reglas comunes de la implementación (SqliteHierarchyMoveService):
//  - Permisos con PermissionGate: Permission.EditRacks sobre el ORIGEN y sobre el DESTINO
//    (ResourceScopeTarget.Of(...)); mover un sitio de organización exige además Permission.ManageUsers.
//  - Sala reservada DEFAULT (RoomEntity.IsDefault): nunca se mueve → HierarchyMoveErrorCode.ReservedDefaultRoom. La planta
//    destino conserva su propia sala DEFAULT; la planta origen también.
//  - Nombres únicos: sala única por (FloorId, Name) y planta única por (SiteId, Level) → CommandErrorCode.Conflict
//    (salvo que HierarchyMoveOptions.Rename/NewLevel lo resuelvan).
//  - Coordenadas/elementos del plano según PlanElementPolicy (ver enum). Tendidos (CableRuns) y asignaciones
//    (PortAssignments) son por planta: al mover una SALA se re-parentan a la planta destino los racks/rosetas de la
//    sala; los tendidos que crucen plantas se borran (se informa en el resultado).
//  - Sin ciclos ni no-ops: mover al padre actual → CommandErrorCode.InvalidInput.
//  - Tras el cambio: Actividad con ActivityRecorder e invalidación del grafo de trazabilidad
//    (ITraceabilityGraphService.Invalidate / IPortTraceInvalidationSource) y RoomAssignment en ambas plantas.
//  - DryRun = verdadero: valida y calcula el impacto sin persistir.

/// <summary>Qué hacer con las coordenadas de plano de los elementos que cambian de planta.</summary>
public enum PlanElementPolicy
{
    /// <summary>Conservar X/Y tal cual (recortadas al tamaño del plano destino si se salen).</summary>
    KeepCoordinates,

    /// <summary>Escalar proporcionalmente al tamaño del plano destino.</summary>
    ScaleToTargetPlan,

    /// <summary>Retirar del plano (racks y rosetas quedan sin colocar; se borran sus tendidos).</summary>
    Unplace
}

/// <summary>Opciones de un movimiento.</summary>
/// <param name="Policy">Política de coordenadas.</param>
/// <param name="DryRun">Solo validar y calcular el impacto.</param>
/// <param name="Rename">Nuevo nombre si choca en el destino, o nulo.</param>
/// <param name="NewLevel">Nuevo nivel para una planta si choca en el sitio destino, o nulo.</param>
public sealed record HierarchyMoveOptions(
    PlanElementPolicy Policy = PlanElementPolicy.KeepCoordinates,
    bool DryRun = false,
    string? Rename = null,
    int? NewLevel = null)
{
    /// <summary>Opciones por defecto.</summary>
    public static HierarchyMoveOptions Default { get; } = new();
}

/// <summary>Tipo de elemento movido.</summary>
public enum HierarchyMoveKind
{
    /// <summary>Sala → planta.</summary>
    RoomToFloor,

    /// <summary>Planta → sitio.</summary>
    FloorToSite,

    /// <summary>Sitio → organización.</summary>
    SiteToOrganization,

    /// <summary>Rack → sala (y su planta).</summary>
    RackToRoom,

    /// <summary>Roseta → sala (y su planta).</summary>
    OutletToRoom,

    /// <summary>Equipo montado → otro rack / U.</summary>
    DeviceToRack,

    /// <summary>Proyecto → otra organización.</summary>
    ProjectToOrganization
}

/// <summary>Impacto de un movimiento.</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="MovedId">Elemento movido.</param>
/// <param name="FromParentId">Padre anterior.</param>
/// <param name="ToParentId">Padre nuevo.</param>
/// <param name="RacksAffected">Racks re-parentados.</param>
/// <param name="OutletsAffected">Rosetas re-parentadas.</param>
/// <param name="EndpointsAffected">Equipos finales afectados.</param>
/// <param name="CableRunsRemoved">Tendidos borrados por cruzar plantas.</param>
/// <param name="AssignmentsMoved">Asignaciones de red movidas.</param>
/// <param name="ElementsUnplaced">Elementos retirados del plano.</param>
/// <param name="Applied">Falso si fue un <see cref="HierarchyMoveOptions.DryRun"/>.</param>
public sealed record HierarchyMoveResultDto(
    HierarchyMoveKind Kind,
    Guid MovedId,
    Guid FromParentId,
    Guid ToParentId,
    int RacksAffected,
    int OutletsAffected,
    int EndpointsAffected,
    int CableRunsRemoved,
    int AssignmentsMoved,
    int ElementsUnplaced,
    bool Applied);

/// <summary>Códigos de error propios de los movimientos.</summary>
public static class HierarchyMoveErrorCode
{
    /// <summary>La sala DEFAULT no se puede mover.</summary>
    public const string ReservedDefaultRoom = nameof(ReservedDefaultRoom);

    /// <summary>El destino es el padre actual.</summary>
    public const string SameParent = nameof(SameParent);

    /// <summary>Origen y destino pertenecen a organizaciones distintas.</summary>
    public const string CrossOrganization = nameof(CrossOrganization);

    /// <summary>El equipo no cabe en el rack destino (fuera de rango de U).</summary>
    public const string OutOfRackRange = nameof(OutOfRackRange);
}

/// <summary>Movimientos de jerarquía. Nunca lanza por errores de negocio.</summary>
public interface IHierarchyMoveService
{
    /// <summary>Mueve una sala (no DEFAULT) a otra planta.</summary>
    /// <param name="roomId">Sala.</param>
    /// <param name="targetFloorId">Planta destino.</param>
    /// <param name="options">Opciones, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveRoomToFloorAsync(RoomId roomId, FloorId targetFloorId, HierarchyMoveOptions? options = null, CancellationToken ct = default);

    /// <summary>Mueve una planta (con sus salas, racks, rosetas, tendidos y asignaciones) a otro sitio.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="targetSiteId">Sitio destino.</param>
    /// <param name="options">Opciones, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveFloorToSiteAsync(FloorId floorId, SiteId targetSiteId, HierarchyMoveOptions? options = null, CancellationToken ct = default);

    /// <summary>Mueve un sitio a otra organización (las coordenadas no cambian; los proyectos vinculados se conservan).</summary>
    /// <param name="siteId">Sitio.</param>
    /// <param name="targetOrganizationId">Organización destino.</param>
    /// <param name="options">Opciones, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveSiteToOrganizationAsync(SiteId siteId, OrganizationId targetOrganizationId, HierarchyMoveOptions? options = null, CancellationToken ct = default);

    // ORC-255 — mover elementos de inventario. Mismas reglas: PermissionGate (EditRacks sobre origen y destino),
    // origen y destino en la misma organización (y la del origen dentro de la organización activa), Actividad y
    // invalidación del grafo. Un equipo final (endpoint) no tiene sala propia: se traspasa moviendo su roseta.

    /// <summary>Mueve un rack a otra sala (y a su planta). Si cambia de planta se limpia su posición en el plano anterior.</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="targetRoomId">Sala destino.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveRackToRoomAsync(RackId rackId, RoomId targetRoomId, CancellationToken ct = default);

    /// <summary>Mueve una roseta a otra sala (y a su planta). Si cambia de planta se limpia su posición en el plano anterior.</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="targetRoomId">Sala destino.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveOutletToRoomAsync(OutletId outletId, RoomId targetRoomId, CancellationToken ct = default);

    /// <summary>Mueve un equipo a otro rack y U inicial. Rechaza rangos fuera del rack y colisiones de U.</summary>
    /// <param name="deviceId">Equipo.</param>
    /// <param name="targetRackId">Rack destino (puede ser el mismo).</param>
    /// <param name="targetStartU">U más baja que ocupará.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveDeviceToRackAsync(DeviceId deviceId, RackId targetRackId, int targetStartU, CancellationToken ct = default);

    /// <summary>
    /// Reasigna un proyecto a otra organización. Los vínculos con locales y racks de otra organización se retiran
    /// (se informan en <see cref="HierarchyMoveResultDto.ElementsUnplaced"/>). Requiere <c>ManageUsers</c>.
    /// </summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="targetOrganizationId">Organización destino.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Impacto.</returns>
    Task<CommandResult<HierarchyMoveResultDto>> MoveProjectToOrganizationAsync(ProjectId projectId, OrganizationId targetOrganizationId, CancellationToken ct = default);
}
