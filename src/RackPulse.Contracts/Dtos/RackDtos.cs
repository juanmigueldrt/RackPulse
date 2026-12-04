namespace RackPulse.Contracts.Dtos;

/// <summary>Resumen de un rack para listados.</summary>
/// <param name="Id">Identificador del rack.</param>
/// <param name="Name">Nombre del rack.</param>
/// <param name="Location">Ubicación física del rack.</param>
/// <param name="HeightU">Altura del rack en unidades de rack (U).</param>
/// <param name="DeviceCount">Número de equipos montados.</param>
/// <param name="UsedPorts">Número de puertos en uso.</param>
/// <param name="TotalPorts">Número total de puertos.</param>
public sealed record RackSummaryDto(
    RackId Id,
    string Name,
    string Location,
    int HeightU,
    int DeviceCount,
    int UsedPorts,
    int TotalPorts);

/// <summary>Detalle de un rack con sus equipos montados.</summary>
/// <param name="Id">Identificador del rack.</param>
/// <param name="Name">Nombre del rack.</param>
/// <param name="Location">Ubicación física del rack.</param>
/// <param name="HeightU">Altura del rack en unidades de rack (U).</param>
/// <param name="Devices">Equipos montados en el rack.</param>
public sealed record RackDetailDto(
    RackId Id,
    string Name,
    string Location,
    int HeightU,
    IReadOnlyList<RackDeviceDto> Devices);

/// <summary>Equipo montado en un rack, con sus puertos.</summary>
/// <param name="Id">Identificador del equipo.</param>
/// <param name="Name">Nombre del equipo.</param>
/// <param name="Kind">Tipo de equipo.</param>
/// <param name="Model">Modelo del equipo.</param>
/// <param name="PositionU">Posición de la unidad más baja del equipo en el rack.</param>
/// <param name="HeightU">Altura del equipo en unidades de rack (U).</param>
/// <param name="Ports">Puertos del equipo.</param>
/// <param name="Inventory">Datos de inventario (fabricante, n.º de serie, fechas), o nulo si no se han cargado (P1 · ORC-211).</param>
/// <param name="ResponsiblePerson">Persona responsable propia (P3 · ORC-228), o nulo si hereda.</param>
/// <param name="EffectiveResponsiblePerson">Responsable efectivo (propio o heredado de la planta del rack), o nulo.</param>
/// <param name="ManagementIp">IP de gestión (ORC-258), o nulo.</param>
/// <param name="SnmpProfileId">Perfil SNMP asignado (ORC-258), o nulo. Nunca expone la community.</param>
public sealed record RackDeviceDto(
    DeviceId Id,
    string Name,
    DeviceKind Kind,
    string Model,
    int PositionU,
    int HeightU,
    IReadOnlyList<PortDto> Ports,
    DeviceInventoryDto? Inventory = null,
    string? ResponsiblePerson = null,
    string? EffectiveResponsiblePerson = null,
    string? ManagementIp = null,
    Guid? SnmpProfileId = null)
{
    /// <summary>Indica si el responsable efectivo viene heredado de la planta (P3 · ORC-228).</summary>
    public bool IsResponsibleInherited => string.IsNullOrWhiteSpace(ResponsiblePerson) && !string.IsNullOrWhiteSpace(EffectiveResponsiblePerson);
}

/// <summary>Puerto de un equipo, con su posición en la rejilla del frontal.</summary>
/// <param name="Id">Identificador del puerto.</param>
/// <param name="Number">Número del puerto tal como aparece en el equipo.</param>
/// <param name="Medium">Medio físico del puerto.</param>
/// <param name="State">Estado de enlace del puerto.</param>
/// <param name="SpeedLabel">Etiqueta de velocidad (por ejemplo "1G"), o nulo si no aplica.</param>
/// <param name="VlanLabel">Etiqueta de VLAN, o nulo si no aplica.</param>
/// <param name="PoE">Indica si el puerto suministra alimentación PoE.</param>
/// <param name="Row">Fila del puerto en la rejilla del frontal; la fila 0 es la superior.</param>
/// <param name="Column">Columna del puerto en la rejilla del frontal.</param>
/// <param name="Cable">
/// Cable que llega al puerto para pintarlo en el chasis (P2 · ORC-218): el latiguillo/conexión propia del puerto o,
/// en un patch panel sin latiguillo, el cableado estructurado de su regleta trasera; nulo si no hay ninguno.
/// </param>
public sealed record PortDto(
    PortId Id,
    int Number,
    PortMedium Medium,
    PortLinkState State,
    string? SpeedLabel,
    string? VlanLabel,
    bool PoE,
    int Row,
    int Column,
    CableVisualDto? Cable = null);
