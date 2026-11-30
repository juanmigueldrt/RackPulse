using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Maps;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="IAppSettingsService"/> sobre la fila única <c>AppSettings</c> (solo proveedores de mapas libres).</summary>
public sealed class SqliteAppSettingsService : IAppSettingsService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteAppSettingsService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    /// <summary>
    /// Configuración por defecto (UX · ORC-235): OpenStreetMap Raster con su atribución, centrada en Madrid. La URL de
    /// estilo vectorial se conserva solo como dato heredado; la vista de mapas usa siempre la plantilla raster.
    /// </summary>
    public static MapSettingsDto DefaultMapSettings { get; } = new(
        MapProvider.OsmRaster,
        "https://demotiles.maplibre.org/style.json",
        MapTileTemplateValidator.OsmTileTemplate,
        MapTileTemplateValidator.OsmAttribution,
        new GeoPoint(40.4168, -3.7038),
        6);

    /// <inheritdoc />
    public Task<MapSettingsDto> GetMapSettingsAsync(CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Id == AppSettingsEntity.SingletonId, token).ConfigureAwait(false);
            return s is null
                ? DefaultMapSettings
                : new MapSettingsDto(s.MapProvider, s.MapStyleUrl, s.MapTileUrlTemplate, s.MapAttribution,
                    new GeoPoint(s.MapCenterLatitude, s.MapCenterLongitude), s.MapDefaultZoom);
        }, ct);

    /// <inheritdoc />
    public Task SaveMapSettingsAsync(MapSettingsDto settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        // UX · ORC-235: plantilla, estilo y atribución pasan por el validador puro compartido (sin javascript:, data:,
        // HTML, credenciales ni marcadores desconocidos); la atribución vacía cae en la de OpenStreetMap.
        settings = MapTileTemplateValidator.Normalize(settings, out var errorKey)
            ?? throw new ArgumentException(MapTileTemplateValidator.DescribeError(errorKey), nameof(settings));
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.ManageUsers, "cambiar la configuración del mapa", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Id == AppSettingsEntity.SingletonId, token).ConfigureAwait(false);
            if (s is null)
            {
                s = new AppSettingsEntity();
                db.AppSettings.Add(s);
            }
            s.MapProvider = settings.Provider;
            s.MapStyleUrl = settings.StyleUrl;
            s.MapTileUrlTemplate = settings.TileUrlTemplate;
            s.MapAttribution = settings.Attribution;
            s.MapCenterLatitude = settings.DefaultCenter.Lat;
            s.MapCenterLongitude = settings.DefaultCenter.Lon;
            s.MapDefaultZoom = settings.DefaultZoom;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                $"Mapa: {settings.Provider} · zoom {settings.DefaultZoom:0.#}", "Configuración · Apariencia y mapa", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }
}
