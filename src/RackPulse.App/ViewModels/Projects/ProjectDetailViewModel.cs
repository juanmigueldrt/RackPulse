using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Projects;

/// <summary>Local vinculado a un proyecto (D25 / L25).</summary>
public sealed class ProjectSiteItem
{
    public ProjectSiteItem(SiteDto site)
    {
        Site = site;
        AddressText = string.IsNullOrWhiteSpace(site.City) ? site.Address : $"{site.Address} · {site.City}";
        StatsText = string.Create(CultureInfo.CurrentCulture, $"{site.FloorCount} plantas · {site.RackCount} racks · {site.OutletCount} rosetas");
        CoordinatesText = string.Create(CultureInfo.InvariantCulture, $"{site.Location.Lat:0.0000}, {site.Location.Lon:0.0000}");
    }

    public SiteDto Site { get; }
    public string Name => Site.Name;
    public string Status => Site.Status;
    public string AddressText { get; }
    public string StatsText { get; }
    public string CoordinatesText { get; }

    /// <summary>Texto que muestra el ComboBox de locales disponibles.</summary>
    public override string ToString() => Site.Name;
}

/// <summary>Rack del proyecto (D25 / L25).</summary>
public sealed class ProjectRackItem
{
    public ProjectRackItem(RackSummaryDto rack)
    {
        Rack = rack;
        HeightText = $"{rack.HeightU}U";
        DevicesText = rack.DeviceCount == 1 ? "1 equipo" : $"{rack.DeviceCount} equipos";
        PortsText = $"{rack.UsedPorts} / {rack.TotalPorts} puertos";
    }

    public RackSummaryDto Rack { get; }
    public string Name => Rack.Name;
    public string Location => Rack.Location;
    public string HeightText { get; }
    public string DevicesText { get; }
    public string PortsText { get; }
}

/// <summary>Detalle de un proyecto: resumen, locales vinculados y racks (D25 / L25).</summary>
public sealed partial class ProjectDetailViewModel : ObservableObject
{
    private readonly IProjectService _projects;
    private readonly ISiteQueryService _sites;
    private readonly IRackQueryService _racks;
    private readonly INavigationService _navigation;
    private ProjectId? _projectId;
    private int _loadVersion;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isNotFound;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _code = string.Empty;

    [ObservableProperty]
    private string _customer = string.Empty;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _createdText = string.Empty;

    [ObservableProperty]
    private int _selectedAvailableSiteIndex = -1;

    public ProjectDetailViewModel(
        IProjectService projects,
        ISiteQueryService sites,
        IRackQueryService racks,
        INavigationService navigation)
    {
        _projects = projects;
        _sites = sites;
        _racks = racks;
        _navigation = navigation;
    }

    /// <summary>Locales vinculados al proyecto.</summary>
    public ObservableCollection<ProjectSiteItem> LinkedSites { get; } = new();

    /// <summary>Locales que aún no están vinculados.</summary>
    public ObservableCollection<ProjectSiteItem> AvailableSites { get; } = new();

    /// <summary>Racks del proyecto.</summary>
    public ObservableCollection<ProjectRackItem> Racks { get; } = new();

    public string SitesCountText => LinkedSites.Count.ToString(CultureInfo.CurrentCulture);

    public string RacksCountText => Racks.Count.ToString(CultureInfo.CurrentCulture);

    public bool HasNoSites => !IsLoading && LinkedSites.Count == 0;

    public bool HasNoRacks => !IsLoading && Racks.Count == 0;

    public bool CanLinkSite => AvailableSites.Count > 0;

    partial void OnIsLoadingChanged(bool value) => RaiseCollectionState();

    /// <summary>Carga el proyecto indicado por el parámetro de navegación (<see cref="ProjectId"/>).</summary>
    public async Task LoadAsync(object? parameter)
    {
        if (parameter is ProjectId id)
        {
            _projectId = id;
        }

        await ReloadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void GoBack()
    {
        if (_navigation.CanGoBack)
        {
            _navigation.GoBack();
        }
        else
        {
            _navigation.NavigateTo(PageKeys.Projects);
        }
    }

    [RelayCommand]
    private async Task LinkSiteAsync()
    {
        if (_projectId is not { } projectId
            || SelectedAvailableSiteIndex < 0
            || SelectedAvailableSiteIndex >= AvailableSites.Count)
        {
            return;
        }

        var site = AvailableSites[SelectedAvailableSiteIndex].Site;
        await _projects.LinkSiteAsync(projectId, site.Id).ConfigureAwait(true);
        await ReloadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task UnlinkSiteAsync(ProjectSiteItem? item)
    {
        if (_projectId is not { } projectId || item is null)
        {
            return;
        }

        await _projects.UnlinkSiteAsync(projectId, item.Site.Id).ConfigureAwait(true);
        await ReloadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void OpenFloorPlan(ProjectSiteItem? item)
    {
        if (item is not null)
        {
            _navigation.NavigateTo(PageKeys.FloorPlan, item.Site.Id);
        }
    }

    [RelayCommand]
    private void OpenRack(ProjectRackItem? item)
    {
        if (item is not null)
        {
            _navigation.NavigateTo(PageKeys.RackDetail, item.Rack.Id);
        }
    }

    private async Task ReloadAsync()
    {
        var version = ++_loadVersion;
        if (_projectId is not { } projectId)
        {
            IsNotFound = true;
            return;
        }

        IsLoading = true;
        try
        {
            var projectTask = _projects.GetProjectAsync(projectId);
            var sitesTask = _sites.GetSitesAsync();
            var racksTask = _racks.GetRacksAsync();
            await Task.WhenAll(projectTask, sitesTask, racksTask).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            var project = projectTask.Result;
            IsNotFound = project is null;
            LinkedSites.Clear();
            AvailableSites.Clear();
            Racks.Clear();
            if (project is null)
            {
                Name = "Proyecto no encontrado";
                return;
            }

            Name = project.Name;
            Code = project.Code;
            Customer = project.Customer;
            Status = project.Status;
            Summary = string.IsNullOrWhiteSpace(project.Summary) ? "Sin descripción." : project.Summary!;
            CreatedText = project.Created.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);

            var linked = new HashSet<SiteId>(project.SiteIds);
            foreach (var site in sitesTask.Result.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                (linked.Contains(site.Id) ? LinkedSites : AvailableSites).Add(new ProjectSiteItem(site));
            }

            var rackIds = new HashSet<RackId>(project.RackIds);
            foreach (var rack in racksTask.Result.Where(r => rackIds.Contains(r.Id)))
            {
                Racks.Add(new ProjectRackItem(rack));
            }

            SelectedAvailableSiteIndex = AvailableSites.Count > 0 ? 0 : -1;
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
                RaiseCollectionState();
            }
        }
    }

    private void RaiseCollectionState()
    {
        OnPropertyChanged(nameof(SitesCountText));
        OnPropertyChanged(nameof(RacksCountText));
        OnPropertyChanged(nameof(HasNoSites));
        OnPropertyChanged(nameof(HasNoRacks));
        OnPropertyChanged(nameof(CanLinkSite));
    }
}
