using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Rack físico. La colocación en el plano (planta, centro, giro y huella) va en el propio rack: un rack está como mucho en una planta.</summary>
public class RackEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="RackId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Nombre único del rack (p. ej. «RACK-CPD-01»).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Ubicación legible.</summary>
    public string Location { get; set; } = string.Empty;

    /// <summary>Altura en U.</summary>
    public int HeightU { get; set; }

    /// <summary>Planta donde está colocado, o nulo si no está en ningún plano.</summary>
    public Guid? FloorId { get; set; }

    /// <summary>Centro X en el plano (px), o nulo.</summary>
    public double? PlanX { get; set; }

    /// <summary>Centro Y en el plano (px), o nulo.</summary>
    public double? PlanY { get; set; }

    /// <summary>Giro en grados (múltiplos de 90).</summary>
    public double RotationDeg { get; set; }

    /// <summary>Ancho de la huella en el plano (px).</summary>
    public double FootprintWidthPx { get; set; } = 44;

    /// <summary>Fondo de la huella en el plano (px).</summary>
    public double FootprintDepthPx { get; set; } = 56;

    /// <summary>
    /// Habitación que lo contiene (por geometría o la sala DEFAULT), o nulo si no está colocado (P1 · ORC-212).
    /// Columna indexada sin clave foránea (evita reconstruir la tabla Racks en SQLite); al borrar una habitación los
    /// comandos la ponen a nulo o reasignan.
    /// </summary>
    public Guid? RoomId { get; set; }

    /// <summary>
    /// Organización (P3 · ORC-229) del rack cuando no está colocado en ninguna planta (si lo está, manda la del sitio), o nulo = organización por defecto. Columna indexada sin
    /// clave foránea (como <c>Racks.RoomId</c>: evita reconstruir la tabla en SQLite).
    /// </summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Planta de colocación.</summary>
    public FloorEntity? Floor { get; set; }

    /// <summary>Equipos montados.</summary>
    public List<DeviceEntity> Devices { get; set; } = new();
}

/// <summary>Equipo montado en un rack (switch, router, patch panel, servidor, SAI, firewall, accesorio).</summary>
public class DeviceEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="DeviceId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Rack donde está montado.</summary>
    public Guid RackId { get; set; }

    /// <summary>Nombre del equipo, único dentro del rack.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Tipo de equipo.</summary>
    public DeviceKind Kind { get; set; }

    /// <summary>Modelo legible.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Unidad más baja ocupada (U1 es la inferior).</summary>
    public int PositionU { get; set; }

    /// <summary>Altura en U.</summary>
    public int HeightU { get; set; } = 1;

    /// <summary>Plantilla de la librería de la que se creó, o nulo.</summary>
    public Guid? TemplateId { get; set; }

    /// <summary>Presupuesto PoE total en vatios, o nulo si no aplica o se desconoce.</summary>
    public int? PoeBudgetWatts { get; set; }

    /// <summary>Notas libres, o nulo.</summary>
    public string? Notes { get; set; }

    /// <summary>Fabricante (cadena vacía si se desconoce) (P1 · ORC-211).</summary>
    public string Manufacturer { get; set; } = string.Empty;

    /// <summary>Número de serie, o nulo.</summary>
    public string? SerialNumber { get; set; }

    /// <summary>Fecha de compra, o nulo.</summary>
    public DateOnly? PurchaseDate { get; set; }

    /// <summary>Fecha de puesta en servicio, o nulo.</summary>
    public DateOnly? CommissionDate { get; set; }

    /// <summary>Persona responsable propia, o nulo para heredar la de la planta del rack (P3 · ORC-228; ver <c>ResponsiblePersonResolver</c>).</summary>
    public string? ResponsiblePerson { get; set; }

    /// <summary>IP de gestión (ORC-258), o nulo.</summary>
    public string? ManagementIp { get; set; }

    /// <summary>Perfil SNMP con el que se consulta el equipo (ORC-258), o nulo.</summary>
    public Guid? SnmpProfileId { get; set; }

    /// <summary>Rack.</summary>
    public RackEntity? Rack { get; set; }

    /// <summary>Plantilla de origen.</summary>
    public DeviceTemplateEntity? Template { get; set; }

    /// <summary>Puertos de ambas caras.</summary>
    public List<PortEntity> Ports { get; set; } = new();
}

/// <summary>Puerto de un equipo en una de sus caras.</summary>
public class PortEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="PortId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Equipo al que pertenece.</summary>
    public Guid DeviceId { get; set; }

    /// <summary>Cara del equipo (Front/Back).</summary>
    public RackFace Face { get; set; }

    /// <summary>Número del puerto tal como aparece en el equipo (único por equipo y cara).</summary>
    public int Number { get; set; }

    /// <summary>Etiqueta opcional (p. ej. «WAN», «Punch-down», «iDRAC»).</summary>
    public string? Label { get; set; }

    /// <summary>Medio físico (RJ45/SFP+).</summary>
    public PortMedium Medium { get; set; }

    /// <summary>Estado de enlace (Free/Up/Down/Disabled).</summary>
    public PortLinkState State { get; set; }

    /// <summary>Velocidad legible (p. ej. «1GbE»), o nulo.</summary>
    public string? SpeedLabel { get; set; }

    /// <summary>VLAN de acceso legible (p. ej. «VLAN 20»), o nulo.</summary>
    public string? VlanLabel { get; set; }

    /// <summary>Indica si suministra PoE.</summary>
    public bool PoE { get; set; }

    /// <summary>Fila en la rejilla (0 = superior).</summary>
    public int Row { get; set; }

    /// <summary>Columna en la rejilla.</summary>
    public int Column { get; set; }

    /// <summary>Equipo.</summary>
    public DeviceEntity? Device { get; set; }
}

/// <summary>Roseta de pared.</summary>
public class OutletEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="OutletId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Código impreso, único global (p. ej. «R-114»).</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Ubicación legible («Planta 0 - Recepción»).</summary>
    public string Location { get; set; } = string.Empty;

    /// <summary>Etiqueta adicional, o nulo.</summary>
    public string? Label { get; set; }

    /// <summary>Puesto de trabajo, o nulo.</summary>
    public string? Workstation { get; set; }

    /// <summary>Planta donde está colocada en el plano, o nulo.</summary>
    public Guid? FloorId { get; set; }

    /// <summary>Habitación que la contiene, o nulo.</summary>
    public Guid? RoomId { get; set; }

    /// <summary>Posición X en el plano (px), o nulo.</summary>
    public double? PlanX { get; set; }

    /// <summary>Posición Y en el plano (px), o nulo.</summary>
    public double? PlanY { get; set; }

    /// <summary>Giro de la chincheta en el plano elegido por el usuario (0 = cabeza arriba, horario); nulo = automático.</summary>
    public double? PinAngleDeg { get; set; }

    /// <summary>Planta.</summary>
    public FloorEntity? Floor { get; set; }

    /// <summary>Habitación.</summary>
    public RoomEntity? Room { get; set; }
}

/// <summary>Equipo final (PC, AP, cámara, impresora…). Su roseta se deduce de la conexión <see cref="ConnectionKind.UserDrop"/>.</summary>
public class EndpointEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="EndpointId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Nombre único.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Tipo de equipo final.</summary>
    public EndpointKind Kind { get; set; }

    /// <summary>Dirección IP, o nulo.</summary>
    public string? Ip { get; set; }

    /// <summary>Dirección MAC, o nulo.</summary>
    public string? Mac { get; set; }

    /// <summary>Persona, puesto o área asignada, o nulo.</summary>
    public string? AssignedTo { get; set; }

    /// <summary>Consumo PoE en vatios, o nulo.</summary>
    public double? PoeDrawWatts { get; set; }

    /// <summary>Estado legible (p. ej. «Online»), o nulo si no se monitoriza.</summary>
    public string? Status { get; set; }

    /// <summary>Fabricante (deducido de la MAC por el descubrimiento), o nulo.</summary>
    public string? Vendor { get; set; }
}

/// <summary>
/// Conexión física entre dos nodos. Según <see cref="Kind"/>:
/// <list type="bullet">
/// <item><see cref="ConnectionKind.PatchCable"/>: <see cref="FromPortId"/> → <see cref="ToPortId"/> (puerto de equipo → puerto frontal de panel, o uplink equipo → equipo).</item>
/// <item><see cref="ConnectionKind.StructuredCabling"/>: <see cref="FromPortId"/> (regleta trasera del panel, cara Back) → <see cref="ToOutletId"/>.</item>
/// <item><see cref="ConnectionKind.UserDrop"/>: <see cref="FromOutletId"/> → <see cref="ToEndpointId"/>.</item>
/// </list>
/// El puerto frontal N y el trasero N de un mismo panel están unidos internamente (no se persiste como conexión).
/// </summary>
public class ConnectionEntity
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Tipo de conexión.</summary>
    public ConnectionKind Kind { get; set; }

    /// <summary>Puerto de origen, o nulo.</summary>
    public Guid? FromPortId { get; set; }

    /// <summary>Puerto de destino, o nulo.</summary>
    public Guid? ToPortId { get; set; }

    /// <summary>Roseta de origen (UserDrop), o nulo.</summary>
    public Guid? FromOutletId { get; set; }

    /// <summary>Roseta de destino (StructuredCabling), o nulo.</summary>
    public Guid? ToOutletId { get; set; }

    /// <summary>Equipo final de destino (UserDrop), o nulo.</summary>
    public Guid? ToEndpointId { get; set; }

    /// <summary>Cara del rack por la que entra la conexión, o nulo si no aplica.</summary>
    public RackFace? Face { get; set; }

    /// <summary>Categoría del cable (Cat6, Cat6A, SFP+…), o nulo.</summary>
    public string? Category { get; set; }

    /// <summary>Longitud en metros, o nulo.</summary>
    public double? LengthM { get; set; }

    /// <summary>Color del cable, o nulo.</summary>
    public string? Color { get; set; }

    /// <summary>Etiqueta del cable, o nulo.</summary>
    public string? Label { get; set; }

    /// <summary>Estado.</summary>
    public ConnectionStatus Status { get; set; } = ConnectionStatus.Active;

    /// <summary>Puerto de origen.</summary>
    public PortEntity? FromPort { get; set; }

    /// <summary>Puerto de destino.</summary>
    public PortEntity? ToPort { get; set; }

    /// <summary>Roseta de origen.</summary>
    public OutletEntity? FromOutlet { get; set; }

    /// <summary>Roseta de destino.</summary>
    public OutletEntity? ToOutlet { get; set; }

    /// <summary>Equipo final de destino.</summary>
    public EndpointEntity? ToEndpoint { get; set; }
}
