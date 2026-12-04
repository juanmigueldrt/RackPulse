using RackPulse.Contracts;
using RackPulse.Contracts.Discovery;

namespace RackPulse.Core.Discovery;

/// <summary>Diferencia entre lo documentado y lo observado por SNMP/LLDP.</summary>
/// <param name="Kind">Tipo (<see cref="DiscoveryProposalKind.NewLink"/>…<see cref="DiscoveryProposalKind.EndpointLocated"/>).</param>
/// <param name="Fingerprint">Clave de deduplicación estable.</param>
/// <param name="Summary">Resumen legible y sin datos secretos.</param>
/// <param name="LocalDeviceId">Equipo local.</param>
/// <param name="LocalPortId">Puerto local documentado, o nulo si no se identificó.</param>
/// <param name="LocalPortName">Nombre observado del puerto local.</param>
/// <param name="RemoteDeviceId">Equipo remoto documentado, o nulo.</param>
/// <param name="RemotePortId">Puerto remoto documentado, o nulo.</param>
/// <param name="RemotePortName">Nombre observado del puerto remoto.</param>
/// <param name="RemoteName">Nombre del vecino (sysName o chassis).</param>
/// <param name="ObservedVlan">VLAN observada.</param>
/// <param name="DocumentedVlan">VLAN documentada.</param>
/// <param name="EndpointId">Equipo final localizado.</param>
/// <param name="Mac">MAC implicada.</param>
public sealed record TopologyDiscrepancy(
    DiscoveryProposalKind Kind,
    string Fingerprint,
    string Summary,
    DeviceId LocalDeviceId,
    PortId? LocalPortId = null,
    string? LocalPortName = null,
    DeviceId? RemoteDeviceId = null,
    PortId? RemotePortId = null,
    string? RemotePortName = null,
    string? RemoteName = null,
    int? ObservedVlan = null,
    string? DocumentedVlan = null,
    EndpointId? EndpointId = null,
    string? Mac = null);
