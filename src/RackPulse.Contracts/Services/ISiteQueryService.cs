using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Consulta de locales, plantas y planos de planta.</summary>
public interface ISiteQueryService
{
    /// <summary>Obtiene todos los locales.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de locales.</returns>
    Task<IReadOnlyList<SiteDto>> GetSitesAsync(CancellationToken ct = default);

    /// <summary>Obtiene las plantas de un local, por nivel.</summary>
    /// <param name="siteId">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de plantas.</returns>
    Task<IReadOnlyList<FloorDto>> GetFloorsAsync(SiteId siteId, CancellationToken ct = default);

    /// <summary>Obtiene el plano completo de una planta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El plano, o nulo si la planta no existe.</returns>
    Task<FloorPlanDto?> GetFloorPlanAsync(FloorId floorId, CancellationToken ct = default);
}
