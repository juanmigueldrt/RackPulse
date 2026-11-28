using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Configuración del mapa en memoria (solo proveedores libres; nunca se persiste).</summary>
public sealed class MockAppSettingsService : IAppSettingsService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockAppSettingsService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<MapSettingsDto> GetMapSettingsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult(_store.MapSettings);
        }
    }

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
        lock (_store.Gate)
        {
            _store.MapSettings = settings;
            _store.Log(ActivitySeverity.Info, ActivityCategory.Settings,
                $"Mapa: {settings.Provider} · zoom {settings.DefaultZoom:0.#}", "Configuración · Apariencia y mapa");
        }
        return Task.CompletedTask;
    }
}
