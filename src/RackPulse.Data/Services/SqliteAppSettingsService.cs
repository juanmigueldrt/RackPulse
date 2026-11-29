using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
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

    /// <summary>Configuración por defecto (MapLibre GL + OpenStreetMap, centrada en Madrid), igual que la Fase 1.</summary>
    public static MapSettingsDto DefaultMapSettings { get; } = new(
        MapProvider.MapLibreVector,
        "https://demotiles.maplibre.org/style.json",
        "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
        "© OpenStreetMap contributors",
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
        if (settings.StyleUrl.Contains("mapbox", StringComparison.OrdinalIgnoreCase)
            || settings.TileUrlTemplate.Contains("mapbox", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Mapbox no está soportado: usa MapLibre GL u OpenStreetMap.", nameof(settings));
        }
        if (string.IsNullOrWhiteSpace(settings.Attribution))
        {
            throw new ArgumentException("La atribución del mapa es obligatoria.", nameof(settings));
        }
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
