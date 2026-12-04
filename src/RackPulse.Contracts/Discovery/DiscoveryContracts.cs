namespace RackPulse.Contracts.Discovery;

/// <summary>Identificador de una ejecución de descubrimiento.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct DiscoveryScanRunId(Guid Value);

/// <summary>Identificador de una propuesta de descubrimiento.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct DiscoveryProposalId(Guid Value);

/// <summary>Origen de un descubrimiento (valores persistidos como entero: no renumerar).</summary>
public enum DiscoverySource
{
    /// <summary>Barrido ICMP + ARP de una subred.</summary>
    ArpPing = 0,

    /// <summary>Reservado para la importación SNMP/LLDP.</summary>
    Snmp = 1,
}

/// <summary>Estado de una ejecución (valores persistidos como entero).</summary>
public enum DiscoveryRunStatus
{
    /// <summary>En curso.</summary>
    Running = 0,

    /// <summary>Terminada.</summary>
    Completed = 1,

    /// <summary>Cancelada por el usuario o por el cierre de la app.</summary>
    Cancelled = 2,

    /// <summary>Terminada con error.</summary>
    Failed = 3,
}

/// <summary>Tipo de propuesta (valores persistidos como entero; las olas siguientes añaden valores).</summary>
public enum DiscoveryProposalKind
{
    /// <summary>Host nuevo que no está documentado.</summary>
    NewEndpoint = 0,

    /// <summary>Endpoint documentado cuya IP o MAC falta o difiere de lo observado.</summary>
    EndpointAddressUpdate = 1,

    /// <summary>La IP o MAC observada choca con otra documentada: solo se revisa.</summary>
    AddressConflict = 2,

    /// <summary>Enlace visto por LLDP que no está documentado (ORC-258): se puede aceptar y crear el cable.</summary>
    NewLink = 10,

    /// <summary>El puerto ya tiene otra conexión documentada distinta de la observada (ORC-258): solo revisión.</summary>
    PortMismatch = 11,

    /// <summary>La VLAN de acceso observada difiere de la documentada (ORC-258): se puede aceptar y actualizar la etiqueta.</summary>
    VlanMismatch = 12,

    /// <summary>Vecino LLDP que no coincide con ningún equipo documentado (ORC-258): solo revisión.</summary>
    UndocumentedNeighbor = 13,

    /// <summary>Enlace documentado entre dos equipos consultados que ninguno ve por LLDP (ORC-258): solo revisión.</summary>
    DocumentedLinkNotObserved = 14,

    /// <summary>Un equipo final documentado se ha localizado en un puerto de acceso (ORC-258): informativo.</summary>
    EndpointLocated = 15,
}

/// <summary>Estado de una propuesta (valores persistidos como entero).</summary>
public enum DiscoveryProposalStatus
{
    /// <summary>Pendiente de revisión.</summary>
    Pending = 0,

    /// <summary>Aceptada por el usuario.</summary>
    Accepted = 1,

    /// <summary>Rechazada por el usuario.</summary>
    Rejected = 2,

    /// <summary>Ignorada: no se vuelve a proponer.</summary>
    Ignored = 3,

    /// <summary>Caducada: ya no aplica (los datos documentados cambiaron o el host ya está al día).</summary>
    Superseded = 4,
}

/// <summary>Campo de un endpoint que el usuario confirma sobrescribir al aceptar una actualización.</summary>
public enum DiscoveryField
{
    /// <summary>Dirección IP.</summary>
    Ip,

    /// <summary>Dirección MAC.</summary>
    Mac,

    /// <summary>Fabricante.</summary>
    Vendor,
}

/// <summary>Ejecución de descubrimiento.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Source">Origen.</param>
/// <param name="NetworkId">Red explorada, o nulo.</param>
/// <param name="Target">CIDR o IP explorados.</param>
/// <param name="StartedAt">Inicio.</param>
/// <param name="FinishedAt">Fin, o nulo si sigue en curso.</param>
/// <param name="Status">Estado.</param>
/// <param name="HostsPlanned">Hosts a sondear.</param>
/// <param name="HostsResponded">Hosts que respondieron.</param>
/// <param name="ErrorMessage">Error, o nulo.</param>
/// <param name="NewProposals">Propuestas nuevas creadas (solo se informa al terminar; no se persiste).</param>
public sealed record DiscoveryScanRunDto(
    DiscoveryScanRunId Id,
    DiscoverySource Source,
    NetworkId? NetworkId,
    string Target,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    DiscoveryRunStatus Status,
    int HostsPlanned,
    int HostsResponded,
    string? ErrorMessage = null,
    int NewProposals = 0);

/// <summary>Propuesta revisable.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="ScanRunId">Ejecución que la generó o refrescó por última vez.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="Status">Estado.</param>
/// <param name="NetworkId">Red, o nulo.</param>
/// <param name="NetworkName">Nombre de la red, o nulo.</param>
/// <param name="Ip">IP observada.</param>
/// <param name="Mac">MAC observada (normalizada).</param>
/// <param name="Vendor">Fabricante deducido de la MAC.</param>
/// <param name="TargetEndpointId">Endpoint documentado afectado, o nulo.</param>
/// <param name="TargetEndpointName">Nombre del endpoint afectado, o nulo.</param>
/// <param name="SuggestedName">Nombre sugerido para un alta.</param>
/// <param name="CurrentIp">IP documentada al crear la propuesta (actualizaciones).</param>
/// <param name="CurrentMac">MAC documentada al crear la propuesta (actualizaciones).</param>
/// <param name="IsLocallyAdministered">La MAC es aleatoria/privada (bit local).</param>
/// <param name="Detail">Detalle o motivo del conflicto.</param>
/// <param name="FirstSeenAt">Primera vez vista.</param>
/// <param name="LastSeenAt">Última vez vista.</param>
/// <param name="Source">Origen de la propuesta (deducido del tipo): ARP/ping o SNMP/LLDP.</param>
/// <param name="ObservedVlan">VLAN observada (propuestas SNMP de VLAN).</param>
/// <param name="DocumentedVlan">VLAN documentada (propuestas SNMP de VLAN).</param>
public sealed record DiscoveryProposalDto(
    DiscoveryProposalId Id,
    DiscoveryScanRunId ScanRunId,
    DiscoveryProposalKind Kind,
    DiscoveryProposalStatus Status,
    NetworkId? NetworkId,
    string? NetworkName,
    string? Ip,
    string? Mac,
    string? Vendor,
    EndpointId? TargetEndpointId,
    string? TargetEndpointName,
    string? SuggestedName,
    string? CurrentIp,
    string? CurrentMac,
    bool IsLocallyAdministered,
    string? Detail,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    DiscoverySource Source = DiscoverySource.ArpPing,
    int? ObservedVlan = null,
    string? DocumentedVlan = null)
{
    /// <summary>Tipos de propuesta que nacen de la importación SNMP/LLDP.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Verdadero si es de origen SNMP.</returns>
    public static bool IsSnmpKind(DiscoveryProposalKind kind) => (int)kind >= (int)DiscoveryProposalKind.NewLink;

    /// <summary>Se puede aceptar con un clic (el resto solo se revisa, ignora o rechaza).</summary>
    public bool IsAcceptable => Kind is not (DiscoveryProposalKind.AddressConflict or DiscoveryProposalKind.PortMismatch
        or DiscoveryProposalKind.UndocumentedNeighbor or DiscoveryProposalKind.DocumentedLinkNotObserved or DiscoveryProposalKind.EndpointLocated);
}

/// <summary>Progreso de un barrido.</summary>
/// <param name="Done">Hosts sondeados.</param>
/// <param name="Total">Hosts a sondear.</param>
/// <param name="Found">Hosts que respondieron.</param>
public sealed record DiscoveryProgress(int Done, int Total, int Found);

/// <summary>Opciones al aceptar una propuesta: solo se aplica lo que el usuario confirma.</summary>
/// <param name="Name">Nombre del alta (si es nulo se usa el sugerido).</param>
/// <param name="Kind">Tipo del alta (si es nulo, <see cref="EndpointKind.Other"/>).</param>
/// <param name="Fields">Campos a sobrescribir en una actualización (obligatorio y no vacío para <see cref="DiscoveryProposalKind.EndpointAddressUpdate"/>).</param>
public sealed record DiscoveryAcceptOptions(
    string? Name = null,
    EndpointKind? Kind = null,
    IReadOnlyCollection<DiscoveryField>? Fields = null);

/// <summary>Resultado de aceptar varias altas.</summary>
/// <param name="Accepted">Altas creadas.</param>
/// <param name="Failed">Altas que no se pudieron crear (nombre repetido, conflicto…).</param>
public sealed record DiscoveryBatchResult(int Accepted, int Failed);
