using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Settings;

/// <summary>
/// Configuración (D28 / L28 y D29 / L29): tema Dark/Light, mapa libre (MapLibre / OSM, sin Mapbox)
/// e importación / exportación manual en JSON del estado en memoria (ADR-002 §10; no es una base de datos).
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>Atribución obligatoria de OpenStreetMap.</summary>
    public const string OsmAttribution = "© OpenStreetMap contributors";

    private const string DefaultStyleUrl = "https://demotiles.maplibre.org/style.json";
    private const string DefaultTileTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";

    private readonly IThemeService _theme;
    private readonly IAppSettingsService _settings;
    private readonly IDataExchangeService _exchange;
    private bool _mapLoaded;

    [ObservableProperty]
    private bool _isAppearanceTab = true;

    [ObservableProperty]
    private bool _isMapLibre = true;

    [ObservableProperty]
    private string _styleUrl = DefaultStyleUrl;

    [ObservableProperty]
    private string _tileUrlTemplate = DefaultTileTemplate;

    [ObservableProperty]
    private string _attribution = OsmAttribution;

    [ObservableProperty]
    private string _latitudeText = "40.4203";

    [ObservableProperty]
    private string _longitudeText = "-3.6880";

    [ObservableProperty]
    private double _zoom = 13;

    [ObservableProperty]
    private string _mapMessage = string.Empty;

    [ObservableProperty]
    private bool _mapMessageIsError;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _exchangeMessage = string.Empty;

    [ObservableProperty]
    private bool _exchangeMessageIsError;

    [ObservableProperty]
    private bool _hasSummary;

    [ObservableProperty]
    private string _summaryTitle = string.Empty;

    [ObservableProperty]
    private string _summaryFile = string.Empty;

    [ObservableProperty]
    private string _summarySites = "0";

    [ObservableProperty]
    private string _summaryRacks = "0";

    [ObservableProperty]
    private string _summaryPorts = "0";

    [ObservableProperty]
    private string _summaryCableRuns = "0";

    [ObservableProperty]
    private string _summaryTime = string.Empty;

    public SettingsViewModel(IThemeService theme, IAppSettingsService settings, IDataExchangeService exchange)
    {
        _theme = theme;
        _settings = settings;
        _exchange = exchange;
    }

    // ===== Apariencia =====

    /// <summary>Tema oscuro activo. Al marcarlo cambia toda la app al instante.</summary>
    public bool IsDarkTheme
    {
        get => _theme.CurrentTheme != ElementTheme.Light;
        set
        {
            if (value && _theme.CurrentTheme == ElementTheme.Light)
            {
                ApplyTheme(ElementTheme.Dark);
            }
        }
    }

    /// <summary>Tema claro activo. Al marcarlo cambia toda la app al instante.</summary>
    public bool IsLightTheme
    {
        get => _theme.CurrentTheme == ElementTheme.Light;
        set
        {
            if (value && _theme.CurrentTheme != ElementTheme.Light)
            {
                ApplyTheme(ElementTheme.Light);
            }
        }
    }

    public bool IsExchangeTab => !IsAppearanceTab;

    // ===== Mapa =====

    public bool IsOsmRaster
    {
        get => !IsMapLibre;
        set
        {
            if (value != !IsMapLibre)
            {
                IsMapLibre = !value;
            }
        }
    }

    public bool HasMapMessage => MapMessage.Length > 0;

    public bool HasExchangeMessage => ExchangeMessage.Length > 0;

    /// <summary>Sin operación de importación / exportación en curso.</summary>
    public bool IsIdle => !IsBusy;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsIdle));

    /// <summary>Resumen legible del centro y zoom, en mono (p. ej. «40.4203, -3.6880 · z13»).</summary>
    public string CenterPreview => string.Create(CultureInfo.InvariantCulture, $"{LatitudeText}, {LongitudeText} · z{Zoom:0.#}");

    public string ProviderPreview => IsMapLibre ? "MapLibre GL · estilo vectorial" : "OpenStreetMap · teselas raster";

    public string EndpointPreview => IsMapLibre ? StyleUrl : TileUrlTemplate;

    partial void OnIsAppearanceTabChanged(bool value) => OnPropertyChanged(nameof(IsExchangeTab));

    partial void OnIsMapLibreChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOsmRaster));
        OnPropertyChanged(nameof(ProviderPreview));
        OnPropertyChanged(nameof(EndpointPreview));
    }

    partial void OnStyleUrlChanged(string value) => OnPropertyChanged(nameof(EndpointPreview));

    partial void OnTileUrlTemplateChanged(string value) => OnPropertyChanged(nameof(EndpointPreview));

    partial void OnLatitudeTextChanged(string value) => OnPropertyChanged(nameof(CenterPreview));

    partial void OnLongitudeTextChanged(string value) => OnPropertyChanged(nameof(CenterPreview));

    partial void OnZoomChanged(double value) => OnPropertyChanged(nameof(CenterPreview));

    partial void OnMapMessageChanged(string value) => OnPropertyChanged(nameof(HasMapMessage));

    partial void OnExchangeMessageChanged(string value) => OnPropertyChanged(nameof(HasExchangeMessage));

    /// <summary>Carga la configuración del mapa (una vez por instancia).</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
        if (_mapLoaded)
        {
            return;
        }

        var map = await _settings.GetMapSettingsAsync().ConfigureAwait(true);
        _mapLoaded = true;
        IsMapLibre = map.Provider != MapProvider.OsmRaster;
        StyleUrl = string.IsNullOrWhiteSpace(map.StyleUrl) ? DefaultStyleUrl : map.StyleUrl;
        TileUrlTemplate = string.IsNullOrWhiteSpace(map.TileUrlTemplate) ? DefaultTileTemplate : map.TileUrlTemplate;
        Attribution = string.IsNullOrWhiteSpace(map.Attribution) ? OsmAttribution : map.Attribution;
        LatitudeText = map.DefaultCenter.Lat.ToString("0.0000", CultureInfo.InvariantCulture);
        LongitudeText = map.DefaultCenter.Lon.ToString("0.0000", CultureInfo.InvariantCulture);
        Zoom = map.DefaultZoom;
    }

    [RelayCommand]
    private void ShowAppearance() => IsAppearanceTab = true;

    [RelayCommand]
    private void ShowExchange() => IsAppearanceTab = false;

    [RelayCommand]
    private async Task SaveMapSettingsAsync()
    {
        if (!TryParseCoordinate(LatitudeText, -90, 90, out var lat))
        {
            SetMapMessage("Latitud no válida: usa grados decimales entre -90 y 90 (p. ej. 40.4203).", isError: true);
            return;
        }

        if (!TryParseCoordinate(LongitudeText, -180, 180, out var lon))
        {
            SetMapMessage("Longitud no válida: usa grados decimales entre -180 y 180 (p. ej. -3.6880).", isError: true);
            return;
        }

        if (double.IsNaN(Zoom) || Zoom < 0 || Zoom > 22)
        {
            SetMapMessage("El zoom inicial debe estar entre 0 y 22.", isError: true);
            return;
        }

        var styleUrl = StyleUrl.Trim();
        var tiles = TileUrlTemplate.Trim();
        if (IsMapLibre && !IsHttpUrl(styleUrl))
        {
            SetMapMessage("La URL del estilo MapLibre debe empezar por https:// o http://.", isError: true);
            return;
        }

        if (!IsMapLibre && (!IsHttpUrl(tiles) || !tiles.Contains("{z}", StringComparison.Ordinal)
            || !tiles.Contains("{x}", StringComparison.Ordinal) || !tiles.Contains("{y}", StringComparison.Ordinal)))
        {
            SetMapMessage("La plantilla de teselas debe ser una URL con {z}, {x} e {y}.", isError: true);
            return;
        }

        if (styleUrl.Contains("mapbox", StringComparison.OrdinalIgnoreCase) || tiles.Contains("mapbox", StringComparison.OrdinalIgnoreCase))
        {
            SetMapMessage("Mapbox no está soportado: usa MapLibre u OpenStreetMap.", isError: true);
            return;
        }

        // La atribución de OSM es obligatoria (ADR-002 §10).
        var attribution = Attribution.Trim();
        if (!attribution.Contains("OpenStreetMap", StringComparison.OrdinalIgnoreCase))
        {
            attribution = attribution.Length == 0 ? OsmAttribution : $"{OsmAttribution} · {attribution}";
        }

        Attribution = attribution;
        var dto = new MapSettingsDto(
            IsMapLibre ? MapProvider.MapLibreVector : MapProvider.OsmRaster,
            styleUrl,
            tiles,
            attribution,
            new GeoPoint(lat, lon),
            Zoom);

        await _settings.SaveMapSettingsAsync(dto).ConfigureAwait(true);
        SetMapMessage("Ajustes de mapa guardados en memoria.", isError: false);
    }

    // ===== Importar / Exportar =====

    /// <summary>Exporta el estado en memoria al flujo indicado y muestra el resumen.</summary>
    /// <param name="destination">Flujo de escritura (archivo elegido o de respaldo).</param>
    /// <param name="fileLabel">Ruta o nombre del archivo, para mostrarlo.</param>
    public async Task ExportAsync(Stream destination, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(destination);
        IsBusy = true;
        try
        {
            var summary = await _exchange.ExportAsync(destination).ConfigureAwait(true);
            ShowSummary("Exportación completada", fileLabel, summary);
            SetExchangeMessage("Instantánea JSON exportada.", isError: false);
        }
        catch (Exception ex)
        {
            SetExchangeMessage($"No se pudo exportar: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Sustituye el estado en memoria por el JSON del flujo y muestra el resumen.</summary>
    /// <param name="source">Flujo de lectura del archivo JSON.</param>
    /// <param name="fileLabel">Ruta o nombre del archivo, para mostrarlo.</param>
    public async Task ImportAsync(Stream source, string fileLabel)
    {
        ArgumentNullException.ThrowIfNull(source);
        IsBusy = true;
        try
        {
            var summary = await _exchange.ImportAsync(source).ConfigureAwait(true);
            ShowSummary("Importación completada", fileLabel, summary);
            SetExchangeMessage("Estado en memoria sustituido por el JSON importado. Vuelve a abrir las pantallas para ver los datos nuevos.", isError: false);
        }
        catch (Exception ex)
        {
            SetExchangeMessage($"No se pudo importar el JSON: {ex.Message}", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Muestra un mensaje en la sección de importar / exportar.</summary>
    public void SetExchangeMessage(string message, bool isError)
    {
        ExchangeMessageIsError = isError;
        ExchangeMessage = message;
    }

    private void ShowSummary(string title, string fileLabel, ExportSummaryDto summary)
    {
        var culture = CultureInfo.CurrentCulture;
        SummaryTitle = title;
        SummaryFile = fileLabel;
        SummarySites = summary.Sites.ToString(culture);
        SummaryRacks = summary.Racks.ToString(culture);
        SummaryPorts = summary.Ports.ToString(culture);
        SummaryCableRuns = summary.CableRuns.ToString(culture);
        SummaryTime = summary.Timestamp.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", culture);
        HasSummary = true;
    }

    private void ApplyTheme(ElementTheme theme)
    {
        _theme.SetTheme(theme);
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(IsLightTheme));
    }

    private void SetMapMessage(string message, bool isError)
    {
        MapMessageIsError = isError;
        MapMessage = message;
    }

    private static bool TryParseCoordinate(string text, double min, double max, out double value)
    {
        var normalized = (text ?? string.Empty).Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && value >= min && value <= max;
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
