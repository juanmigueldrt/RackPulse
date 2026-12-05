namespace RackPulse.Contracts.Dtos;

/// <summary>Rack colocado en un plano de planta.</summary>
/// <param name="RackId">Identificador del rack.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="Position">Centro del rack en el plano.</param>
/// <param name="RotationDeg">Giro en grados (múltiplos de 90).</param>
/// <param name="WidthPx">Ancho de la huella en píxeles.</param>
/// <param name="DepthPx">Fondo de la huella en píxeles.</param>
/// <param name="RoomId">Habitación asignada (sala DEFAULT si no cae en ninguna), o nulo si se desconoce (P1 · ORC-212).</param>
public sealed record RackPlacementDto(
    RackId RackId,
    string RackName,
    PlanPoint Position,
    double RotationDeg,
    double WidthPx = 44,
    double DepthPx = 56,
    RoomId? RoomId = null);

/// <summary>Roseta colocada en un plano de planta.</summary>
/// <param name="OutletId">Identificador de la roseta.</param>
/// <param name="Code">Código de la roseta.</param>
/// <param name="Position">Posición en el plano.</param>
/// <param name="RoomId">Habitación que la contiene, o nulo.</param>
/// <param name="EndpointName">Equipo final conectado, o nulo.</param>
/// <param name="EndpointKind">Tipo del equipo final conectado (decide el icono de la chincheta), o nulo.</param>
/// <param name="PinAngleDeg">Giro de la chincheta elegido por el usuario (0 = cabeza arriba, horario), o nulo si es automático.</param>
public sealed record OutletPlacementDto(
    OutletId OutletId,
    string Code,
    PlanPoint Position,
    RoomId? RoomId,
    string? EndpointName = null,
    EndpointKind? EndpointKind = null,
    double? PinAngleDeg = null);

/// <summary>Tendido de cable UTP ortogonal (solo tramos horizontales y verticales).</summary>
/// <param name="Id">Identificador del tendido.</param>
/// <param name="FromPort">Puerto de origen en el rack, o nulo.</param>
/// <param name="ToOutlet">Roseta de destino, o nulo.</param>
/// <param name="Vertices">Vértices del tendido, incluidos los extremos.</param>
/// <param name="FirstBend">Orden del primer tramo de la L.</param>
/// <param name="Label">Etiqueta del cable.</param>
/// <param name="Category">Categoría del cable.</param>
/// <param name="ColorTokenKey">Clave del token de color (por VLAN), o nulo.</param>
/// <param name="Cable">
/// Conexión de cableado estructurado que representa el tendido (tipo, <c>ConnectionEntity.Color</c> y estado,
/// P2 · ORC-218), o nulo si no hay conexión registrada para su roseta (se pinta como estructurado sin color).
/// </param>
public sealed record CableRunDto(
    CableRunId Id,
    PortId? FromPort,
    OutletId? ToOutlet,
    IReadOnlyList<PlanPoint> Vertices,
    CableBendOrder FirstBend,
    string Label,
    string Category = "Cat6A",
    string? ColorTokenKey = null,
    CableVisualDto? Cable = null);

/// <summary>Plano completo de una planta, listo para pintarse.</summary>
/// <param name="FloorId">Identificador de la planta.</param>
/// <param name="SiteName">Nombre del local.</param>
/// <param name="FloorName">Nombre de la planta.</param>
/// <param name="PlanWidthPx">Ancho del plano en píxeles.</param>
/// <param name="PlanHeightPx">Alto del plano en píxeles.</param>
/// <param name="PxPerMeter">Escala en píxeles por metro.</param>
/// <param name="Rooms">Habitaciones.</param>
/// <param name="Racks">Racks colocados.</param>
/// <param name="Outlets">Rosetas colocadas.</param>
/// <param name="CableRuns">Tendidos de cable.</param>
/// <param name="PlanImage">Plano de fondo subido, o nulo (P1 · ORC-208).</param>
/// <param name="DefaultRoomId">Sala <c>DEFAULT</c> de la planta (no va en <paramref name="Rooms"/>), o nulo (P1 · ORC-212).</param>
/// <param name="Code">ID corto de la planta, o nulo (ORC-252).</param>
/// <param name="Notes">Notas de la planta, o nulo (ORC-252).</param>
/// <param name="PlanOpacity">Opacidad del plano (0..1), o nulo = por defecto (ORC-252).</param>
/// <param name="PlanContrast">Contraste del plano (0..2), o nulo = 1 (ORC-252).</param>
/// <param name="Furniture">Mobiliario de la planta ordenado por (ZOrder, Id), o nulo (ORC-268).</param>
/// <param name="Walls">Paredes de la planta ordenadas por (SortOrder, Id), o nulo (editor de planos v2).</param>
public sealed record FloorPlanDto(
    FloorId FloorId,
    string SiteName,
    string FloorName,
    double PlanWidthPx,
    double PlanHeightPx,
    double PxPerMeter,
    IReadOnlyList<RoomDto> Rooms,
    IReadOnlyList<RackPlacementDto> Racks,
    IReadOnlyList<OutletPlacementDto> Outlets,
    IReadOnlyList<CableRunDto> CableRuns,
    FloorPlanImageDto? PlanImage = null,
    RoomId? DefaultRoomId = null,
    string? Code = null,
    string? Notes = null,
    double? PlanOpacity = null,
    double? PlanContrast = null,
    IReadOnlyList<FurnitureDto>? Furniture = null,
    IReadOnlyList<FloorPlanWallDto>? Walls = null);
