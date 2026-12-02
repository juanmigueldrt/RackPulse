using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Data.Organizations;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// UX · ORC-235: ajuste del punto (pin) de un local sobre el mapa.
public sealed partial class SqliteWorkspaceCommandService
{
    /// <summary>Diferencia mínima (grados) para considerar que el pin se movió.</summary>
    internal const double SiteLocationEpsilon = 1e-7;

    /// <inheritdoc />
    public Task<CommandResult<SiteDto>> UpdateSiteLocationAsync(SiteId siteId, GeoPoint location, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var lat = location.Lat;
            var lon = location.Lon;
            if (!double.IsFinite(lat) || !double.IsFinite(lon) || lat is < -90 or > 90 || lon is < -180 or > 180)
                return CommandGuard.Invalid<SiteDto>("Las coordenadas del local no son válidas (latitud −90…90, longitud −180…180).", siteId.Value);

            if (await _gate.CheckAsync<SiteDto>(Permission.EditRacks, "mover la ubicación de este local", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false) is { } denied)
                return denied;

            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            return await _factory.WriteAsync(async (db, token) =>
            {
                var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId.Value, token).ConfigureAwait(false);
                // Un local de otra organización se trata como inexistente (no se revela ni se modifica).
                if (site is null || site.OrganizationId != scope.Id)
                    return CommandResult<SiteDto>.NotFound("El local no existe en la organización activa.", siteId.Value);

                if (site.HasLocation && Math.Abs(site.Latitude - lat) < SiteLocationEpsilon && Math.Abs(site.Longitude - lon) < SiteLocationEpsilon)
                    return CommandResult<SiteDto>.Ok(await SiteDtoAsync(db, site, token).ConfigureAwait(false));

                var before = site.HasLocation ? FormatCoordinates(site.Latitude, site.Longitude) : "sin ubicación";
                site.Latitude = lat;
                site.Longitude = lon;
                site.HasLocation = true;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Ubicación del local movida en el mapa: {before} → {FormatCoordinates(lat, lon)}", site.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<SiteDto>.Ok(await SiteDtoAsync(db, site, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<SiteDto>> ClearSiteLocationAsync(SiteId siteId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<SiteDto>(Permission.EditRacks, "quitar el pin de este local del mapa", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false) is { } denied)
                return denied;

            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var changed = false;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId.Value, token).ConfigureAwait(false);
                if (site is null || site.OrganizationId != scope.Id)
                    return CommandResult<SiteDto>.NotFound("El local no existe en la organización activa.", siteId.Value);

                // Idempotente: sin cambios ni actividad si ya estaba sin ubicación. Latitude/Longitude se conservan.
                if (site.HasLocation)
                {
                    site.HasLocation = false;
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                        "Ubicación del local eliminada del mapa", site.Name, ct: token).ConfigureAwait(false);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                    changed = true;
                }
                return CommandResult<SiteDto>.Ok(await SiteDtoAsync(db, site, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && changed) NotifyDataChanged();
            return result;
        });

    private static string FormatCoordinates(double lat, double lon)
        => string.Create(CultureInfo.InvariantCulture, $"{lat:0.000000}, {lon:0.000000}");
}
