using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;

namespace RackPulse.Contracts.Commands;

// =====================================================================================================
// Racks
// =====================================================================================================

/// <summary>Alta de un rack.</summary>
/// <param name="Name">Nombre único (p. ej. «RACK-CPD-02»).</param>
/// <param name="Location">Ubicación legible.</param>
/// <param name="HeightU">Altura en U (1–60).</param>
/// <param name="FloorId">Planta donde colocarlo en el plano, o nulo para dejarlo sin colocar.</param>
/// <param name="PlanPosition">Centro en el plano (px); obligatorio si se indica <paramref name="FloorId"/>.</param>
/// <param name="RotationDeg">Giro en grados (múltiplos de 90).</param>
public sealed record CreateRackCommand(
    string Name,
    string Location,
    int HeightU,
    FloorId? FloorId = null,
    PlanPoint? PlanPosition = null,
    double RotationDeg = 0);

/// <summary>Edición de los datos de un rack (la colocación en el plano va por <see cref="ISiteCommandService"/>).</summary>
/// <param name="RackId">Rack.</param>
/// <param name="Name">Nombre único.</param>
/// <param name="Location">Ubicación legible.</param>
/// <param name="HeightU">Altura en U; no puede dejar fuera ningún equipo montado.</param>
public sealed record UpdateRackCommand(RackId RackId, string Name, string Location, int HeightU);

// =====================================================================================================
// Equipos y puertos
// =====================================================================================================

/// <summary>Perfil de puertos que se generan automáticamente al dar de alta un equipo sin plantilla.</summary>
public enum DevicePortProfile
{
    /// <summary>Según tipo y altura: switch 24p (48p si es 2U), patch panel 24p 1U / 48p 2U, router, servidor, SAI…</summary>
    Auto,

    /// <summary>Switch 24 RJ45 + 4 SFP+.</summary>
    Switch24,

    /// <summary>Switch 48 RJ45 + 4 SFP+.</summary>
    Switch48,

    /// <summary>Patch panel 24 puertos (frontal RJ45 + regleta trasera).</summary>
    PatchPanel24,

    /// <summary>Patch panel 48 puertos (frontal RJ45 + regleta trasera).</summary>
    PatchPanel48,

    /// <summary>Router: 1 WAN + 7 LAN RJ45 + 2 SFP+.</summary>
    Router,

    /// <summary>Firewall: 1 WAN + 7 LAN RJ45 + 2 SFP+.</summary>
    Firewall,

    /// <summary>Servidor: trasera con gestión (iDRAC/iLO), 2 RJ45 y 2 SFP+.</summary>
    Server,

    /// <summary>SAI: un puerto RJ45 de gestión trasero.</summary>
    Ups,

    /// <summary>Sin puertos (accesorio, bandeja…).</summary>
    None
}

/// <summary>Alta de un equipo en un rack. Si hay plantilla se usan su tipo, altura, modelo y puertos.</summary>
/// <param name="RackId">Rack destino.</param>
/// <param name="Kind">Tipo de equipo (ignorado si hay plantilla).</param>
/// <param name="PositionU">Unidad más baja ocupada (U1 es la inferior).</param>
/// <param name="HeightU">Altura en U (ignorada si hay plantilla).</param>
/// <param name="Name">Nombre único en el rack, o nulo/vacío para generarlo («SW-CPD-01-03»).</param>
/// <param name="Model">Modelo legible, o nulo para uno genérico.</param>
/// <param name="TemplateId">Plantilla de la librería, o nulo.</param>
/// <param name="PortProfile">Perfil de puertos si no hay plantilla.</param>
/// <param name="Rj45Count">Número de puertos RJ45 frontales (sobrescribe el perfil), o nulo.</param>
/// <param name="SfpCount">Número de puertos SFP+ (sobrescribe el perfil), o nulo.</param>
/// <param name="PoE">Indica si los RJ45 de acceso suministran PoE (switches).</param>
/// <param name="PoeBudgetWatts">Presupuesto PoE total, o nulo.</param>
/// <param name="Notes">Notas, o nulo.</param>
/// <param name="Inventory">
/// Inventario (fabricante, n.º de serie, compra, puesta en servicio), o nulo. Si es nulo y hay plantilla, el fabricante
/// se toma de <see cref="Dtos.DeviceTemplateDto.Vendor"/> (P1 · ORC-211).
/// </param>
/// <param name="ResponsiblePerson">Persona responsable (P3 · ORC-228), o nulo/vacío para heredar de la planta del rack.</param>
/// <param name="ManagementIp">IP de gestión (ORC-258), o nulo/vacío si no tiene.</param>
/// <param name="SnmpProfileId">Perfil SNMP (ORC-258), o nulo.</param>
public sealed record CreateDeviceCommand(
    RackId RackId,
    DeviceKind Kind,
    int PositionU,
    int HeightU = 1,
    string? Name = null,
    string? Model = null,
    DeviceTemplateId? TemplateId = null,
    DevicePortProfile PortProfile = DevicePortProfile.Auto,
    int? Rj45Count = null,
    int? SfpCount = null,
    bool PoE = false,
    int? PoeBudgetWatts = null,
    string? Notes = null,
    Dtos.DeviceInventoryDto? Inventory = null,
    string? ResponsiblePerson = null,
    string? ManagementIp = null,
    Guid? SnmpProfileId = null);

/// <summary>Edición de un equipo (datos y posición). Valida solapamiento de U y límites del rack.</summary>
/// <param name="DeviceId">Equipo.</param>
/// <param name="Name">Nombre único en el rack.</param>
/// <param name="Model">Modelo.</param>
/// <param name="PositionU">Unidad más baja.</param>
/// <param name="HeightU">Altura en U.</param>
/// <param name="TargetRackId">Rack destino si se cambia de rack, o nulo para el actual.</param>
/// <param name="PoeBudgetWatts">Presupuesto PoE, o nulo.</param>
/// <param name="Notes">Notas, o nulo.</param>
/// <param name="Inventory">Inventario completo a guardar, o nulo para conservar el actual (P1 · ORC-211).</param>
/// <param name="ResponsiblePerson">Persona responsable (P3 · ORC-228): nulo = conservar la actual; vacío = quitarla.</param>
/// <param name="ManagementIp">IP de gestión (ORC-258): nulo = conservar; vacío = quitarla.</param>
/// <param name="SnmpProfileId">Perfil SNMP (ORC-258): nulo = conservar (salvo <paramref name="ClearSnmpProfile"/>).</param>
/// <param name="ClearSnmpProfile">Quita el perfil SNMP del equipo.</param>
public sealed record UpdateDeviceCommand(
    DeviceId DeviceId,
    string Name,
    string Model,
    int PositionU,
    int HeightU,
    RackId? TargetRackId = null,
    int? PoeBudgetWatts = null,
    string? Notes = null,
    Dtos.DeviceInventoryDto? Inventory = null,
    string? ResponsiblePerson = null,
    string? ManagementIp = null,
    Guid? SnmpProfileId = null,
    bool ClearSnmpProfile = false);

/// <summary>Edición de un puerto desde el panel de propiedades o el clic derecho en el rack.</summary>
/// <param name="PortId">Puerto.</param>
/// <param name="Label">Etiqueta, o nulo para quitarla.</param>
/// <param name="VlanLabel">VLAN legible («VLAN 20»), o nulo.</param>
/// <param name="PoE">Indica si suministra PoE.</param>
/// <param name="SpeedLabel">Velocidad («1GbE», «10GbE SFP+»), o nulo.</param>
/// <param name="State">Solo <c>Disabled</c> deshabilita el puerto y cualquier otro valor lo habilita (ORC-271: el resto del estado se deriva del cableado); nulo conserva el actual.</param>
public sealed record UpdatePortCommand(
    PortId PortId,
    string? Label,
    string? VlanLabel,
    bool PoE,
    string? SpeedLabel,
    PortLinkState? State = null);

// =====================================================================================================
// Rosetas y equipos finales
// =====================================================================================================

/// <summary>Datos de una roseta (alta y edición).</summary>
/// <param name="Code">Código impreso, único global («R-114»).</param>
/// <param name="Location">Ubicación legible.</param>
/// <param name="Label">Etiqueta adicional, o nulo.</param>
/// <param name="Workstation">Puesto de trabajo, o nulo.</param>
/// <param name="FloorId">Planta del plano, o nulo.</param>
/// <param name="PlanPosition">Posición en el plano (px), o nulo.</param>
/// <param name="RoomId">Habitación, o nulo para deducirla de la posición.</param>
public sealed record OutletDraft(
    string Code,
    string Location,
    string? Label = null,
    string? Workstation = null,
    FloorId? FloorId = null,
    PlanPoint? PlanPosition = null,
    RoomId? RoomId = null);

/// <summary>Datos de un equipo final (alta y edición).</summary>
/// <param name="Name">Nombre único.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="Ip">IP, o nulo.</param>
/// <param name="Mac">MAC, o nulo.</param>
/// <param name="AssignedTo">Persona/puesto, o nulo.</param>
/// <param name="PoeDrawWatts">Consumo PoE (si &gt; 0 se considera alimentado por PoE), o nulo.</param>
/// <param name="Status">Estado legible («Online»), o nulo.</param>
/// <param name="Vendor">Fabricante, o nulo (al editar, nulo conserva el valor actual).</param>
public sealed record EndpointDraft(
    string Name,
    EndpointKind Kind,
    string? Ip = null,
    string? Mac = null,
    string? AssignedTo = null,
    double? PoeDrawWatts = null,
    string? Status = null,
    string? Vendor = null);

/// <summary>Cambio de roseta de un equipo final al editarlo.</summary>
public enum EndpointOutletChange
{
    /// <summary>Conserva la conexión actual.</summary>
    Keep,

    /// <summary>Conecta (o mueve) a la roseta indicada.</summary>
    Connect,

    /// <summary>Desconecta de su roseta actual.</summary>
    Disconnect
}

// =====================================================================================================
// Cableado
// =====================================================================================================

/// <summary>Estado de un cable (espejo de <c>RackPulse.Data.Entities.ConnectionStatus</c>).</summary>
public enum CableStatus
{
    /// <summary>Instalado y en uso.</summary>
    Active,

    /// <summary>Planificado, todavía no instalado.</summary>
    Planned,

    /// <summary>Con avería o pendiente de revisión.</summary>
    Faulty
}

/// <summary>Atributos físicos de un cable.</summary>
/// <param name="Label">Etiqueta, o nulo para generarla («SW-01 p3 → PP-01 p3»).</param>
/// <param name="Category">Categoría (Cat6, Cat6A, SFP+…), o nulo para deducirla del medio.</param>
/// <param name="LengthM">Longitud en metros, o nulo.</param>
/// <param name="Color">Color, o nulo.</param>
/// <param name="Status">Estado.</param>
public sealed record CableAttributes(
    string? Label = null,
    string? Category = null,
    double? LengthM = null,
    string? Color = null,
    CableStatus Status = CableStatus.Active);

/// <summary>Alta genérica de una conexión física.</summary>
/// <param name="Kind">Tipo (latiguillo, cableado estructurado o conexión de usuario).</param>
/// <param name="Source">Extremo origen.</param>
/// <param name="Target">Extremo destino.</param>
/// <param name="SourceFace">Cara explícita del origen si es puerto, o nulo.</param>
/// <param name="TargetFace">Cara explícita del destino si es puerto, o nulo.</param>
/// <param name="Attributes">Atributos del cable, o nulo.</param>
public sealed record CreateConnectionCommand(
    TopologyConnectionKind Kind,
    TopologyNodeRef Source,
    TopologyNodeRef Target,
    RackFace? SourceFace = null,
    RackFace? TargetFace = null,
    CableAttributes? Attributes = null);

/// <summary>Edición de una conexión (atributos, estado de enlace y, opcionalmente, re-parcheo de extremos).</summary>
/// <param name="ConnectionId">Conexión.</param>
/// <param name="Attributes">Nuevos atributos (sustituyen a los actuales).</param>
/// <param name="LinkState">Obsoleto (ORC-271): el estado del puerto ya no se fuerza, se deriva del cableado. <c>Down</c> se traduce a cable <c>Faulty</c>; el resto se ignora.</param>
/// <param name="NewSource">Nuevo origen si se re-parchea, o nulo.</param>
/// <param name="NewTarget">Nuevo destino si se re-parchea, o nulo.</param>
public sealed record UpdateConnectionCommand(
    Guid ConnectionId,
    CableAttributes Attributes,
    [property: Obsolete("ORC-271: el estado del puerto se deriva del cableado; use CableAttributes.Status (Planned/Faulty).")]
    PortLinkState? LinkState = null,
    TopologyNodeRef? NewSource = null,
    TopologyNodeRef? NewTarget = null);

/// <summary>Conexión física persistida.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="FromPortId">Puerto origen, o nulo.</param>
/// <param name="ToPortId">Puerto destino (latiguillo), o nulo.</param>
/// <param name="FromOutletId">Roseta origen (conexión de usuario), o nulo.</param>
/// <param name="ToOutletId">Roseta destino (cableado estructurado), o nulo.</param>
/// <param name="ToEndpointId">Equipo final destino (conexión de usuario), o nulo.</param>
/// <param name="Face">Cara del rack por la que entra, o nulo.</param>
/// <param name="Label">Etiqueta, o nulo.</param>
/// <param name="Category">Categoría, o nulo.</param>
/// <param name="LengthM">Longitud, o nulo.</param>
/// <param name="Color">Color, o nulo.</param>
/// <param name="Status">Estado.</param>
public sealed record ConnectionDto(
    Guid Id,
    TopologyConnectionKind Kind,
    PortId? FromPortId,
    PortId? ToPortId,
    OutletId? FromOutletId,
    OutletId? ToOutletId,
    EndpointId? ToEndpointId,
    RackFace? Face,
    string? Label,
    string? Category,
    double? LengthM,
    string? Color,
    CableStatus Status);
