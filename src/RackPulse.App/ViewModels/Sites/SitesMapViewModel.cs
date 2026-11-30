using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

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
        CoordinatesText = Controls.Map.SiteLocationTooltip.FormatCoordinates(site.Location);
        HasFloors = site.FloorCount > 0;

        // P2 · ORC-216: notas visibles en la tarjeta y enlace directo rackpulse://site/{guid}.
        var notes = site.Notes?.Trim();
        HasNotes = !string.IsNullOrEmpty(notes);
        NotesPreview = HasNotes ? notes!.ReplaceLineEndings(" · ") : string.Empty;
        DeepLink = site.Id.Value == Guid.Empty ? string.Empty : RackPulse.Core.Navigation.RackPulseUriParser.Build(RackPulse.Contracts.Navigation.DeepLinkTarget.Site, site.Id.Value);
    }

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
    public string FloorsText { get; }
    public string RacksText { get; }
    public string OutletsText { get; }
    public bool HasFloors { get; }

    /// <summary>Coincidencia de búsqueda en vivo por nombre, ciudad, dirección o estado.</summary>
    public bool Matches(string query) =>
        string.IsNullOrWhiteSpace(query)
        || Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || City.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Address.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || StatusText.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || NotesPreview.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>
/// ViewModel de «Locales» (ORC-186 · D01/L01): lista filtrable de locales, proveedor de mapa libre
/// (MapLibre GL vector / OSM raster) y navegación al plano de planta.
/// </summary>
public sealed partial class SitesMapViewModel : ObservableObject
{
    private readonly ISiteQueryService _sites;
    private readonly IAppSettingsService _settings;
    private readonly INavigationService _navigation;
    private readonly List<SiteCardItem> _all = new();
    private CancellationTokenSource? _loadCts;

    private bool _isLoading;
    private string _searchText = string.Empty;
    private int _providerIndex;
    private SiteCardItem? _selectedSite;
    private string _countText = string.Empty;
    private string _providerBadgeText = "MapLibre GL · OSM";
    private bool _isEmpty;
    private bool _isOffline;

    public SitesMapViewModel(ISiteQueryService sites, IAppSettingsService settings, INavigationService navigation)
    {
        _sites = sites;
        _settings = settings;
        _navigation = navigation;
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
                ApplyFilter();
            }
        }
    }

    /// <summary>Índice del selector rápido de proveedor (0 = MapLibre GL, 1 = OSM Raster).</summary>
    public int ProviderIndex
    {
        get => _providerIndex;
        set
        {
            if (value < 0)
            {
                return;
            }

            if (SetProperty(ref _providerIndex, value))
            {
                OnProviderIndexChanged(value);
            }
        }
    }

    /// <summary>Local seleccionado en la lista o en el mapa.</summary>
    public SiteCardItem? SelectedSite
    {
        get => _selectedSite;
        set => SetProperty(ref _selectedSite, value);
    }

    public string CountText
    {
        get => _countText;
        private set => SetProperty(ref _countText, value);
    }

    /// <summary>Badge del proveedor activo sobre el mapa.</summary>
    public string ProviderBadgeText
    {
        get => _providerBadgeText;
        private set => SetProperty(ref _providerBadgeText, value);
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

    /// <summary>Tarjetas visibles (filtradas por <see cref="SearchText"/>).</summary>
    public ObservableCollection<SiteCardItem> Sites { get; } = new();

    /// <summary>Opciones del selector rápido de proveedor (índice 0 = vector, 1 = raster).</summary>
    public IReadOnlyList<string> ProviderOptions { get; } = new[] { "MapLibre GL", "OSM Raster" };

    /// <summary>Configuración del mapa vigente (con el proveedor del selector rápido aplicado).</summary>
    public MapSettingsDto? MapSettings { get; private set; }

    /// <summary>Los locales visibles cambiaron: la vista los pasa a <c>MapLibreHost.SetSites</c>.</summary>
    public event EventHandler<IReadOnlyList<SiteDto>>? SitesChanged;

    /// <summary>La configuración del mapa cambió: la vista llama a <c>MapLibreHost.SetMapSettings</c>.</summary>
    public event EventHandler<MapSettingsDto>? MapSettingsChanged;

    /// <summary>Petición de centrar un local en el mapa.</summary>
    public event EventHandler<SiteId>? FocusRequested;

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
            var sitesTask = _sites.GetSitesAsync(ct);
            var settingsTask = _settings.GetMapSettingsAsync(ct);
            await Task.WhenAll(sitesTask, settingsTask);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _all.Clear();
            _all.AddRange(sitesTask.Result.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new SiteCardItem(s)));

            var settings = settingsTask.Result;
            MapSettings = settings;
            var index = settings.Provider == MapProvider.OsmRaster ? 1 : 0;
            if (ProviderIndex != index)
            {
                ProviderIndex = index; // OnProviderIndexChanged publica la configuración.
            }
            else
            {
                PublishSettings();
            }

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
        FocusRequested?.Invoke(this, item.Id);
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

    private void OnProviderIndexChanged(int value)
    {
        if (MapSettings is null)
        {
            return;
        }

        var provider = value == 1 ? MapProvider.OsmRaster : MapProvider.MapLibreVector;
        if (MapSettings.Provider != provider)
        {
            // Selector rápido: solo cambia la vista actual, no la configuración guardada (Configuración · Mapa).
            MapSettings = MapSettings with { Provider = provider };
        }

        PublishSettings();
    }

    private void PublishSettings()
    {
        if (MapSettings is null)
        {
            return;
        }

        ProviderBadgeText = MapSettings.Provider == MapProvider.OsmRaster ? "OSM Raster · OSM" : "MapLibre GL · OSM";
        MapSettingsChanged?.Invoke(this, MapSettings);
    }

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        var visible = _all.Where(s => s.Matches(query)).ToList();

        Sites.Clear();
        foreach (var item in visible)
        {
            Sites.Add(item);
        }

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
