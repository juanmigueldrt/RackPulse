using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;
using RackPulse.Core.Maps;

namespace RackPulse.App.ViewModels.Settings;

/// <summary>
/// Configuración (D28 / L28 y D29 / L29): tema Dark/Light, «Conectar otro mapa» (UX · ORC-235: OpenStreetMap Raster por
/// defecto o una plantilla de teselas XYZ validada con <see cref="MapTileTemplateValidator"/>, persistida en SQLite) e
/// importación / exportación manual en JSON.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    /// <summary>Atribución obligatoria de OpenStreetMap.</summary>
    public const string OsmAttribution = MapTileTemplateValidator.OsmAttribution;

    private const string DefaultTileTemplate = MapTileTemplateValidator.OsmTileTemplate;

    private readonly IThemeService _theme;
    private readonly IAppSettingsService _settings;
    private readonly IDataExchangeService _exchange;
    private readonly IInfrastructureJsonPortService? _infrastructurePort;
    private readonly IRackQueryService? _rackQuery;
    private readonly ILocalizationService? _localization;
    private readonly ICurrentUserService? _session;
    private readonly ISettingsCommandService? _settingsCommands;
    private bool _mapLoaded;

    // URL de estilo vectorial heredada: ya no se edita (el mapa de Locales es raster) pero se conserva al guardar.
    private string _storedStyleUrl = string.Empty;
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

    /// <summary>UX · ORC-235: hay un mapa personalizado guardado (si no, OpenStreetMap Raster por defecto).</summary>
    [ObservableProperty]
    private bool _isCustomMapActive;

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
        ICurrentUserService? session = null,
        ISettingsCommandService? settingsCommands = null)
    {
        _localization = localization;
        _session = session;
        _settingsCommands = settingsCommands;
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

    /// <summary>Estado del mapa guardado: «OpenStreetMap Raster (por defecto)» o «Mapa personalizado».</summary>
    public string MapStatusText => IsCustomMapActive
        ? Text("Settings_MapStatusCustom", "Mapa personalizado activo")
        : Text("Settings_MapStatusOsm", "OpenStreetMap Raster (por defecto)");

    /// <summary>Proveedor que se verá en Locales con la plantilla escrita (vista previa en vivo).</summary>
    public string ProviderPreview => MapTileTemplateValidator.IsDefaultOsmTemplate(TileUrlTemplate)
        ? "OpenStreetMap Raster · OSM"
        : Text("SitesMap_ProviderCustom", "Mapa personalizado");

    public string EndpointPreview => TileUrlTemplate;

    partial void OnIsAppearanceTabChanged(bool value) => OnPropertyChanged(nameof(IsExchangeTab));

    partial void OnIsCustomMapActiveChanged(bool value) => OnPropertyChanged(nameof(MapStatusText));

    partial void OnTileUrlTemplateChanged(string value)
    {
        OnPropertyChanged(nameof(EndpointPreview));
        OnPropertyChanged(nameof(ProviderPreview));
    }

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
        ApplyLoadedMap(map);
    }

    private void ApplyLoadedMap(MapSettingsDto map)
    {
        _storedStyleUrl = map.StyleUrl ?? string.Empty;
        TileUrlTemplate = string.IsNullOrWhiteSpace(map.TileUrlTemplate) ? DefaultTileTemplate : map.TileUrlTemplate;
        Attribution = string.IsNullOrWhiteSpace(map.Attribution) ? OsmAttribution : map.Attribution;
        LatitudeText = map.DefaultCenter.Lat.ToString("0.0000", CultureInfo.InvariantCulture);
        LongitudeText = map.DefaultCenter.Lon.ToString("0.0000", CultureInfo.InvariantCulture);
        Zoom = map.DefaultZoom;
        IsCustomMapActive = !MapTileTemplateValidator.IsDefaultOsmTemplate(TileUrlTemplate);
    }

    [RelayCommand]
    private void ShowAppearance() => IsAppearanceTab = true;

    [RelayCommand]
    private void ShowExchange() => IsAppearanceTab = false;

    /// <summary>
    /// Valida una plantilla de teselas con las mismas reglas que el backend y devuelve el mensaje localizado del error.
    /// </summary>
    /// <param name="template">Plantilla.</param>
    /// <param name="message">Mensaje de error localizado (vacío si es válida).</param>
    /// <returns>Verdadero si la plantilla es segura.</returns>
    public bool TryValidateMapTemplate(string? template, out string message)
    {
        var check = MapTileTemplateValidator.ValidateTileTemplate(template);
        message = check.IsValid ? string.Empty : Text(check.ErrorKey, MapTileTemplateValidator.DescribeError(check.ErrorKey));
        return check.IsValid;
    }

    [RelayCommand]
    private async Task SaveMapSettingsAsync()
    {
        if (!TryReadCenter(out var center, out var zoom))
        {
            return;
        }

        // UX · ORC-235: misma validación segura que el backend (sin javascript:, data:, HTML, credenciales ni {s}).
        if (!TryValidateMapTemplate(TileUrlTemplate, out var templateError))
        {
            SetMapMessage(templateError, isError: true);
            return;
        }

        var tiles = TileUrlTemplate.Trim();
        var attribution = MapTileTemplateValidator.ResolveAttribution(Attribution);
        // Con las teselas de OpenStreetMap su atribución es obligatoria (ADR-002 §10).
        if (MapTileTemplateValidator.IsDefaultOsmTemplate(tiles) && !attribution.Contains("OpenStreetMap", StringComparison.OrdinalIgnoreCase))
        {
            attribution = $"{OsmAttribution} · {attribution}";
        }

        var attributionCheck = MapTileTemplateValidator.ValidateAttribution(attribution);
        if (!attributionCheck.IsValid)
        {
            SetMapMessage(Text(attributionCheck.ErrorKey, MapTileTemplateValidator.DescribeError(attributionCheck.ErrorKey)), isError: true);
            return;
        }

        var dto = new MapSettingsDto(MapProvider.OsmRaster, SafeStyleUrl(), tiles, attributionCheck.Normalized, center, zoom);
        if (await PersistMapAsync(dto).ConfigureAwait(true))
        {
            Attribution = dto.Attribution;
            TileUrlTemplate = dto.TileUrlTemplate;
            IsCustomMapActive = !MapTileTemplateValidator.IsDefaultOsmTemplate(dto.TileUrlTemplate);
            // UX · ORC-235: la configuración se guarda en la base SQLite local (antes decía «en memoria», que era engañoso).
            SetMapMessage(Text("Settings_MapSaved", "Mapa guardado en la base de datos local. Locales lo usará al abrirse."), isError: false);
        }
    }

    /// <summary>
    /// UX · ORC-235: vuelve a OpenStreetMap Raster (plantilla y atribución OSM), conserva centro y zoom y guarda al instante.
    /// </summary>
    [RelayCommand]
    private async Task RestoreOsmDefaultsAsync()
    {
        if (!TryReadCenter(out var center, out var zoom))
        {
            return;
        }

        var dto = new MapSettingsDto(MapProvider.OsmRaster, SafeStyleUrl(), DefaultTileTemplate, OsmAttribution, center, zoom);
        if (await PersistMapAsync(dto).ConfigureAwait(true))
        {
            TileUrlTemplate = DefaultTileTemplate;
            Attribution = OsmAttribution;
            IsCustomMapActive = false;
            SetMapMessage(Text("Settings_MapRestored", "Restaurado OpenStreetMap Raster por defecto (centro y zoom conservados)."), isError: false);
        }
    }

    private bool TryReadCenter(out GeoPoint center, out double zoom)
    {
        center = default;
        zoom = Zoom;
        if (!TryParseCoordinate(LatitudeText, -90, 90, out var lat))
        {
            SetMapMessage(Text("Settings_MapLatitudeInvalid", "Latitud no válida: usa grados decimales entre -90 y 90 (p. ej. 40.4203)."), isError: true);
            return false;
        }

        if (!TryParseCoordinate(LongitudeText, -180, 180, out var lon))
        {
            SetMapMessage(Text("Settings_MapLongitudeInvalid", "Longitud no válida: usa grados decimales entre -180 y 180 (p. ej. -3.6880)."), isError: true);
            return false;
        }

        if (double.IsNaN(Zoom) || Zoom < 0 || Zoom > 22)
        {
            SetMapMessage(Text("Settings_MapZoomInvalid", "El zoom inicial debe estar entre 0 y 22."), isError: true);
            return false;
        }

        center = new GeoPoint(lat, lon);
        return true;
    }

    // La URL de estilo heredada solo se conserva si sigue siendo segura; si no, se guarda vacía (el mapa es raster).
    private string SafeStyleUrl()
    {
        var style = MapTileTemplateValidator.ValidateStyleUrl(_storedStyleUrl);
        return style.IsValid ? style.Normalized : string.Empty;
    }

    /// <summary>Persiste en SQLite (comando con permisos y Actividad); muestra el error si falla.</summary>
    private async Task<bool> PersistMapAsync(MapSettingsDto dto)
    {
        try
        {
            if (_settingsCommands is not null)
            {
                var result = await _settingsCommands.SaveMapSettingsAsync(dto).ConfigureAwait(true);
                if (result.Failed)
                {
                    SetMapMessage(result.ErrorMessage ?? Text("Settings_MapSaveFailed", "No se pudo guardar el mapa."), isError: true);
                    return false;
                }
            }
            else
            {
                await _settings.SaveMapSettingsAsync(dto).ConfigureAwait(true);
            }

            _storedStyleUrl = dto.StyleUrl;
            return true;
        }
        catch (Exception ex)
        {
            SetMapMessage($"{Text("Settings_MapSaveFailed", "No se pudo guardar el mapa.")} {ex.Message}", isError: true);
            return false;
        }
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
            // OPT-B2 · B5: los DTO son records; cada rack sin cambios conserva la instancia ya mostrada (igualdad de
            // valor) y la colección se sincroniza de forma incremental: si nada cambió no hay notificaciones y el
            // ComboBox conserva la selección (antes Clear() la perdía en cada recarga).
            var existing = new Dictionary<RackSummaryDto, RackSummaryDto>();
            foreach (var shown in ExportableRacks)
            {
                existing.TryAdd(shown, shown);
            }

            var desired = racks
                .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => existing.TryGetValue(r, out var same) ? same : r)
                .ToList();
            ObservableCollectionSync.Sync(ExportableRacks, desired);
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

}
