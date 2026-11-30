using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>
/// Configuración del mapa en memoria (solo proveedores libres; nunca se persiste). UX · ORC-235: OpenStreetMap Raster es
/// el mapa por defecto y las URLs se validan con las mismas reglas que <c>RackPulse.Core.Maps.MapTileTemplateValidator</c>
/// (el proyecto Mock no referencia Core, así que se replican aquí de forma compacta).
/// </summary>
public sealed class MockAppSettingsService : IAppSettingsService
{
    /// <summary>Plantilla raster de OpenStreetMap.</summary>
    public const string OsmTileTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";

    /// <summary>Atribución de OpenStreetMap.</summary>
    public const string OsmAttribution = "© OpenStreetMap contributors";

    private const string LegacyDemoStyleUrl = "https://demotiles.maplibre.org/style.json";

    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockAppSettingsService(MockWorkspaceStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        lock (_store.Gate)
        {
            // Igual que UxDataUpgrade: la semilla demo MapLibre intacta pasa a OpenStreetMap Raster.
            var s = _store.MapSettings;
            if (s.Provider == MapProvider.MapLibreVector && string.Equals(s.StyleUrl, LegacyDemoStyleUrl, StringComparison.OrdinalIgnoreCase))
            {
                _store.MapSettings = s with { Provider = MapProvider.OsmRaster, TileUrlTemplate = OsmTileTemplate, Attribution = OsmAttribution };
            }
        }
    }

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
        var tile = settings.TileUrlTemplate?.Trim() ?? string.Empty;
        if (!IsSafeUrl(tile, requirePlaceholders: true))
        {
            throw new ArgumentException("La plantilla de teselas no es válida: usa http(s) con {z}, {x} e {y} exactamente una vez (Mapbox no está soportado).", nameof(settings));
        }
        var style = settings.StyleUrl?.Trim() ?? string.Empty;
        if ((style.Length > 0 || settings.Provider == MapProvider.MapLibreVector) && !IsSafeUrl(style, requirePlaceholders: false))
        {
            throw new ArgumentException("La URL del estilo del mapa no es válida.", nameof(settings));
        }
        var attribution = string.IsNullOrWhiteSpace(settings.Attribution) ? OsmAttribution : settings.Attribution.Trim();
        if (attribution.Length > 256 || attribution.IndexOfAny(new[] { '<', '>' }) >= 0 || attribution.Any(char.IsControl))
        {
            throw new ArgumentException("La atribución debe ser texto plano de 1 a 256 caracteres, sin < ni >.", nameof(settings));
        }
        settings = settings with { StyleUrl = style, TileUrlTemplate = tile, Attribution = attribution };
        lock (_store.Gate)
        {
            _store.MapSettings = settings;
            _store.Log(ActivitySeverity.Info, ActivityCategory.Settings,
                $"Mapa: {settings.Provider} · zoom {settings.DefaultZoom:0.#}", "Configuración · Apariencia y mapa");
        }
        return Task.CompletedTask;
    }

    private static bool IsSafeUrl(string value, bool requirePlaceholders)
    {
        if (value.Length is < 12 or > 512) return false;
        if (value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '\'' or '`' or '\\')) return false;
        if (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
        if (value.Contains("mapbox", StringComparison.OrdinalIgnoreCase)) return false;
        var candidate = value;
        if (requirePlaceholders)
        {
            foreach (var token in new[] { "{z}", "{x}", "{y}" })
            {
                var first = candidate.IndexOf(token, StringComparison.Ordinal);
                if (first < 0 || candidate.IndexOf(token, first + token.Length, StringComparison.Ordinal) >= 0) return false;
                candidate = candidate.Replace(token, "0", StringComparison.Ordinal);
            }
        }
        if (candidate.Contains('{') || candidate.Contains('}')) return false;
        return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);
    }
}
