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
        StatsText = string.Format(CultureInfo.CurrentCulture, UiText.Get("ProjectDetail_SiteStatsFormat", "{0} plantas · {1} racks · {2} rosetas"), site.FloorCount, site.RackCount, site.OutletCount);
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
        DevicesText = rack.DeviceCount == 1
            ? UiText.Get("ProjectDetail_DeviceOne", "1 equipo")
            : string.Format(CultureInfo.CurrentCulture, UiText.Get("ProjectDetail_DeviceOther", "{0} equipos"), rack.DeviceCount);
        PortsText = string.Format(CultureInfo.CurrentCulture, UiText.Get("ProjectDetail_PortsFormat", "{0} / {1} puertos"), rack.UsedPorts, rack.TotalPorts);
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

    [ObservableProperty]
    private string _errorText = string.Empty;

    /// <summary>ORC-253: proyecto cargado (DTO actual), o nulo si no existe.</summary>
    public ProjectDto? Project { get; private set; }

    /// <summary>ORC-253: estado canónico → texto localizado.</summary>
    public string StatusText => Project is null ? string.Empty : Dialogs.ProjectEditDialog.StatusDisplay(Project.Status);

    public bool HasError => ErrorText.Length > 0;

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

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

        await ReloadCoreAsync().ConfigureAwait(true);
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
        await RunAsync(() => _projects.LinkSiteAsync(projectId, site.Id)).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task UnlinkSiteAsync(ProjectSiteItem? item)
    {
        if (_projectId is not { } projectId || item is null)
        {
            return;
        }

        await RunAsync(() => _projects.UnlinkSiteAsync(projectId, item.Site.Id)).ConfigureAwait(true);
    }

    // ORC-253: los errores van a la InfoBar de la página (nunca se tragan).
    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            ErrorText = string.Empty;
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }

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

    /// <summary>Recarga el proyecto y sus vínculos.</summary>
    public Task ReloadAsync() => ReloadCoreAsync();

    private async Task ReloadCoreAsync()
    {
        var version = ++_loadVersion;
        if (_projectId is not { } projectId)
        {
            IsNotFound = true;
            Project = null;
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
            Project = project;
            OnPropertyChanged(nameof(StatusText));
            IsNotFound = project is null;
            LinkedSites.Clear();
            AvailableSites.Clear();
            Racks.Clear();
            if (project is null)
            {
                Name = UiText.Get("ProjectDetail_NotFound", "Proyecto no encontrado");
                return;
            }

            Name = project.Name;
            Code = project.Code;
            Customer = project.Customer;
            Status = project.Status;
            Summary = string.IsNullOrWhiteSpace(project.Summary) ? UiText.Get("ProjectDetail_NoSummary", "Sin descripción.") : project.Summary!;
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
        catch (Exception ex)
        {
            ErrorText = ex.Message;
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
