namespace RackPulse.Contracts.Dtos;

/// <summary>Fila de la pestaña Pisos de Recursos.</summary>
/// <param name="Id">Identificador de la planta.</param>
/// <param name="SiteId">Local.</param>
/// <param name="SiteName">Nombre del local.</param>
/// <param name="Name">Nombre de la planta.</param>
/// <param name="Level">Nivel.</param>
/// <param name="RoomCount">Número de habitaciones.</param>
/// <param name="RackCount">Número de racks.</param>
/// <param name="OutletCount">Número de rosetas.</param>
/// <param name="AreaM2">Superficie de las habitaciones en m².</param>
/// <param name="ResponsiblePerson">Persona responsable de la planta (P3 · ORC-228), o nulo.</param>
public sealed record FloorRowDto(
    FloorId Id,
    SiteId SiteId,
    string SiteName,
    string Name,
    int Level,
    int RoomCount,
    int RackCount,
    int OutletCount,
    double AreaM2,
    string? ResponsiblePerson = null);

/// <summary>Fila de la pestaña Habitaciones de Recursos.</summary>
/// <param name="Id">Identificador de la habitación.</param>
/// <param name="FloorId">Planta.</param>
/// <param name="SiteName">Nombre del local.</param>
/// <param name="FloorName">Nombre de la planta.</param>
/// <param name="Name">Nombre de la habitación.</param>
/// <param name="Category">Categoría.</param>
/// <param name="AreaM2">Superficie en m².</param>
/// <param name="OutletCount">Número de rosetas.</param>
/// <param name="RackCount">Número de racks.</param>
/// <param name="ResponsiblePerson">Persona responsable propia (P3 · ORC-228), o nulo.</param>
/// <param name="EffectiveResponsiblePerson">Responsable efectivo (propio o heredado de la planta), o nulo.</param>
public sealed record RoomRowDto(
    RoomId Id,
    FloorId FloorId,
    string SiteName,
    string FloorName,
    string Name,
    string Category,
    double AreaM2,
    int OutletCount,
    int RackCount,
    string? ResponsiblePerson = null,
    string? EffectiveResponsiblePerson = null);

/// <summary>Fila de la pestaña Dispositivos de Recursos.</summary>
/// <param name="Id">Identificador del equipo.</param>
/// <param name="Code">Código corto (por ejemplo «SW01»).</param>
/// <param name="Name">Nombre del equipo.</param>
/// <param name="Kind">Tipo de equipo.</param>
/// <param name="Model">Modelo.</param>
/// <param name="SiteName">Nombre del local.</param>
/// <param name="FloorName">Nombre de la planta.</param>
/// <param name="RoomName">Nombre de la habitación.</param>
/// <param name="RackId">Rack donde está montado.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="PositionU">Unidad más baja.</param>
/// <param name="HeightU">Altura en U.</param>
/// <param name="PortCount">Número de puertos frontales.</param>
/// <param name="UsedPorts">Número de puertos frontales en uso.</param>
/// <param name="Manufacturer">Fabricante (P1 · ORC-211).</param>
/// <param name="SerialNumber">Número de serie, o nulo.</param>
/// <param name="PurchaseDate">Fecha de compra, o nulo.</param>
/// <param name="CommissionDate">Fecha de puesta en servicio, o nulo.</param>
/// <param name="ResponsiblePerson">Persona responsable propia (P3 · ORC-228), o nulo.</param>
/// <param name="EffectiveResponsiblePerson">Responsable efectivo (propio o heredado de la planta), o nulo.</param>
/// <param name="Tags">Etiquetas del equipo (ORC-259), o nulo si la consulta no las informa.</param>
public sealed record DeviceRowDto(
    DeviceId Id,
    string Code,
    string Name,
    DeviceKind Kind,
    string Model,
    string SiteName,
    string FloorName,
    string RoomName,
    RackId RackId,
    string RackName,
    int PositionU,
    int HeightU,
    int PortCount,
    int UsedPorts,
    string Manufacturer = "",
    string? SerialNumber = null,
    DateOnly? PurchaseDate = null,
    DateOnly? CommissionDate = null,
    string? ResponsiblePerson = null,
    string? EffectiveResponsiblePerson = null,
    IReadOnlyList<Tags.TagRefDto>? Tags = null);

/// <summary>Fila de la pestaña Puertos de Recursos.</summary>
/// <param name="Id">Identificador del puerto.</param>
/// <param name="DeviceId">Equipo.</param>
/// <param name="DeviceName">Nombre del equipo.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="Number">Número del puerto.</param>
/// <param name="Medium">Medio físico.</param>
/// <param name="State">Estado de enlace.</param>
/// <param name="SpeedLabel">Velocidad, o nulo.</param>
/// <param name="VlanLabel">VLAN, o nulo.</param>
/// <param name="PoE">Indica si da PoE.</param>
/// <param name="ConnectedTo">Extremo conectado resuelto, o nulo.</param>
public sealed record PortRowDto(
    PortId Id,
    DeviceId DeviceId,
    string DeviceName,
    string RackName,
    int Number,
    PortMedium Medium,
    PortLinkState State,
    string? SpeedLabel,
    string? VlanLabel,
    bool PoE,
    string? ConnectedTo);

/// <summary>Fila de la pestaña Conexiones de Recursos (cadena física de un puerto activo).</summary>
/// <param name="OriginPortId">Puerto de origen.</param>
/// <param name="Origin">Origen legible (equipo y puerto).</param>
/// <param name="PatchPanel">Panel y puerto, o nulo.</param>
/// <param name="Outlet">Roseta, o nulo.</param>
/// <param name="Destination">Equipo final o equipo enlazado, o nulo.</param>
/// <param name="Completeness">Completitud de la cadena.</param>
/// <param name="StatusLabel">Estado legible.</param>
/// <param name="Vlan">VLAN, o nulo.</param>
/// <param name="Speed">Velocidad, o nulo.</param>
public sealed record ConnectionRowDto(
    PortId OriginPortId,
    string Origin,
    string? PatchPanel,
    string? Outlet,
    string? Destination,
    TraceCompleteness Completeness,
    string StatusLabel,
    string? Vlan,
    string? Speed);
