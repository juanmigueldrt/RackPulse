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

    /// <summary>
    /// OPT-B1 (ORC-240) · Todas las plantas de los locales visibles (organización activa), ordenadas como
    /// <see cref="GetSitesAsync"/> y, dentro de cada local, por nivel. Las implementaciones reales lo resuelven en una
    /// sola consulta; la implementación por defecto recorre los locales (N+1) para no romper implementaciones antiguas.
    /// </summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Plantas de todos los locales visibles.</returns>
    async Task<IReadOnlyList<FloorDto>> GetAllFloorsAsync(CancellationToken ct = default)
    {
        var result = new List<FloorDto>();
        foreach (var site in await GetSitesAsync(ct).ConfigureAwait(false))
        {
            var floors = await GetFloorsAsync(site.Id, ct).ConfigureAwait(false);
            result.AddRange(floors.OrderBy(f => f.Level));
        }

        return result;
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Localiza la planta que debe abrir el plano, respetando la organización activa:
    /// <list type="bullet">
    /// <item>con <paramref name="floorId"/>: esa planta;</item>
    /// <item>con <paramref name="rackId"/>: la planta donde está colocado ese rack;</item>
    /// <item>sin ninguno: la primera planta visible (local por orden, nivel ascendente), que es lo que hacía
    /// históricamente <c>PlanLocator</c> (solo comprobaba los racks de la primera planta antes de fijar el respaldo).</item>
    /// </list>
    /// Si no se encuentra, devuelve la primera planta visible; nulo si no hay ninguna planta. Las implementaciones reales lo
    /// resuelven con dos consultas (plantas candidatas + local) sin cargar ningún plano completo.
    /// </summary>
    /// <param name="floorId">Planta pedida, o nula.</param>
    /// <param name="rackId">Rack pedido (si no hay <paramref name="floorId"/>), o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Planta, local y plantas del local; o nulo si no hay plantas.</returns>
    async Task<PlanLocationDto?> LocatePlanAsync(FloorId? floorId, RackId? rackId, CancellationToken ct = default)
    {
        // Implementación por defecto (algoritmo original de PlanLocator): válida para cualquier implementación antigua.
        PlanLocationDto? fallback = null;
        foreach (var site in await GetSitesAsync(ct).ConfigureAwait(false))
        {
            var floors = await GetFloorsAsync(site.Id, ct).ConfigureAwait(false);
            foreach (var floor in floors.OrderBy(f => f.Level))
            {
                if (floorId is { } fid)
                {
                    if (floor.Id == fid)
                    {
                        return new PlanLocationDto(floor, site, floors);
                    }
                }
                else if (rackId is { } rid)
                {
                    var plan = await GetFloorPlanAsync(floor.Id, ct).ConfigureAwait(false);
                    if (plan?.Racks.Any(r => r.RackId == rid) == true)
                    {
                        return new PlanLocationDto(floor, site, floors);
                    }
                }
                else
                {
                    return new PlanLocationDto(floor, site, floors);
                }

                fallback ??= new PlanLocationDto(floor, site, floors);
            }
        }

        return fallback;
    }
}

/// <summary>OPT-B1 (ORC-240) · Resultado de <see cref="ISiteQueryService.LocatePlanAsync"/>.</summary>
/// <param name="Floor">Planta localizada.</param>
/// <param name="Site">Local de la planta.</param>
/// <param name="SiteFloors">Plantas del local, por nivel.</param>
public sealed record PlanLocationDto(FloorDto Floor, SiteDto Site, IReadOnlyList<FloorDto> SiteFloors);
