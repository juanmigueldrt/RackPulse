using RackPulse.Contracts;

namespace RackPulse.Core.Discovery;

/// <summary>Equipo consultado por SNMP.</summary>
/// <param name="DeviceId">Equipo documentado.</param>
/// <param name="Queried">La consulta tuvo éxito (si no, no se infiere nada de él).</param>
/// <param name="LldpNeighborCount">Vecinos LLDP devueltos (0 si la tabla estaba vacía o no se pudo leer).</param>
/// <param name="SysName">Nombre del sistema.</param>
public sealed record ObservedDevice(DeviceId DeviceId, bool Queried, int LldpNeighborCount, string? SysName = null);

/// <summary>Vecino LLDP visto desde un puerto local.</summary>
/// <param name="DeviceId">Equipo que lo vio.</param>
/// <param name="LocalIfName">Nombre del puerto local (ifName o lldpLocPortId).</param>
/// <param name="LocalIfDescr">Descripción del puerto local, o nulo.</param>
/// <param name="RemoteChassisId">Chassis ID remoto.</param>
/// <param name="RemotePortId">Port ID remoto.</param>
/// <param name="RemotePortDesc">Port description remota.</param>
/// <param name="RemoteSysName">sysName remoto.</param>
public sealed record ObservedLink(
    DeviceId DeviceId,
    string LocalIfName,
    string? LocalIfDescr,
    string? RemoteChassisId,
    string? RemotePortId,
    string? RemotePortDesc,
    string? RemoteSysName);

/// <summary>VLAN de acceso (PVID) de un puerto.</summary>
/// <param name="DeviceId">Equipo.</param>
/// <param name="IfName">Nombre del puerto.</param>
/// <param name="IfDescr">Descripción del puerto, o nulo.</param>
/// <param name="Pvid">PVID observado.</param>
public sealed record ObservedPortVlan(DeviceId DeviceId, string IfName, string? IfDescr, int Pvid);

/// <summary>MAC aprendida en un puerto (FDB).</summary>
/// <param name="DeviceId">Equipo.</param>
/// <param name="IfName">Nombre del puerto.</param>
/// <param name="IfDescr">Descripción del puerto, o nulo.</param>
/// <param name="Mac">MAC normalizada.</param>
/// <param name="Vlan">VLAN, o nulo.</param>
public sealed record ObservedFdbEntry(DeviceId DeviceId, string IfName, string? IfDescr, string Mac, int? Vlan);

/// <summary>Conjunto de lo observado por SNMP en un run.</summary>
/// <param name="Devices">Equipos consultados.</param>
/// <param name="Links">Vecinos LLDP.</param>
/// <param name="PortVlans">PVID por puerto.</param>
/// <param name="Fdb">MACs aprendidas.</param>
public sealed record ObservedTopology(
    IReadOnlyList<ObservedDevice> Devices,
    IReadOnlyList<ObservedLink> Links,
    IReadOnlyList<ObservedPortVlan> PortVlans,
    IReadOnlyList<ObservedFdbEntry> Fdb)
{
    /// <summary>Observación vacía.</summary>
    public static ObservedTopology Empty { get; } = new(Array.Empty<ObservedDevice>(), Array.Empty<ObservedLink>(), Array.Empty<ObservedPortVlan>(), Array.Empty<ObservedFdbEntry>());
}

/// <summary>Equipo documentado para el contraste.</summary>
/// <param name="Id">Equipo.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="Ports">Puertos de ambas caras.</param>
public sealed record DocumentedDevice(DeviceId Id, string Name, DeviceKind Kind, IReadOnlyList<DocumentedPort> Ports);

/// <summary>Equipo final documentado con MAC.</summary>
/// <param name="Id">Equipo final.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Mac">MAC normalizada, o nulo.</param>
public sealed record DocumentedEndpoint(EndpointId Id, string Name, string? Mac);

/// <summary>VLAN documentada en una red.</summary>
/// <param name="Tag">Etiqueta 802.1Q.</param>
/// <param name="Name">Nombre de la red.</param>
public sealed record DocumentedVlan(int Tag, string Name);

/// <summary>Contexto documentado necesario para el contraste (el grafo aporta las conexiones).</summary>
/// <param name="Devices">Equipos.</param>
/// <param name="Endpoints">Equipos finales.</param>
/// <param name="Vlans">VLAN documentadas.</param>
public sealed record DocumentedContext(
    IReadOnlyList<DocumentedDevice> Devices,
    IReadOnlyList<DocumentedEndpoint> Endpoints,
    IReadOnlyList<DocumentedVlan> Vlans);
