using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Consultas de racks, equipos, puertos, rosetas y equipos finales.</summary>
public interface IRackQueryService
{
    /// <summary>Obtiene el resumen de todos los racks.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de resúmenes de racks.</returns>
    Task<IReadOnlyList<RackSummaryDto>> GetRacksAsync(CancellationToken ct = default);

    /// <summary>Obtiene el detalle de un rack con sus equipos y puertos.</summary>
    /// <param name="id">Identificador del rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El detalle del rack, o nulo si no existe.</returns>
    Task<RackDetailDto?> GetRackAsync(RackId id, CancellationToken ct = default);

    /// <summary>Obtiene todas las rosetas de pared.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de rosetas de pared.</returns>
    Task<IReadOnlyList<WallOutletDto>> GetWallOutletsAsync(CancellationToken ct = default);

    /// <summary>Obtiene todos los equipos finales conectados a la red.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de equipos finales.</returns>
    Task<IReadOnlyList<EndpointDeviceDto>> GetEndpointsAsync(CancellationToken ct = default);
}
