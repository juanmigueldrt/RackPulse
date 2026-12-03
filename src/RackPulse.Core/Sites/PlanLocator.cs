using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Core.Sites;

/// <summary>
/// Búsqueda de local, planta y rack en el plano (compartida por los ViewModels de ORC-187). Vive en Core desde OPT-B0
/// (ORC-240) para que los benchmarks xUnit midan exactamente el mismo código que la app.
/// </summary>
/// <remarks>
/// OPT-B1 (ORC-240): delega en <see cref="ISiteQueryService.LocatePlanAsync"/>, que en SQLite resuelve la planta con dos
/// consultas (plantas candidatas de la organización activa + local) en lugar de recorrer locales y plantas cargando un
/// <see cref="FloorPlanDto"/> completo por planta (N+1). La semántica es la de siempre: <see cref="FloorId"/> → esa planta;
/// <see cref="RackId"/> → la planta donde está colocado; cualquier otro parámetro → la primera planta; respaldo, la primera.
/// </remarks>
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
        ArgumentNullException.ThrowIfNull(sites);
        var location = parameter switch
        {
            FloorId floorId => await sites.LocatePlanAsync(floorId, null, ct).ConfigureAwait(true),
            // ORC-253: un local abre su primera planta por nivel; sin plantas devuelve nulo (nunca cae en otro local).
            SiteId siteId => await LocateSiteAsync(sites, siteId, ct).ConfigureAwait(true),
            RackId rackId => await sites.LocatePlanAsync(null, rackId, ct).ConfigureAwait(true),
            _ => await sites.LocatePlanAsync(null, null, ct).ConfigureAwait(true),
        };

        return location is null ? null : (location.Floor, location.Site, location.SiteFloors);
    }

    private static async Task<PlanLocationDto?> LocateSiteAsync(ISiteQueryService sites, SiteId siteId, CancellationToken ct)
    {
        var floors = await sites.GetFloorsAsync(siteId, ct).ConfigureAwait(true);
        var first = floors.OrderBy(f => f.Level).FirstOrDefault();
        return first is null ? null : await sites.LocatePlanAsync(first.Id, null, ct).ConfigureAwait(true);
    }
}
