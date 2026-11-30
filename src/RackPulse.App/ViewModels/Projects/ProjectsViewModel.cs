using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;

namespace RackPulse.App.ViewModels.Projects;

/// <summary>Tarjeta de proyecto con los textos ya resueltos (D24 / L24).</summary>
public sealed class ProjectCardItem
{
    public ProjectCardItem(ProjectDto project)
    {
        Project = project;
        SitesCount = project.SiteIds.Count.ToString(CultureInfo.CurrentCulture);
        RacksCount = project.RackIds.Count.ToString(CultureInfo.CurrentCulture);
        CreatedText = "Creado " + project.Created.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);
        var status = project.Status ?? string.Empty;
        IsActive = status.Equals("Activo", StringComparison.CurrentCultureIgnoreCase);
        IsCompleted = status.Equals("Completado", StringComparison.CurrentCultureIgnoreCase);
        IsOtherStatus = !IsActive && !IsCompleted;
        Summary = string.IsNullOrWhiteSpace(project.Summary) ? "Sin descripción" : project.Summary!;
    }

    public ProjectDto Project { get; }
    public string Code => Project.Code;
    public string Name => Project.Name;
    public string Customer => Project.Customer;
    public string Status => Project.Status;
    public string Summary { get; }
    public string SitesCount { get; }
    public string RacksCount { get; }
    public string CreatedText { get; }

    /// <summary>Estado «Activo»: píldora verde.</summary>
    public bool IsActive { get; }

    /// <summary>Estado «Completado»: píldora de acento.</summary>
    public bool IsCompleted { get; }

    /// <summary>Cualquier otro estado (p. ej. «Borrador»): píldora neutra.</summary>
    public bool IsOtherStatus { get; }
}

/// <summary>Listado de proyectos con búsqueda, filtro de estado y alta rápida (D24 / L24).</summary>
public sealed partial class ProjectsViewModel : ObservableObject
{
    /// <summary>Opciones del filtro de estado; el índice 0 es «Todos».</summary>
    public static readonly IReadOnlyList<string> StatusFilters = new[] { "Todos los estados", "Activo", "Borrador", "Completado" };

    private readonly IProjectService _projects;
    private readonly INavigationService _navigation;
    private readonly List<ProjectDto> _all = new();
    private Dictionary<ProjectDto, ProjectCardItem> _cards = new(ReferenceEqualityComparer.Instance);
    private int _loadVersion;

    public ProjectsViewModel(IProjectService projects, INavigationService navigation)
    {
        _projects = projects;
        _navigation = navigation;
    }

    /// <summary>Proyectos visibles tras aplicar búsqueda y filtro.</summary>
    public ObservableCollection<ProjectCardItem> Projects { get; } = new();

    /// <summary>Opciones del filtro de estado.</summary>
    public IReadOnlyList<string> StatusOptions => StatusFilters;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _statusFilterIndex;

    [ObservableProperty]
    private bool _isCreatePanelOpen = true;

    [ObservableProperty]
    private string _newName = string.Empty;

    [ObservableProperty]
    private string _newCustomer = "Acme Industrial S.L.";

    [ObservableProperty]
    private string _newSummary = string.Empty;

    [ObservableProperty]
    private int _newStatusIndex;

    [ObservableProperty]
    private string _errorText = string.Empty;

    /// <summary>Estados permitidos al crear.</summary>
    public IReadOnlyList<string> NewStatusOptions { get; } = new[] { "Borrador", "Activo" };

    public bool HasError => ErrorText.Length > 0;

    public string CountText => _all.Count == 1 ? "1 proyecto" : $"{_all.Count} proyectos";

    public bool IsEmpty => !IsLoading && Projects.Count == 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnStatusFilterIndexChanged(int value) => ApplyFilter();

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var projects = await _projects.GetProjectsAsync().ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _all.Clear();
            _all.AddRange(projects.OrderByDescending(p => p.Created).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase));
            ApplyFilter();
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    [RelayCommand]
    private void ToggleCreatePanel() => IsCreatePanelOpen = !IsCreatePanelOpen;

    [RelayCommand]
    private async Task CreateAsync()
    {
        var name = NewName.Trim();
        var customer = NewCustomer.Trim();
        if (name.Length == 0 || customer.Length == 0)
        {
            ErrorText = "El nombre del proyecto y la organización son obligatorios.";
            return;
        }

        ErrorText = string.Empty;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var code = string.Create(CultureInfo.InvariantCulture, $"PRJ-{today.Year}-{_all.Count + 1:000}");
        var status = NewStatusIndex >= 0 && NewStatusIndex < NewStatusOptions.Count ? NewStatusOptions[NewStatusIndex] : "Borrador";
        var summary = NewSummary.Trim();
        var draft = new ProjectDto(
            new ProjectId(Guid.Empty),
            code,
            name,
            customer,
            Array.Empty<SiteId>(),
            Array.Empty<RackId>(),
            today,
            status,
            summary.Length == 0 ? null : summary);

        var saved = await _projects.SaveProjectAsync(draft).ConfigureAwait(true);
        NewName = string.Empty;
        NewSummary = string.Empty;
        await LoadAsync().ConfigureAwait(true);
        _navigation.NavigateTo(PageKeys.ProjectDetail, saved.Id);
    }

    [RelayCommand]
    private void OpenProject(ProjectCardItem? item)
    {
        if (item is not null)
        {
            _navigation.NavigateTo(PageKeys.ProjectDetail, item.Project.Id);
        }
    }

    private void ApplyFilter()
    {
        var text = SearchText.Trim();
        string? status = StatusFilterIndex > 0 && StatusFilterIndex < StatusFilters.Count ? StatusFilters[StatusFilterIndex] : null;

        // OPT-B2 · B5: una tarjeta por proyecto (misma instancia mientras el DTO no cambie) + sincronización incremental.
        var cards = new Dictionary<ProjectDto, ProjectCardItem>(ReferenceEqualityComparer.Instance);
        var visible = new List<ProjectCardItem>();
        foreach (var p in _all)
        {
            var card = _cards.TryGetValue(p, out var cached) ? cached : new ProjectCardItem(p);
            cards[p] = card;

            if (status is not null && !string.Equals(p.Status, status, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            if (text.Length > 0
                && !p.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !p.Code.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !p.Customer.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            visible.Add(card);
        }

        _cards = cards;
        ObservableCollectionSync.Sync(Projects, visible);

        OnPropertyChanged(nameof(IsEmpty));
    }
}
