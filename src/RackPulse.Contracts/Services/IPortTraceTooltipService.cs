using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Consulta de la cadena física (traza) de los puertos, para el tooltip de la UI.</summary>
public interface IPortTraceTooltipService
{
    /// <summary>Obtiene la traza física de un puerto.</summary>
    /// <param name="portId">Identificador del puerto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La traza física del puerto.</returns>
    ValueTask<PortTraceDto> GetTraceAsync(PortId portId, CancellationToken ct = default);

    /// <summary>Obtiene las trazas físicas de todos los puertos de un rack.</summary>
    /// <param name="rackId">Identificador del rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Diccionario de trazas indexado por identificador de puerto.</returns>
    Task<IReadOnlyDictionary<PortId, PortTraceDto>> GetTracesForRackAsync(RackId rackId, CancellationToken ct = default);
}
