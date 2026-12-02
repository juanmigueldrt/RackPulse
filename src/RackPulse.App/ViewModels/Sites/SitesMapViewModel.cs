using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;
using RackPulse.Core.Maps;

namespace RackPulse.App.ViewModels.Sites;

/// <summary>Tarjeta compacta de un local en el panel izquierdo (textos ya calculados).</summary>
public sealed class SiteCardItem
{
    public SiteCardItem(SiteDto site)
    {
        Site = site;
        FloorsText = site.FloorCount.ToString(CultureInfo.CurrentCulture);
        RacksText = site.RackCount.ToString(CultureInfo.CurrentCulture);
        OutletsText = site.OutletCount.ToString(CultureInfo.CurrentCulture);
        StatusText = string.IsNullOrWhiteSpace(site.Status) ? "Sin estado" : site.Status;
        IsOperational = Controls.Map.SiteLocationTooltip.IsOperational(site.Status);
        HasLocation = site.HasLocation;
        CoordinatesText = site.HasLocation
            ? Controls.Map.SiteLocationTooltip.FormatCoordinates(site.Location)
            : UiText.Get("SitesMap_NoLocationText", "Sin ubicación en el mapa");
        HasFloors = site.FloorCount > 0;

        // P2 · ORC-216: notas visibles en la tarjeta y enlace directo rackpulse://site/{guid}.
        var notes = site.Notes?.Trim();
        HasNotes = !string.IsNullOrEmpty(notes);
        NotesPreview = HasNotes ? notes!.ReplaceLineEndings(" · ") : string.Empty;
        DeepLink = site.Id.Value == Guid.Empty ? string.Empty : RackPulse.Core.Navigation.RackPulseUriParser.Build(RackPulse.Contracts.Navigation.DeepLinkTarget.Site, site.Id.Value);

        // ORC-236: insignia de categoría solo para claves conocidas del catálogo (etiqueta en el idioma de la interfaz).
        var category = SiteCategoryCatalog.Get(site.Category);
        HasCategory = category is not null;
        CategoryText = category?.Label(UiCulture.CurrentLanguage) ?? string.Empty;
    }

    /// <summary>Indica si el local tiene una categoría conocida de <see cref="SiteCategoryCatalog"/> (ORC-236).</summary>
    public bool HasCategory { get; }

    /// <summary>Etiqueta localizada de la categoría del local (vacía si no tiene o es desconocida).</summary>
    public string CategoryText { get; }

    /// <summary>Indica si el local tiene notas (P2 · ORC-216).</summary>
    public bool HasNotes { get; }

    /// <summary>Notas en una sola línea para la tarjeta (vacío si no hay).</summary>
    public string NotesPreview { get; }

    /// <summary>Enlace directo <c>rackpulse://site/{guid}</c> al local.</summary>
    public string DeepLink { get; }

    /// <summary>Identificador del local en formato «D» (para «Copiar ID»).</summary>
    public string IdText => Site.Id.Value.ToString("D");

    public SiteDto Site { get; }
    public SiteId Id => Site.Id;
    public string Name => Site.Name;
    public string City => Site.City;
    public string Address => Site.Address;
    public string StatusText { get; }
    public bool IsOperational { get; }
    public bool IsPending => !IsOperational;
    public string CoordinatesText { get; }

    /// <summary>ORC-251: <c>false</c> = el local no tiene pin en el mapa.</summary>
    public bool HasLocation { get; }
    public string FloorsText { get; }
    public string RacksText { get; }
    public string OutletsText { get; }
    public bool HasFloors { get; }

    /// <summary>Coincidencia de búsqueda en vivo por nombre, ciudad, dirección, estado, notas o categoría (ORC-236).</summary>
    public bool Matches(string query) =>
        string.IsNullOrWhiteSpace(query)
        || Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || City.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Address.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || StatusText.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || NotesPreview.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || SiteCategoryCatalog.MatchesQuery(Site.Category, query);
}

/// <summary>Resultado de guardar el ajuste del pin (la vista lo muestra en su InfoBar).</summary>
/// <param name="IsSuccess">Verdadero si se guardó.</param>
/// <param name="Title">Título localizado.</param>
/// <param name="Message">Detalle.</param>
public sealed record PinFeedbackEventArgs(bool IsSuccess, string Title, string Message);

/// <summary>
/// ViewModel de «Locales» (ORC-186 · D01/L01): lista filtrable de locales, mapa libre y navegación al plano de planta.
/// UX · ORC-235: el mapa es siempre OpenStreetMap Raster (o la plantilla personalizada conectada en Ajustes), sin selector
/// de proveedores, y permite ajustar el punto (pin) de un local arrastrándolo o haciendo clic sobre el mapa.
/// </summary>
public sealed partial class SitesMapViewModel : ObservableObject
{
    private readonly ISiteQueryService _sites;
    private readonly IAppSettingsService _settings;
    private readonly INavigationService _navigation;
    private readonly ISiteCommandService? _commands;
    private readonly ILocalizationService? _localization;
    private readonly List<SiteCardItem> _all = new();
    private CancellationTokenSource? _loadCts;

    /// <summary>OPT-B2 · B5: espera tras la última pulsación antes de filtrar (búsqueda en vivo sin trabajo por tecla).</summary>
    internal const int SearchDebounceMs = 160;
    private CancellationTokenSource? _searchDebounceCts;

    private bool _isLoading;
    private string _searchText = string.Empty;
    private SiteCardItem? _selectedSite;
    private string _countText = string.Empty;
    private string _providerBadgeText = "OSM Raster · OSM";
    private string _attributionText = MapTileTemplateValidator.OsmAttribution;
    private bool _isCustomMap;
    private bool _isEmpty;
    private bool _isOffline;

    // UX · ORC-235: ajuste del pin.
    private bool _isAdjustingPin;
    private SiteId? _adjustingSiteId;
    private string _adjustingSiteName = string.Empty;
    private string _pinPreviewText = string.Empty;
    private GeoPoint? _pinDraft;
    private bool _isSavingPin;

    public SitesMapViewModel(
        ISiteQueryService sites,
        IAppSettingsService settings,
        INavigationService navigation,
        ISiteCommandService? commands = null,
        ILocalizationService? localization = null)
    {
        _sites = sites;
        _settings = settings;
        _navigation = navigation;
        _commands = commands;
        _localization = localization;
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Filtro de búsqueda en vivo.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                // OPT-B2 · B5: borrar el filtro se aplica al instante (también lo usa el código que lo limpia y lee
                // Sites justo después); escribir se agrupa con un debounce de SearchDebounceMs.
                if (_searchText.Length == 0)
                {
                    ApplyFilter();
                }
                else
                {
                    ScheduleFilter();
                }
            }
        }
    }

    /// <summary>Local seleccionado en la lista o en el mapa.</summary>
    public SiteCardItem? SelectedSite
    {
        get => _selectedSite;
        set
        {
            if (SetProperty(ref _selectedSite, value))
            {
                OnPropertyChanged(nameof(HasSelectedSite));
            }
        }
    }

    /// <summary>Verdadero si hay un local seleccionado (botón «Ajustar ubicación en mapa» sobre el mapa).</summary>
    public bool HasSelectedSite => _selectedSite is not null;

    public string CountText
    {
        get => _countText;
        private set => SetProperty(ref _countText, value);
    }

    /// <summary>Insignia informativa del mapa activo («OSM Raster · OSM» o «Mapa personalizado»).</summary>
    public string ProviderBadgeText
    {
        get => _providerBadgeText;
        private set => SetProperty(ref _providerBadgeText, value);
    }

    /// <summary>Atribución visible del mapa activo (texto plano validado).</summary>
    public string AttributionText
    {
        get => _attributionText;
        private set => SetProperty(ref _attributionText, value);
    }

    /// <summary>Verdadero si se usa una plantilla de teselas personalizada conectada desde Ajustes.</summary>
    public bool IsCustomMap
    {
        get => _isCustomMap;
        private set => SetProperty(ref _isCustomMap, value);
    }

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Verdadero si el mapa se pinta en modo esquemático offline.</summary>
    public bool IsOffline
    {
        get => _isOffline;
        set => SetProperty(ref _isOffline, value);
    }

    // ---------------------------------------------------------------- UX · ORC-235: ajuste del pin

    /// <summary>Verdadero mientras se ajusta el punto de un local sobre el mapa.</summary>
    public bool IsAdjustingPin
    {
        get => _isAdjustingPin;
        private set
        {
            if (SetProperty(ref _isAdjustingPin, value))
            {
                OnPropertyChanged(nameof(CanSavePin));
            }
        }
    }

    /// <summary>Local cuyo pin se está ajustando, o nulo.</summary>
    public SiteId? AdjustingSiteId
    {
        get => _adjustingSiteId;
        private set => SetProperty(ref _adjustingSiteId, value);
    }

    /// <summary>Nombre del local cuyo pin se ajusta.</summary>
    public string AdjustingSiteName
    {
        get => _adjustingSiteName;
        private set => SetProperty(ref _adjustingSiteName, value);
    }

    /// <summary>Latitud y longitud en vivo del pin (6 decimales, cultura actual).</summary>
    public string PinPreviewText
    {
        get => _pinPreviewText;
        private set => SetProperty(ref _pinPreviewText, value);
    }

    /// <summary>Posición propuesta del pin (nula hasta que se mueve).</summary>
    public GeoPoint? PinDraft
    {
        get => _pinDraft;
        private set
        {
            if (SetProperty(ref _pinDraft, value))
            {
                OnPropertyChanged(nameof(CanSavePin));
            }
        }
    }

    /// <summary>Verdadero mientras se guarda la nueva posición.</summary>
    public bool IsSavingPin
    {
        get => _isSavingPin;
        private set
        {
            if (SetProperty(ref _isSavingPin, value))
            {
                OnPropertyChanged(nameof(CanSavePin));
            }
        }
    }

    /// <summary>Se puede guardar: hay un ajuste activo, el pin se movió y no hay otro guardado en curso.</summary>
    public bool CanSavePin => IsAdjustingPin && PinDraft is not null && !IsSavingPin;

    /// <summary>Tarjetas visibles (filtradas por <see cref="SearchText"/>).</summary>
    public ObservableCollection<SiteCardItem> Sites { get; } = new();

    /// <summary>Configuración del mapa vigente (siempre raster; plantilla y atribución ya validadas).</summary>
    public MapSettingsDto? MapSettings { get; private set; }

    /// <summary>Los locales visibles cambiaron: la vista los pasa a <c>MapLibreHost.SetSites</c>.</summary>
    public event EventHandler<IReadOnlyList<SiteDto>>? SitesChanged;

    /// <summary>La configuración del mapa cambió: la vista llama a <c>MapLibreHost.SetMapSettings</c>.</summary>
    public event EventHandler<MapSettingsDto>? MapSettingsChanged;

    /// <summary>Petición de centrar un local en el mapa.</summary>
    public event EventHandler<SiteId>? FocusRequested;

    /// <summary>Empieza el ajuste del pin: la vista llama a <c>MapLibreHost.BeginPinAdjust</c>.</summary>
    public event EventHandler<SiteId>? PinAdjustStarted;

    /// <summary>Termina el ajuste del pin; el argumento indica si el marcador vuelve a su posición original.</summary>
    public event EventHandler<bool>? PinAdjustEnded;

    /// <summary>Resultado del guardado del pin (InfoBar de la vista).</summary>
    public event EventHandler<PinFeedbackEventArgs>? PinFeedback;

    /// <summary>Busca la tarjeta cargada de un local (incluidas las ocultas por el filtro), o nulo (P2 · ORC-216).</summary>
    public SiteCardItem? FindCard(SiteId id) => _all.FirstOrDefault(s => s.Id == id);

    /// <summary>Busca un local cargado por id (tooltip).</summary>
    public SiteDto? FindSite(SiteId id) => _all.FirstOrDefault(s => s.Id == id)?.Site;

    /// <summary>
    /// P3 · ORC-223: indica si hay algún otro local cargado (incluidos los ocultos por el filtro) al que mover una planta
    /// de <paramref name="id"/>.
    /// </summary>
    /// <param name="id">Local de origen.</param>
    /// <returns>Verdadero si existe otro local destino.</returns>
    public bool HasOtherSites(SiteId id) => _all.Any(s => s.Id != id);

    /// <summary>P3 · ORC-223: indica si algún local cargado tiene plantas (destinos de «Mover sala»).</summary>
    public bool AnySiteHasFloors => _all.Any(s => s.HasFloors);

    [RelayCommand]
    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        IsLoading = true;
        try
        {
            // UX · ORC-235: la configuración se relee siempre, así un cambio hecho en Ajustes se ve al volver al mapa.
            var sitesTask = _sites.GetSitesAsync(ct);
            var settingsTask = _settings.GetMapSettingsAsync(ct);
            await Task.WhenAll(sitesTask, settingsTask);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _all.Clear();
            _all.AddRange(sitesTask.Result.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new SiteCardItem(s)));

            MapSettings = ToEffectiveSettings(settingsTask.Result);
            PublishSettings();
            ApplyFilter();
        }
        catch (OperationCanceledException)
        {
            // Recarga sustituida por otra.
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private void FocusSite(SiteCardItem? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedSite = item;
        if (item.HasLocation)
        {
            FocusRequested?.Invoke(this, item.Id);
        }
    }

    [RelayCommand]
    private void OpenFloorPlan(SiteCardItem? item)
    {
        if (item is not null)
        {
            OpenFloorPlanFor(item.Id);
        }
    }

    [RelayCommand]
    private void OpenRacks() => _navigation.NavigateTo(PageKeys.Racks);

    /// <summary>Navega al plano de planta del local (el plano abre su primera planta).</summary>
    public void OpenFloorPlanFor(SiteId siteId) => _navigation.NavigateTo(PageKeys.FloorPlan, siteId);

    /// <summary>Selecciona en la lista el local pulsado en el mapa.</summary>
    public void SelectFromMap(SiteId siteId) =>
        SelectedSite = Sites.FirstOrDefault(s => s.Id == siteId) ?? SelectedSite;

    // ---------------------------------------------------------------- UX · ORC-235: ajuste del pin

    /// <summary>Entra en modo ajuste sobre el local (la vista comprueba antes <c>EditRacks</c>).</summary>
    /// <param name="item">Local.</param>
    [RelayCommand]
    private void BeginPinAdjust(SiteCardItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (IsAdjustingPin)
        {
            if (AdjustingSiteId == item.Id)
            {
                return;
            }

            CancelPin();
        }

        SelectedSite = item;
        AdjustingSiteId = item.Id;
        AdjustingSiteName = item.Name;
        PinDraft = null;
        // ORC-251: un local sin ubicación empieza el ajuste en el centro por defecto del mapa.
        PinPreviewText = FormatPin(PinStart(item.Site));
        IsAdjustingPin = true;
        FocusRequested?.Invoke(this, item.Id);
        PinAdjustStarted?.Invoke(this, item.Id);
    }

    /// <summary>Aplica la posición en vivo enviada por el mapa (arrastre o clic) al borrador del pin.</summary>
    /// <param name="siteId">Local del pin movido.</param>
    /// <param name="location">Nueva posición.</param>
    /// <returns>Verdadero si se aceptó.</returns>
    public bool ApplyPinPreview(SiteId siteId, GeoPoint location)
    {
        if (!IsAdjustingPin || AdjustingSiteId != siteId
            || !double.IsFinite(location.Lat) || !double.IsFinite(location.Lon)
            || location.Lat is < -90 or > 90 || location.Lon is < -180 or > 180)
        {
            return false;
        }

        PinDraft = location;
        PinPreviewText = FormatPin(location);
        return true;
    }

    /// <summary>Guarda la nueva posición con <see cref="ISiteCommandService.UpdateSiteLocationAsync"/>.</summary>
    [RelayCommand]
    private async Task SavePinAsync()
    {
        if (!IsAdjustingPin || AdjustingSiteId is not { } siteId || IsSavingPin)
        {
            return;
        }

        if (PinDraft is not { } draft)
        {
            // Nada que guardar: se sale sin tocar la base.
            EndAdjust(revert: true);
            return;
        }

        if (_commands is null)
        {
            PinFeedback?.Invoke(this, new PinFeedbackEventArgs(false,
                Text("MapPin_SaveFailed", "No se pudo guardar la ubicación"),
                Text("MapPin_Unavailable", "El servicio de locales no está disponible.")));
            return;
        }

        IsSavingPin = true;
        try
        {
            var result = await _commands.UpdateSiteLocationAsync(siteId, draft).ConfigureAwait(true);
            if (result.Failed)
            {
                PinFeedback?.Invoke(this, new PinFeedbackEventArgs(false,
                    Text("MapPin_SaveFailed", "No se pudo guardar la ubicación"), result.ErrorMessage ?? string.Empty));
                return;
            }

            var name = AdjustingSiteName;
            EndAdjust(revert: false);
            await LoadAsync().ConfigureAwait(true);
            if (FindCard(siteId) is not null)
            {
                if (Sites.All(s => s.Id != siteId))
                {
                    SearchText = string.Empty;
                }

                FocusSite(Sites.FirstOrDefault(s => s.Id == siteId));
            }

            PinFeedback?.Invoke(this, new PinFeedbackEventArgs(true, Text("MapPin_Saved", "Ubicación actualizada"), $"{name}: {FormatPin(draft)}"));
        }
        finally
        {
            IsSavingPin = false;
        }
    }

    /// <summary>Posición inicial del pin al ajustarlo: la guardada, o el centro por defecto si el local no tiene ubicación (ORC-251).</summary>
    public GeoPoint PinStart(SiteDto site) =>
        site.HasLocation ? site.Location : MapSettings?.DefaultCenter ?? site.Location;

    /// <summary>
    /// ORC-251: quita el pin del local del mapa con <see cref="ISiteCommandService.ClearSiteLocationAsync"/> (el local y sus
    /// coordenadas se conservan) y recarga la lista. La vista comprueba el permiso y confirma antes de llamar.
    /// </summary>
    /// <param name="siteId">Local.</param>
    /// <returns>Verdadero si se quitó.</returns>
    public async Task<bool> ClearLocationAsync(SiteId siteId)
    {
        if (IsAdjustingPin)
        {
            CancelPin();
        }

        if (_commands is null)
        {
            PinFeedback?.Invoke(this, new PinFeedbackEventArgs(false,
                Text("SitesMap_RemovePinFailed", "No se pudo quitar el pin"),
                Text("MapPin_Unavailable", "El servicio de locales no está disponible.")));
            return false;
        }

        var result = await _commands.ClearSiteLocationAsync(siteId).ConfigureAwait(true);
        if (result.Failed)
        {
            PinFeedback?.Invoke(this, new PinFeedbackEventArgs(false,
                Text("SitesMap_RemovePinFailed", "No se pudo quitar el pin"), result.ErrorMessage ?? string.Empty));
            return false;
        }

        var name = result.Value?.Name ?? string.Empty;
        await LoadAsync().ConfigureAwait(true);
        PinFeedback?.Invoke(this, new PinFeedbackEventArgs(true, Text("SitesMap_RemovePinDone", "Pin quitado del mapa"), name));
        return true;
    }

    /// <summary>Cancela el ajuste: el pin vuelve a su posición guardada y no se escribe nada.</summary>
    [RelayCommand]
    private void CancelPin()
    {
        if (IsAdjustingPin)
        {
            EndAdjust(revert: true);
        }
    }

    private void EndAdjust(bool revert)
    {
        IsAdjustingPin = false;
        AdjustingSiteId = null;
        AdjustingSiteName = string.Empty;
        PinDraft = null;
        PinPreviewText = string.Empty;
        PinAdjustEnded?.Invoke(this, revert);
    }

    private static string FormatPin(GeoPoint p)
    {
        var culture = CultureInfo.CurrentCulture;
        return $"{p.Lat.ToString("F6", culture)} · {p.Lon.ToString("F6", culture)}";
    }

    // ---------------------------------------------------------------- mapa activo

    /// <summary>Configuración efectiva: siempre raster; plantilla validada (OSM si no es segura) y atribución en texto plano.</summary>
    private static MapSettingsDto ToEffectiveSettings(MapSettingsDto stored)
    {
        var tile = MapTileTemplateValidator.ValidateTileTemplate(stored.TileUrlTemplate);
        var template = tile.IsValid ? tile.Normalized : MapTileTemplateValidator.OsmTileTemplate;
        var attribution = MapTileTemplateValidator.ValidateAttribution(MapTileTemplateValidator.ResolveAttribution(stored.Attribution));
        var text = tile.IsValid && attribution.IsValid ? attribution.Normalized : MapTileTemplateValidator.OsmAttribution;
        return stored with { Provider = MapProvider.OsmRaster, TileUrlTemplate = template, Attribution = text };
    }

    private void PublishSettings()
    {
        if (MapSettings is null)
        {
            return;
        }

        IsCustomMap = !MapTileTemplateValidator.IsDefaultOsmTemplate(MapSettings.TileUrlTemplate);
        ProviderBadgeText = IsCustomMap ? Text("SitesMap_ProviderCustom", "Mapa personalizado") : "OSM Raster · OSM";
        AttributionText = MapSettings.Attribution;
        MapSettingsChanged?.Invoke(this, MapSettings);
    }

    private string Text(string key, string fallback)
    {
        var text = _localization?.GetString(key);
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
    }

    /// <summary>
    /// OPT-B2 · B5: reprograma el filtrado tras <see cref="SearchDebounceMs"/>. La continuación vuelve al contexto de
    /// sincronización del llamador (hilo de UI en la app); sin contexto (tests) se ejecuta en el pool, igual que antes
    /// cualquier otra continuación de este ViewModel.
    /// </summary>
    private void ScheduleFilter()
    {
        var previous = _searchDebounceCts;
        var cts = new CancellationTokenSource();
        _searchDebounceCts = cts;
        previous?.Cancel();
        previous?.Dispose();
        _ = DebouncedFilterAsync(cts.Token);
    }

    private async Task DebouncedFilterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(SearchDebounceMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ct.IsCancellationRequested)
        {
            ApplyFilter();
        }
    }

    private void CancelPendingFilter()
    {
        var pending = _searchDebounceCts;
        _searchDebounceCts = null;
        pending?.Cancel();
        pending?.Dispose();
    }

    private void ApplyFilter()
    {
        // Una aplicación inmediata (carga, limpiar el filtro) deja sin efecto el debounce pendiente: ya usa el texto actual.
        CancelPendingFilter();
        var query = SearchText.Trim();
        var visible = _all.Where(s => s.Matches(query)).ToList();

        // OPT-B2 · B5: sincronización incremental (mismo orden, misma identidad) en lugar de Clear() + Add().
        ObservableCollectionSync.Sync(Sites, visible);

        if (SelectedSite is not null && !visible.Contains(SelectedSite))
        {
            SelectedSite = null;
        }

        CountText = _all.Count == visible.Count
            ? (_all.Count == 1 ? "1 local" : $"{_all.Count} locales")
            : $"{visible.Count} de {_all.Count} locales";
        IsEmpty = visible.Count == 0;
        SitesChanged?.Invoke(this, visible.Select(v => v.Site).ToList());
    }
}
