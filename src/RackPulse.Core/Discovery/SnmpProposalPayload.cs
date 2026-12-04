namespace RackPulse.Core.Discovery;

/// <summary>
/// Datos que viajan en <c>PayloadJson</c> de las propuestas SNMP (versionados). Nunca contiene la community ni datos secretos.
/// </summary>
/// <param name="V">Versión del formato.</param>
/// <param name="LocalDeviceId">Equipo local.</param>
/// <param name="LocalPortId">Puerto local documentado.</param>
/// <param name="LocalPortName">Nombre observado del puerto local.</param>
/// <param name="RemoteDeviceId">Equipo remoto documentado.</param>
/// <param name="RemotePortId">Puerto remoto documentado.</param>
/// <param name="RemotePortName">Nombre observado del puerto remoto.</param>
/// <param name="RemoteName">Nombre del vecino.</param>
/// <param name="ObservedVlan">VLAN observada.</param>
/// <param name="DocumentedVlan">VLAN documentada al crear la propuesta.</param>
/// <param name="EndpointId">Equipo final localizado.</param>
public sealed record SnmpProposalPayload(
    int V,
    Guid LocalDeviceId,
    Guid? LocalPortId,
    string? LocalPortName,
    Guid? RemoteDeviceId,
    Guid? RemotePortId,
    string? RemotePortName,
    string? RemoteName,
    int? ObservedVlan,
    string? DocumentedVlan,
    Guid? EndpointId)
{
    /// <summary>Versión actual del formato.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Crea la carga a partir de una discrepancia.</summary>
    /// <param name="d">Discrepancia.</param>
    /// <returns>Carga.</returns>
    public static SnmpProposalPayload From(TopologyDiscrepancy d) => new(
        CurrentVersion, d.LocalDeviceId.Value, d.LocalPortId?.Value, d.LocalPortName, d.RemoteDeviceId?.Value, d.RemotePortId?.Value,
        d.RemotePortName, d.RemoteName, d.ObservedVlan, d.DocumentedVlan, d.EndpointId?.Value);
}
