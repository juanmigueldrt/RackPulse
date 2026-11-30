using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Core.Sites;

/// <summary>
/// Búsqueda de local, planta y rack en el plano (compartida por los ViewModels de ORC-187). Vive en Core desde OPT-B0
/// (ORC-240) para que los benchmarks xUnit midan exactamente el mismo código que la app; el algoritmo no cambia.
/// </summary>
public static class PlanLocator
{
    /// <summary>Resuelve la planta a abrir a partir del parámetro de navegación (<see cref="FloorId"/>, <see cref="RackId"/> o nada).</summary>
    /// <param name="sites">Servicio de consulta de locales.</param>
    /// <param name="parameter">Parámetro de navegación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Planta, local y plantas del local; o nulo si no hay ninguna planta.</returns>
    public static async Task<(FloorDto Floor, SiteDto Site, IReadOnlyList<FloorDto> SiteFloors)?> ResolveAsync(
        ISiteQueryService sites, object? parameter, CancellationToken ct)
    {
        var allSites = await sites.GetSitesAsync(ct).ConfigureAwait(true);
        (FloorDto, SiteDto, IReadOnlyList<FloorDto>)? fallback = null;

        foreach (var site in allSites)
        {
            var floors = await sites.GetFloorsAsync(site.Id, ct).ConfigureAwait(true);
            foreach (var floor in floors.OrderBy(f => f.Level))
            {
                switch (parameter)
                {
                    case FloorId floorId when floor.Id == floorId:
                        return (floor, site, floors);
                    case RackId rackId:
                        var plan = await sites.GetFloorPlanAsync(floor.Id, ct).ConfigureAwait(true);
                        if (plan?.Racks.Any(r => r.RackId == rackId) == true)
                        {
                            return (floor, site, floors);
                        }

                        break;
                }

                if (fallback is null && parameter is not FloorId && parameter is not RackId)
                {
                    var plan = await sites.GetFloorPlanAsync(floor.Id, ct).ConfigureAwait(true);
                    if (plan is { Racks.Count: > 0 })
                    {
                        // Sin parámetro: la primera planta con racks colocados.
                        return (floor, site, floors);
                    }
                }

                fallback ??= (floor, site, floors);
            }
        }

        return fallback;
    }
}
