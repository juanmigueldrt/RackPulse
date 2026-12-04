using System.Net;

namespace RackPulse.Core.Snmp;

/// <summary>Transporte de datagramas SNMP (UDP en producción, simulado en las pruebas).</summary>
public interface ISnmpTransport
{
    /// <summary>Envía una petición y espera la respuesta.</summary>
    /// <param name="endpoint">Destino (IP y puerto).</param>
    /// <param name="request">Mensaje SNMP codificado.</param>
    /// <param name="timeout">Tiempo máximo de espera de la respuesta.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Mensaje de respuesta codificado.</returns>
    /// <exception cref="TimeoutException">No hubo respuesta a tiempo.</exception>
    Task<ReadOnlyMemory<byte>> SendAsync(IPEndPoint endpoint, ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken ct);
}
