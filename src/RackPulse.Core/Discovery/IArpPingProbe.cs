using System.Net;

namespace RackPulse.Core.Discovery;

/// <summary>Resultado del sondeo de un host.</summary>
/// <param name="Ip">IP sondeada.</param>
/// <param name="Responded">Respondió a ICMP o a ARP.</param>
/// <param name="Mac">MAC resuelta por ARP (solo misma L2), o nulo.</param>
/// <param name="Rtt">Latencia ICMP, o nulo.</param>
public sealed record HostProbeResult(IPAddress Ip, bool Responded, string? Mac, TimeSpan? Rtt = null);

/// <summary>Sondeo de un host (ICMP + ARP). Sustituible en pruebas: nunca se usa la red real en los tests.</summary>
public interface IArpPingProbe
{
    /// <summary>Sondea un host.</summary>
    /// <param name="ip">IP.</param>
    /// <param name="timeout">Tiempo máximo.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<HostProbeResult> ProbeAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct);
}
