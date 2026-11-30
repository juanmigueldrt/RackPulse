using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Security;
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
    private readonly IInfrastructureJsonPortService? _infrastructurePort;
    private readonly IRackQueryService? _rackQuery;
    private readonly ILocalizationService? _localization;
    private readonly ICurrentUserService? _session;
    private bool _mapLoaded;
    private bool _syncingLanguage;

    /// <summary>
    /// Confirmación del último cambio de idioma: cambiar de idioma recarga la página, así que el mensaje se entrega al
    /// ViewModel nuevo (una sola vez).
    /// </summary>
    private static (string Message, bool IsError)? s_pendingLanguageMessage;

    [ObservableProperty]
    private int _selectedLanguageIndex;

    [ObservableProperty]
    private string _languageMessage = string.Empty;

    [ObservableProperty]
    private bool _languageMessageIsError;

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

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="theme">Tema.</param>
    /// <param name="settings">Ajustes.</param>
    /// <param name="exchange">Copia completa heredada (rackpulse-sqlite).</param>
    /// <param name="infrastructurePort">Intercambio JSON versionado de infraestructura (ORC-202); opcional mientras no esté registrado.</param>
    /// <param name="rackQuery">Consulta de racks para el selector de «Exportar un rack»; opcional.</param>
    public SettingsViewModel(
        IThemeService theme,
        IAppSettingsService settings,
        IDataExchangeService exchange,
        IInfrastructureJsonPortService? infrastructurePort = null,
        IRackQueryService? rackQuery = null,
        ILocalizationService? localization = null,
        ICurrentUserService? session = null)
    {
        _localization = localization;
        _session = session;
        _syncingLanguage = true;
        _selectedLanguageIndex = IndexOfLanguage(localization?.CurrentLanguage);
        _syncingLanguage = false;
        if (s_pendingLanguageMessage is { } pending)
        {
            s_pendingLanguageMessage = null;
            _languageMessage = pending.Message;
            _languageMessageIsError = pending.IsError;
        }

        _theme = theme;
        _settings = settings;
        _exchange = exchange;
        _infrastructurePort = infrastructurePort;
        _rackQuery = rackQuery;
    }

    // ===== Idioma del perfil (P3 · ORC-222) =====

    /// <summary>Opciones del selector, en el orden de <see cref="SupportedLanguages.All"/>.</summary>
    public IReadOnlyList<string> LanguageOptions { get; } = SupportedLanguages.All.Select(LocalizationService.SelectorLabelOf).ToList();

    /// <summary>Hay confirmación o error que mostrar.</summary>
    public bool HasLanguageMessage => !string.IsNullOrEmpty(LanguageMessage);

    /// <summary>Gravedad del InfoBar del idioma.</summary>
    public Microsoft.UI.Xaml.Controls.InfoBarSeverity LanguageMessageSeverity => LanguageMessageIsError
        ? Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error
        : Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success;

    /// <summary>Usuario al que se aplica el idioma («Laura Gómez · laura@…»), o el aviso de sin sesión.</summary>
    public string LanguageProfileText => _session?.CurrentUser is { } user
        ? $"{user.Name} · {user.Email}"
        : Text("Language_NoSession", "Sin sesión activa: el idioma se aplica ahora pero no se guarda en ningún perfil.");

    partial void OnLanguageMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasLanguageMessage));
    }

    partial void OnLanguageMessageIsErrorChanged(bool value)
    {
        OnPropertyChanged(nameof(LanguageMessageSeverity));
    }

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        if (_syncingLanguage || value < 0 || value >= SupportedLanguages.All.Count)
        {
            return;
        }

        _ = ChangeLanguageAsync(SupportedLanguages.All[value]);
    }

    /// <summary>Aplica el idioma elegido, lo guarda en el perfil activo (con su entrada de Actividad) y confirma.</summary>
    /// <param name="language">Código.</param>
    /// <returns>Tarea.</returns>
    public async Task ChangeLanguageAsync(string language)
    {
        if (_localization is null || string.Equals(_localization.CurrentLanguage, language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var label = LocalizationService.SelectorLabelOf(language);
        try
        {
            // El mensaje se prepara antes: aplicar el idioma recarga esta página y lo recoge el ViewModel nuevo.
            s_pendingLanguageMessage = (string.Format(
                CultureInfo.CurrentCulture,
                LocalizationService.Lookup("Language_Changed", language) ?? "Idioma cambiado a {0}.",
                label), false);
            var result = await _localization.SetLanguageAsync(language, persistForCurrentUser: true);
            if (!result.Succeeded)
            {
                var message = string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationService.Lookup("Language_ChangeFailed", language) ?? "No se pudo cambiar el idioma: {0}",
                    result.ErrorMessage);
                s_pendingLanguageMessage = (message, true);
                LanguageMessageIsError = true;
                LanguageMessage = message;
            }
            else if (s_pendingLanguageMessage is { } pending)
            {
                // Si la página no se recargó (sin navegación activa), se muestra aquí mismo.
                LanguageMessageIsError = false;
                LanguageMessage = pending.Message;
            }
        }
        catch (Exception ex)
        {
            s_pendingLanguageMessage = null;
            LanguageMessageIsError = true;
            LanguageMessage = ex.Message;
        }
    }

    /// <summary>Descarta la confirmación (el InfoBar se cerró).</summary>
    public void DismissLanguageMessage()
    {
        s_pendingLanguageMessage = null;
        LanguageMessage = string.Empty;
    }

    private static int IndexOfLanguage(string? language)
    {
        var index = SupportedLanguages.All.ToList().IndexOf(SupportedLanguages.Normalize(language));
        return index < 0 ? 0 : index;
    }

    private string Text(string key, string fallback)
    {
        var text = _localization?.GetString(key);
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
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

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CanUseInfrastructurePort));
        OnPropertyChanged(nameof(CanExportRack));
    }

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
        await RefreshRacksAsync().ConfigureAwait(true);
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
    // ===== Infraestructura JSON versionada (ORC-202) =====

    /// <summary>Racks para el selector de «Exportar un rack concreto».</summary>
    public ObservableCollection<RackSummaryDto> ExportableRacks { get; } = new();

    /// <summary>El servicio de intercambio JSON de infraestructura está registrado.</summary>
    public bool IsInfrastructurePortAvailable => _infrastructurePort is not null;

    /// <summary>Aviso si falta el registro DI del servicio.</summary>
    public bool IsInfrastructurePortMissing => _infrastructurePort is null;

    /// <summary>Se puede usar el intercambio JSON ahora mismo.</summary>
    public bool CanUseInfrastructurePort => IsInfrastructurePortAvailable && !IsBusy;

    /// <summary>Hay racks y se puede exportar uno.</summary>
    public bool CanExportRack => CanUseInfrastructurePort && ExportableRacks.Count > 0;

    /// <summary>Recarga la lista de racks exportables.</summary>
    /// <returns>Tarea.</returns>
    public async Task RefreshRacksAsync()
    {
        if (_rackQuery is null)
        {
            return;
        }

        try
        {
            var racks = await _rackQuery.GetRacksAsync().ConfigureAwait(true);
            ExportableRacks.Clear();
            foreach (var rack in racks.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                ExportableRacks.Add(rack);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsViewModel: no se pudieron cargar los racks: {ex.Message}");
        }

        OnPropertyChanged(nameof(CanExportRack));
    }

    /// <summary>Genera el JSON de toda la infraestructura, o nulo si falla (el mensaje queda en el InfoBar).</summary>
    /// <returns>JSON o nulo.</returns>
    public Task<string?> ExportInfrastructureJsonAsync()
        => RunInfrastructureAsync(port => port.ExportAllToJsonAsync(), "No se pudo exportar la infraestructura");

    /// <summary>Genera el JSON autocontenido de un rack, o nulo si falla.</summary>
    /// <param name="rackId">Rack.</param>
    /// <returns>JSON o nulo.</returns>
    public Task<string?> ExportRackJsonAsync(Guid rackId)
        => RunInfrastructureAsync(port => port.ExportRackToJsonAsync(rackId), "No se pudo exportar el rack");

    /// <summary>Calcula el resumen previo de una importación sin escribir.</summary>
    /// <param name="json">Contenido del archivo.</param>
    /// <param name="mode">Modo.</param>
    /// <returns>Resumen.</returns>
    public Task<InfrastructureImportSummaryDto> PreviewInfrastructureImportAsync(string json, InfrastructureImportMode mode)
        => RequirePort().PreviewImportFromJsonAsync(json, mode);

    /// <summary>Aplica una importación ya revisada y deja el resultado en el InfoBar.</summary>
    /// <param name="json">Contenido del archivo.</param>
    /// <param name="mode">Modo.</param>
    /// <param name="fileLabel">Ruta o nombre del archivo.</param>
    /// <returns>Verdadero si se confirmó.</returns>
    public async Task<bool> ApplyInfrastructureImportAsync(string json, InfrastructureImportMode mode, string fileLabel)
    {
        var port = RequirePort();
        IsBusy = true;
        try
        {
            var result = await port.ApplyImportFromJsonAsync(json, mode).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                SetExchangeMessage(result.ErrorMessage ?? "La importación no se pudo aplicar.", isError: true);
                return false;
            }

            var s = result.Summary;
            var created = s.Changes.Sum(c => c.ToCreate);
            var overwritten = s.Changes.Sum(c => c.ToOverwrite);
            var deleted = s.TotalToDelete;
            var warnings = s.Validation.Warnings.Count;
            var tail = (deleted > 0 ? $", {deleted:N0} eliminadas" : string.Empty)
                + (warnings > 0 ? $" · {warnings} aviso(s) PoE/IP/MAC" : string.Empty);
            SetExchangeMessage(
                $"Importado «{Path.GetFileName(fileLabel)}»: {s.RacksToCreate + s.RacksToOverwrite} racks, {s.DevicesToCreate + s.DevicesToOverwrite} equipos, {s.ConnectionsToCreate + s.ConnectionsToOverwrite} conexiones · {created:N0} filas nuevas, {overwritten:N0} sobrescritas{tail}.",
                isError: false);
            await RefreshRacksAsync().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {
            SetExchangeMessage($"No se pudo importar la infraestructura: {ex.Message}", isError: true);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<string?> RunInfrastructureAsync(Func<IInfrastructureJsonPortService, Task<string>> work, string errorPrefix)
    {
        var port = RequirePort();
        IsBusy = true;
        try
        {
            return await work(port).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            SetExchangeMessage($"{errorPrefix}: {ex.Message}", isError: true);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private IInfrastructureJsonPortService RequirePort()
        => _infrastructurePort ?? throw new InvalidOperationException("El intercambio JSON de infraestructura no está registrado (falta IInfrastructureJsonPortService en AddSqliteData).");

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
