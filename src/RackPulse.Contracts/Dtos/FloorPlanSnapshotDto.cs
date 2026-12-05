namespace RackPulse.Contracts.Dtos;

// ORC-238 · Instantánea completa del plano de una planta para Deshacer/Rehacer transaccional.

/// <summary>
/// Estado del plano de una planta (salas, racks y rosetas colocados, asignaciones y tendidos de cable) con todos los
/// campos necesarios para restaurarlo exactamente con <c>ISiteCommandService.RestoreFloorPlanSnapshotAsync</c>.
/// </summary>
/// <param name="FloorId">Planta.</param>
/// <param name="Rooms">Salas (incluida la DEFAULT, que nunca se borra ni se sobrescribe al restaurar).</param>
/// <param name="Racks">Racks colocados en la planta.</param>
/// <param name="Outlets">Rosetas colocadas en la planta.</param>
/// <param name="Assignments">Asignaciones de red mostradas en el plano de la planta.</param>
/// <param name="CableRuns">Tendidos de cable de la planta.</param>
/// <param name="Furniture">Mobiliario de la planta (ORC-268), o nulo si no hay.</param>
/// <param name="Walls">Paredes de la planta (editor de planos v2), o nulo si no hay.</param>
public sealed record FloorPlanSnapshotDto(
    FloorId FloorId,
    IReadOnlyList<RoomSnapshotDto> Rooms,
    IReadOnlyList<RackPlanSnapshotDto> Racks,
    IReadOnlyList<OutletPlanSnapshotDto> Outlets,
    IReadOnlyList<AssignmentPlanSnapshotDto> Assignments,
    IReadOnlyList<CableRunSnapshotDto> CableRuns,
    IReadOnlyList<FurniturePlanSnapshotDto>? Furniture = null,
    IReadOnlyList<WallPlanSnapshotDto>? Walls = null);

/// <summary>Sala dentro de una instantánea del plano.</summary>
/// <param name="Id">Sala.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Category">Categoría.</param>
/// <param name="ShapeKind">Forma.</param>
/// <param name="Outline">Contorno (vacío en la DEFAULT).</param>
/// <param name="SortOrder">Orden de presentación.</param>
/// <param name="IsDefault">Sala DEFAULT.</param>
/// <param name="ResponsiblePerson">Responsable propio, o nulo para heredar.</param>
/// <param name="Code">Código corto de la sala (vacío = sin código).</param>
/// <param name="Notes">Notas de la sala (vacío = sin notas).</param>
public sealed record RoomSnapshotDto(
    RoomId Id,
    string Name,
    string Category,
    RoomShapeKind ShapeKind,
    IReadOnlyList<PlanPoint> Outline,
    int SortOrder,
    bool IsDefault,
    string? ResponsiblePerson,
    string Code = "",
    string Notes = "");

/// <summary>Colocación de un rack dentro de una instantánea del plano.</summary>
/// <param name="RackId">Rack.</param>
/// <param name="FloorId">Planta, o nulo si no está colocado.</param>
/// <param name="PlanX">Centro X, o nulo.</param>
/// <param name="PlanY">Centro Y, o nulo.</param>
/// <param name="RotationDeg">Giro en grados.</param>
/// <param name="RoomId">Sala, o nulo.</param>
public sealed record RackPlanSnapshotDto(
    RackId RackId,
    FloorId? FloorId,
    double? PlanX,
    double? PlanY,
    double RotationDeg,
    RoomId? RoomId);

/// <summary>Colocación de una roseta dentro de una instantánea del plano.</summary>
/// <param name="OutletId">Roseta.</param>
/// <param name="FloorId">Planta, o nulo si no está colocada.</param>
/// <param name="PlanX">Posición X, o nulo.</param>
/// <param name="PlanY">Posición Y, o nulo.</param>
/// <param name="RoomId">Sala, o nulo.</param>
/// <param name="PinAngleDeg">Giro de la chincheta, o nulo si es automático.</param>
public sealed record OutletPlanSnapshotDto(
    OutletId OutletId,
    FloorId? FloorId,
    double? PlanX,
    double? PlanY,
    RoomId? RoomId,
    double? PinAngleDeg = null);

/// <summary>Posición de una asignación de red en el plano.</summary>
/// <param name="Id">Asignación.</param>
/// <param name="PlanX">Posición X, o nulo.</param>
/// <param name="PlanY">Posición Y, o nulo.</param>
public sealed record AssignmentPlanSnapshotDto(Guid Id, double? PlanX, double? PlanY);

/// <summary>Tendido de cable dentro de una instantánea del plano.</summary>
/// <param name="Id">Tendido.</param>
/// <param name="FromPortId">Puerto de origen, o nulo.</param>
/// <param name="ToOutletId">Roseta de destino, o nulo.</param>
/// <param name="Vertices">Vértices (incluidos los extremos).</param>
/// <param name="FirstBend">Orden del primer tramo.</param>
/// <param name="Label">Etiqueta.</param>
/// <param name="Category">Categoría del cable.</param>
/// <param name="ColorTokenKey">Token de color, o nulo.</param>
/// <param name="SortOrder">Orden de presentación.</param>
public sealed record CableRunSnapshotDto(
    CableRunId Id,
    PortId? FromPortId,
    OutletId? ToOutletId,
    IReadOnlyList<PlanPoint> Vertices,
    CableBendOrder FirstBend,
    string Label,
    string Category,
    string? ColorTokenKey,
    int SortOrder);

/// <summary>Elemento de mobiliario dentro de una instantánea del plano (ORC-268).</summary>
/// <param name="Id">Elemento.</param>
/// <param name="RoomId">Sala, o nulo.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="Label">Etiqueta.</param>
/// <param name="X">Centro X.</param>
/// <param name="Y">Centro Y.</param>
/// <param name="WidthPx">Ancho en px.</param>
/// <param name="DepthPx">Fondo en px.</param>
/// <param name="RotationDeg">Giro en grados.</param>
/// <param name="FlipX">Volteo horizontal.</param>
/// <param name="FlipY">Volteo vertical.</param>
/// <param name="ZOrder">Orden Z.</param>
/// <param name="IsLocked">Bloqueado.</param>
public sealed record FurniturePlanSnapshotDto(
    FurnitureId Id,
    RoomId? RoomId,
    RackPulse.Contracts.Catalogs.FurnitureKind Kind,
    string Label,
    double X,
    double Y,
    double WidthPx,
    double DepthPx,
    double RotationDeg,
    bool FlipX,
    bool FlipY,
    int ZOrder,
    bool IsLocked);

/// <summary>Pared dentro de una instantánea del plano.</summary>
/// <param name="Id">Pared.</param>
/// <param name="X1">Extremo P1, X (px).</param>
/// <param name="Y1">Extremo P1, Y (px).</param>
/// <param name="X2">Extremo P2, X (px).</param>
/// <param name="Y2">Extremo P2, Y (px).</param>
/// <param name="SweepDeg">Barrido del arco en grados.</param>
/// <param name="ThicknessCm">Grosor en cm.</param>
/// <param name="HeightM">Altura en metros.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="SortOrder">Orden.</param>
/// <param name="Label">Etiqueta.</param>
public sealed record WallPlanSnapshotDto(
    FloorPlanWallId Id,
    double X1,
    double Y1,
    double X2,
    double Y2,
    double SweepDeg,
    double ThicknessCm,
    double HeightM,
    RackPulse.Contracts.Catalogs.WallKind Kind,
    int SortOrder,
    string Label);
