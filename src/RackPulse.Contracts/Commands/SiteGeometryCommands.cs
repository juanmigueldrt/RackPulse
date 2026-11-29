using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Commands;

// Borradores y resultados de los comandos P1 de plano (ORC-208) y geometría de salas (ORC-212) de ISiteCommandService.

/// <summary>Plano de fondo a guardar en una planta (la UI ya ha copiado y, si era PDF, rasterizado el archivo).</summary>
/// <param name="ImagePath">Ruta local de la imagen renderizada.</param>
/// <param name="SourceFileName">Nombre del archivo original, o nulo.</param>
/// <param name="MediaType">Tipo MIME del original, o nulo.</param>
/// <param name="WidthPx">Ancho de la imagen (px), o nulo.</param>
/// <param name="HeightPx">Alto de la imagen (px), o nulo.</param>
/// <param name="FitPlanToImage">
/// Si es verdadero y hay dimensiones, el tamaño del plano (<see cref="FloorDto.PlanWidthPx"/>/<see cref="FloorDto.PlanHeightPx"/>)
/// pasa a ser el de la imagen.
/// </param>
public sealed record FloorPlanImageDraft(
    string ImagePath,
    string? SourceFileName = null,
    string? MediaType = null,
    double? WidthPx = null,
    double? HeightPx = null,
    bool FitPlanToImage = false);

/// <summary>Nueva geometría de una habitación.</summary>
/// <param name="ShapeKind">Forma.</param>
/// <param name="Rectangle">Rectángulo si <paramref name="ShapeKind"/> es <see cref="RoomShapeKind.Rectangle"/>.</param>
/// <param name="Polygon">Vértices (≥ 3) si <paramref name="ShapeKind"/> es <see cref="RoomShapeKind.Polygon"/>.</param>
/// <param name="RejectOverlaps">Si es verdadero, un solape con otra habitación es error; si no, solo aviso.</param>
/// <param name="ReassignElements">Reasignar racks y rosetas de la planta tras el cambio.</param>
public sealed record RoomGeometryDraft(
    RoomShapeKind ShapeKind,
    PlanRect? Rectangle = null,
    IReadOnlyList<PlanPoint>? Polygon = null,
    bool RejectOverlaps = false,
    bool ReassignElements = true);

/// <summary>Qué elementos recalcular en <see cref="ISiteCommandService.ReassignRoomElementsAsync"/>.</summary>
public enum RoomReassignMode
{
    /// <summary>Recalcula todos los racks y rosetas colocados por geometría (fallback a la sala DEFAULT).</summary>
    All,

    /// <summary>Solo los que no tienen habitación o apuntan a una que ya no los contiene.</summary>
    StaleOnly
}

/// <summary>Resultado de una reasignación de elementos a habitaciones.</summary>
/// <param name="FloorId">Planta.</param>
/// <param name="DefaultRoomId">Sala DEFAULT usada como fallback.</param>
/// <param name="RacksReassigned">Racks cuya habitación cambió.</param>
/// <param name="OutletsReassigned">Rosetas cuya habitación cambió.</param>
/// <param name="EndpointsAffected">Equipos finales conectados a rosetas reasignadas (siguen a su roseta).</param>
public sealed record RoomReassignmentDto(
    FloorId FloorId,
    RoomId DefaultRoomId,
    int RacksReassigned,
    int OutletsReassigned,
    int EndpointsAffected);

/// <summary>Resultado de <see cref="ISiteCommandService.UpdateRoomGeometryAsync"/>.</summary>
/// <param name="Room">Habitación guardada.</param>
/// <param name="OverlappingRooms">Habitaciones (no DEFAULT) con las que solapa.</param>
/// <param name="Reassignment">Reasignación aplicada, o nulo si no se pidió.</param>
public sealed record RoomGeometryResultDto(
    RoomDto Room,
    IReadOnlyList<RoomId> OverlappingRooms,
    RoomReassignmentDto? Reassignment);
