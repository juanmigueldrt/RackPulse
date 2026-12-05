namespace RackPulse.Contracts.Export;

/// <summary>
/// Documento raíz versionado del intercambio JSON de infraestructura (<c>rackpulse.infrastructure</c>, esquema 1).
/// Cada lista es una tabla de la base de datos con sus mismos IDs, ordenada por ID para que dos exportaciones del mismo
/// estado sean idénticas (salvo <see cref="ExportedAtUtc"/>). Los nombres de propiedad coinciden con los de las entidades
/// para que exportar → vaciar → importar devuelva exactamente la misma infraestructura.
/// </summary>
public sealed record InfrastructureExportPackage
{
    /// <summary>Identificador de formato.</summary>
    public const string FormatName = "rackpulse.infrastructure";

    /// <summary>Versión de esquema que escribe y entiende esta versión de RackPulse.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Identificador de formato (siempre <see cref="FormatName"/>).</summary>
    public string Format { get; init; } = FormatName;

    /// <summary>Versión del esquema.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Instante de exportación (UTC).</summary>
    public DateTimeOffset ExportedAtUtc { get; init; }

    /// <summary>Alcance.</summary>
    public InfrastructureExportScope Scope { get; init; }

    /// <summary>Rack exportado cuando <see cref="Scope"/> es <see cref="InfrastructureExportScope.SingleRack"/>.</summary>
    public Guid? SourceRackId { get; init; }

    /// <summary>Locales.</summary>
    public IReadOnlyList<SiteExportDto> Sites { get; init; } = Array.Empty<SiteExportDto>();

    /// <summary>Plantas.</summary>
    public IReadOnlyList<FloorExportDto> Floors { get; init; } = Array.Empty<FloorExportDto>();

    /// <summary>Habitaciones.</summary>
    public IReadOnlyList<RoomExportDto> Rooms { get; init; } = Array.Empty<RoomExportDto>();

    /// <summary>Mobiliario del plano (ORC-268; opcional: ausente en paquetes anteriores, sin subir <see cref="SchemaVersion"/>).</summary>
    public IReadOnlyList<FurnitureExportDto> Furniture { get; init; } = Array.Empty<FurnitureExportDto>();

    /// <summary>Paredes del plano (editor de planos v2; opcional: ausente en paquetes anteriores, sin subir <see cref="SchemaVersion"/>).</summary>
    public IReadOnlyList<FloorPlanWallExportDto> Walls { get; init; } = Array.Empty<FloorPlanWallExportDto>();

    /// <summary>Plantillas de la librería de equipos.</summary>
    public IReadOnlyList<DeviceTemplateExportDto> DeviceTemplates { get; init; } = Array.Empty<DeviceTemplateExportDto>();

    /// <summary>Puertos de las plantillas.</summary>
    public IReadOnlyList<TemplatePortExportDto> TemplatePorts { get; init; } = Array.Empty<TemplatePortExportDto>();

    /// <summary>Redes LAN/VLAN.</summary>
    public IReadOnlyList<NetworkExportDto> Networks { get; init; } = Array.Empty<NetworkExportDto>();

    /// <summary>WLAN.</summary>
    public IReadOnlyList<WlanExportDto> Wlans { get; init; } = Array.Empty<WlanExportDto>();

    /// <summary>Racks.</summary>
    public IReadOnlyList<RackExportDto> Racks { get; init; } = Array.Empty<RackExportDto>();

    /// <summary>Equipos montados.</summary>
    public IReadOnlyList<DeviceExportDto> Devices { get; init; } = Array.Empty<DeviceExportDto>();

    /// <summary>Puertos de equipo.</summary>
    public IReadOnlyList<PortExportDto> Ports { get; init; } = Array.Empty<PortExportDto>();

    /// <summary>Rosetas.</summary>
    public IReadOnlyList<OutletExportDto> Outlets { get; init; } = Array.Empty<OutletExportDto>();

    /// <summary>Equipos finales.</summary>
    public IReadOnlyList<EndpointExportDto> Endpoints { get; init; } = Array.Empty<EndpointExportDto>();

    /// <summary>Conexiones físicas.</summary>
    public IReadOnlyList<ConnectionExportDto> Connections { get; init; } = Array.Empty<ConnectionExportDto>();

    /// <summary>Tendidos de cable dibujados en los planos.</summary>
    public IReadOnlyList<CableRunExportDto> FloorPlanCables { get; init; } = Array.Empty<CableRunExportDto>();

    /// <summary>Asignaciones puerto/roseta → red en los planos.</summary>
    public IReadOnlyList<PortAssignmentExportDto> PortAssignments { get; init; } = Array.Empty<PortAssignmentExportDto>();
}

/// <summary>Vértice de plano (px).</summary>
/// <param name="X">Coordenada X.</param>
/// <param name="Y">Coordenada Y.</param>
public sealed record PlanPointExportDto(double X, double Y);

/// <summary>Local.</summary>
public sealed record SiteExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Nombre (único).</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Dirección.</summary>
    public string Address { get; init; } = string.Empty;
    /// <summary>Ciudad.</summary>
    public string City { get; init; } = string.Empty;
    /// <summary>Estado legible.</summary>
    public string Status { get; init; } = string.Empty;
    /// <summary>Latitud WGS84.</summary>
    public double Latitude { get; init; }
    /// <summary>Longitud WGS84.</summary>
    public double Longitude { get; init; }
    /// <summary>ORC-251: pin visible en el mapa. Nulo (paquetes antiguos) = <c>true</c>.</summary>
    public bool? HasLocation { get; init; }
    /// <summary>Notas.</summary>
    public string? Notes { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
    /// <summary>
    /// Categoría del local (ORC-236; clave de <c>Catalogs.SiteCategoryCatalog</c>), o nula. Opcional: los paquetes
    /// anteriores (sin la propiedad) se importan con categoría nula; <see cref="InfrastructureExportPackage.SchemaVersion"/> no cambia.
    /// </summary>
    public string? Category { get; init; }
}

/// <summary>Planta.</summary>
public sealed record FloorExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Local.</summary>
    public Guid SiteId { get; init; }
    /// <summary>Nombre.</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Nivel (único por local).</summary>
    public int Level { get; init; }
    /// <summary>Ancho del plano (px).</summary>
    public double PlanWidthPx { get; init; }
    /// <summary>Alto del plano (px).</summary>
    public double PlanHeightPx { get; init; }
    /// <summary>Escala (px/m).</summary>
    public double PxPerMeter { get; init; }
    /// <summary>Ruta local del plano de fondo, o nulo (P1).</summary>
    public string? FloorPlanImagePath { get; init; }
    /// <summary>Nombre del archivo original del plano, o nulo (P1).</summary>
    public string? FloorPlanSourceFileName { get; init; }
    /// <summary>Tipo MIME del plano, o nulo (P1).</summary>
    public string? FloorPlanMediaType { get; init; }
    /// <summary>Ancho de la imagen del plano, o nulo (P1).</summary>
    public double? FloorPlanWidthPx { get; init; }
    /// <summary>Alto de la imagen del plano, o nulo (P1).</summary>
    public double? FloorPlanHeightPx { get; init; }
    /// <summary>Código/ID de la planta, o nulo (ORC-252).</summary>
    public string? Code { get; init; }
    /// <summary>Notas de la planta, o nulo (ORC-252).</summary>
    public string? Notes { get; init; }
    /// <summary>Opacidad del plano (0..1), o nulo (ORC-252).</summary>
    public double? PlanOpacity { get; init; }
    /// <summary>Contraste del plano (0..2), o nulo (ORC-252).</summary>
    public double? PlanContrast { get; init; }
}

/// <summary>Habitación.</summary>
public sealed record RoomExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Planta.</summary>
    public Guid FloorId { get; init; }
    /// <summary>Nombre (único por planta).</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Categoría.</summary>
    public string Category { get; init; } = string.Empty;
    /// <summary>Contorno.</summary>
    public IReadOnlyList<PlanPointExportDto> Outline { get; init; } = Array.Empty<PlanPointExportDto>();
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
    /// <summary>Forma, o nulo en paquetes anteriores a P1 (se deduce del contorno).</summary>
    public Dtos.RoomShapeKind? ShapeKind { get; init; }
    /// <summary>Sala DEFAULT de la planta (P1).</summary>
    public bool IsDefault { get; init; }
    /// <summary>Código corto (ORC-268; vacío en paquetes anteriores).</summary>
    public string Code { get; init; } = string.Empty;
    /// <summary>Notas (ORC-268; vacío en paquetes anteriores).</summary>
    public string Notes { get; init; } = string.Empty;
}

/// <summary>Elemento de mobiliario del plano (ORC-268).</summary>
public sealed record FurnitureExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Planta.</summary>
    public Guid FloorId { get; init; }
    /// <summary>Sala, o nulo.</summary>
    public Guid? RoomId { get; init; }
    /// <summary>Tipo.</summary>
    public Catalogs.FurnitureKind Kind { get; init; }
    /// <summary>Etiqueta.</summary>
    public string Label { get; init; } = string.Empty;
    /// <summary>Centro X (px).</summary>
    public double X { get; init; }
    /// <summary>Centro Y (px).</summary>
    public double Y { get; init; }
    /// <summary>Ancho (px).</summary>
    public double WidthPx { get; init; }
    /// <summary>Fondo (px).</summary>
    public double DepthPx { get; init; }
    /// <summary>Giro (grados).</summary>
    public double RotationDeg { get; init; }
    /// <summary>Volteo horizontal.</summary>
    public bool FlipX { get; init; }
    /// <summary>Volteo vertical.</summary>
    public bool FlipY { get; init; }
    /// <summary>Orden Z.</summary>
    public int ZOrder { get; init; }
    /// <summary>Bloqueado.</summary>
    public bool IsLocked { get; init; }
}

/// <summary>Pared del plano (editor de planos v2).</summary>
public sealed record FloorPlanWallExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Planta.</summary>
    public Guid FloorId { get; init; }
    /// <summary>Extremo P1, X (px).</summary>
    public double X1 { get; init; }
    /// <summary>Extremo P1, Y (px).</summary>
    public double Y1 { get; init; }
    /// <summary>Extremo P2, X (px).</summary>
    public double X2 { get; init; }
    /// <summary>Extremo P2, Y (px).</summary>
    public double Y2 { get; init; }
    /// <summary>Barrido del arco (grados).</summary>
    public double SweepDeg { get; init; }
    /// <summary>Grosor (cm).</summary>
    public double ThicknessCm { get; init; }
    /// <summary>Altura (m).</summary>
    public double HeightM { get; init; }
    /// <summary>Tipo.</summary>
    public Catalogs.WallKind Kind { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
    /// <summary>Etiqueta.</summary>
    public string Label { get; init; } = string.Empty;
}

/// <summary>Plantilla de la librería de equipos.</summary>
public sealed record DeviceTemplateExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Fabricante.</summary>
    public string Vendor { get; init; } = string.Empty;
    /// <summary>Modelo.</summary>
    public string Model { get; init; } = string.Empty;
    /// <summary>Tipo.</summary>
    public DeviceKind Kind { get; init; }
    /// <summary>Altura en U.</summary>
    public int HeightU { get; init; }
    /// <summary>Fondo (mm).</summary>
    public int DepthMm { get; init; }
    /// <summary>Potencia (W).</summary>
    public int PowerWatts { get; init; }
    /// <summary>Notas.</summary>
    public string? Notes { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
}

/// <summary>Puerto de plantilla (clave: plantilla + cara + número).</summary>
public sealed record TemplatePortExportDto
{
    /// <summary>Plantilla.</summary>
    public Guid TemplateId { get; init; }
    /// <summary>Cara.</summary>
    public RackFace Face { get; init; }
    /// <summary>Número.</summary>
    public int Number { get; init; }
    /// <summary>Medio.</summary>
    public PortMedium Medium { get; init; }
    /// <summary>Fila.</summary>
    public int Row { get; init; }
    /// <summary>Columna.</summary>
    public int Column { get; init; }
    /// <summary>PoE.</summary>
    public bool PoE { get; init; }
    /// <summary>Etiqueta.</summary>
    public string? Label { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
}

/// <summary>Red LAN/VLAN.</summary>
public sealed record NetworkExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Tipo.</summary>
    public NetworkKind Kind { get; init; }
    /// <summary>Nombre.</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Etiqueta VLAN (única), o nulo.</summary>
    public int? VlanTag { get; init; }
    /// <summary>CIDR.</summary>
    public string Cidr { get; init; } = string.Empty;
    /// <summary>Puerta de enlace.</summary>
    public string? Gateway { get; init; }
    /// <summary>Token de color.</summary>
    public string ColorTokenKey { get; init; } = string.Empty;
    /// <summary>Descripción.</summary>
    public string? Description { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
}

/// <summary>WLAN.</summary>
public sealed record WlanExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>SSID (único).</summary>
    public string Ssid { get; init; } = string.Empty;
    /// <summary>Seguridad.</summary>
    public WlanSecurity Security { get; init; }
    /// <summary>Banda.</summary>
    public WlanBand Band { get; init; }
    /// <summary>Red vinculada.</summary>
    public Guid NetworkId { get; init; }
    /// <summary>Oculta.</summary>
    public bool Hidden { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
}

/// <summary>Rack.</summary>
public sealed record RackExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Nombre (único).</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Ubicación.</summary>
    public string Location { get; init; } = string.Empty;
    /// <summary>Altura en U.</summary>
    public int HeightU { get; init; }
    /// <summary>Planta, o nulo.</summary>
    public Guid? FloorId { get; init; }
    /// <summary>Centro X en el plano.</summary>
    public double? PlanX { get; init; }
    /// <summary>Centro Y en el plano.</summary>
    public double? PlanY { get; init; }
    /// <summary>Giro (grados).</summary>
    public double RotationDeg { get; init; }
    /// <summary>Ancho de huella (px).</summary>
    public double FootprintWidthPx { get; init; }
    /// <summary>Fondo de huella (px).</summary>
    public double FootprintDepthPx { get; init; }
    /// <summary>Habitación que lo contiene, o nulo (P1).</summary>
    public Guid? RoomId { get; init; }
}

/// <summary>Equipo montado.</summary>
public sealed record DeviceExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Rack.</summary>
    public Guid RackId { get; init; }
    /// <summary>Nombre (único por rack).</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Tipo.</summary>
    public DeviceKind Kind { get; init; }
    /// <summary>Modelo.</summary>
    public string Model { get; init; } = string.Empty;
    /// <summary>Unidad inferior.</summary>
    public int PositionU { get; init; }
    /// <summary>Altura en U.</summary>
    public int HeightU { get; init; }
    /// <summary>Plantilla de origen, o nulo.</summary>
    public Guid? TemplateId { get; init; }
    /// <summary>Presupuesto PoE (W).</summary>
    public int? PoeBudgetWatts { get; init; }
    /// <summary>Notas.</summary>
    public string? Notes { get; init; }
    /// <summary>Fabricante, o nulo en paquetes anteriores a P1.</summary>
    public string? Manufacturer { get; init; }
    /// <summary>Número de serie, o nulo.</summary>
    public string? SerialNumber { get; init; }
    /// <summary>Fecha de compra, o nulo.</summary>
    public DateOnly? PurchaseDate { get; init; }
    /// <summary>Fecha de puesta en servicio, o nulo.</summary>
    public DateOnly? CommissionDate { get; init; }
}

/// <summary>Puerto de equipo.</summary>
public sealed record PortExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Equipo.</summary>
    public Guid DeviceId { get; init; }
    /// <summary>Cara.</summary>
    public RackFace Face { get; init; }
    /// <summary>Número (único por equipo y cara).</summary>
    public int Number { get; init; }
    /// <summary>Etiqueta.</summary>
    public string? Label { get; init; }
    /// <summary>Medio.</summary>
    public PortMedium Medium { get; init; }
    /// <summary>Estado de enlace.</summary>
    public PortLinkState State { get; init; }
    /// <summary>Velocidad.</summary>
    public string? SpeedLabel { get; init; }
    /// <summary>VLAN de acceso.</summary>
    public string? VlanLabel { get; init; }
    /// <summary>PoE.</summary>
    public bool PoE { get; init; }
    /// <summary>Fila.</summary>
    public int Row { get; init; }
    /// <summary>Columna.</summary>
    public int Column { get; init; }
}

/// <summary>Roseta.</summary>
public sealed record OutletExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Código (único).</summary>
    public string Code { get; init; } = string.Empty;
    /// <summary>Ubicación.</summary>
    public string Location { get; init; } = string.Empty;
    /// <summary>Etiqueta.</summary>
    public string? Label { get; init; }
    /// <summary>Puesto.</summary>
    public string? Workstation { get; init; }
    /// <summary>Planta.</summary>
    public Guid? FloorId { get; init; }
    /// <summary>Habitación.</summary>
    public Guid? RoomId { get; init; }
    /// <summary>X en el plano.</summary>
    public double? PlanX { get; init; }
    /// <summary>Y en el plano.</summary>
    public double? PlanY { get; init; }
    /// <summary>Giro de la chincheta elegido por el usuario; nulo (o ausente en copias antiguas) = automático.</summary>
    public double? PinAngleDeg { get; init; }
}

/// <summary>Equipo final.</summary>
public sealed record EndpointExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Nombre (único).</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>Tipo.</summary>
    public EndpointKind Kind { get; init; }
    /// <summary>IP.</summary>
    public string? Ip { get; init; }
    /// <summary>MAC.</summary>
    public string? Mac { get; init; }
    /// <summary>Asignado a.</summary>
    public string? AssignedTo { get; init; }
    /// <summary>Consumo PoE (W).</summary>
    public double? PoeDrawWatts { get; init; }
    /// <summary>Estado.</summary>
    public string? Status { get; init; }
}

/// <summary>Conexión física.</summary>
public sealed record ConnectionExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Tipo.</summary>
    public InfrastructureConnectionKind Kind { get; init; }
    /// <summary>Puerto origen.</summary>
    public Guid? FromPortId { get; init; }
    /// <summary>Puerto destino.</summary>
    public Guid? ToPortId { get; init; }
    /// <summary>Roseta origen.</summary>
    public Guid? FromOutletId { get; init; }
    /// <summary>Roseta destino.</summary>
    public Guid? ToOutletId { get; init; }
    /// <summary>Equipo final destino.</summary>
    public Guid? ToEndpointId { get; init; }
    /// <summary>Cara.</summary>
    public RackFace? Face { get; init; }
    /// <summary>Categoría del cable.</summary>
    public string? Category { get; init; }
    /// <summary>Longitud (m).</summary>
    public double? LengthM { get; init; }
    /// <summary>Color.</summary>
    public string? Color { get; init; }
    /// <summary>Etiqueta.</summary>
    public string? Label { get; init; }
    /// <summary>Estado.</summary>
    public InfrastructureConnectionStatus Status { get; init; }
}

/// <summary>Tendido de cable en un plano.</summary>
public sealed record CableRunExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Planta.</summary>
    public Guid FloorId { get; init; }
    /// <summary>Puerto origen.</summary>
    public Guid? FromPortId { get; init; }
    /// <summary>Roseta destino.</summary>
    public Guid? ToOutletId { get; init; }
    /// <summary>Vértices.</summary>
    public IReadOnlyList<PlanPointExportDto> Vertices { get; init; } = Array.Empty<PlanPointExportDto>();
    /// <summary>Orden de la L.</summary>
    public CableBendOrder FirstBend { get; init; }
    /// <summary>Etiqueta.</summary>
    public string Label { get; init; } = string.Empty;
    /// <summary>Categoría.</summary>
    public string Category { get; init; } = string.Empty;
    /// <summary>Token de color.</summary>
    public string? ColorTokenKey { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
}

/// <summary>Asignación de red en un plano.</summary>
public sealed record PortAssignmentExportDto
{
    /// <summary>ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Planta.</summary>
    public Guid FloorId { get; init; }
    /// <summary>Puerto.</summary>
    public Guid? PortId { get; init; }
    /// <summary>Roseta.</summary>
    public Guid? OutletId { get; init; }
    /// <summary>Etiqueta.</summary>
    public string Label { get; init; } = string.Empty;
    /// <summary>Red.</summary>
    public Guid NetworkId { get; init; }
    /// <summary>X.</summary>
    public double? PlanX { get; init; }
    /// <summary>Y.</summary>
    public double? PlanY { get; init; }
    /// <summary>Inalámbrica.</summary>
    public bool IsWireless { get; init; }
    /// <summary>Orden.</summary>
    public int SortOrder { get; init; }
}
