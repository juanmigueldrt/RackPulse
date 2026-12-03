using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Dialogs;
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
        CreatedText = string.Format(CultureInfo.CurrentCulture, UiText.Get("Projects_CreatedFormat", "Creado {0}"), project.Created.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture));
        var status = project.Status ?? string.Empty;
        IsActive = status.Equals("Activo", StringComparison.CurrentCultureIgnoreCase);
        IsCompleted = status.Equals("Completado", StringComparison.CurrentCultureIgnoreCase);
        IsOtherStatus = !IsActive && !IsCompleted;
        Summary = string.IsNullOrWhiteSpace(project.Summary) ? UiText.Get("Projects_NoSummary", "Sin descripción") : project.Summary!;
    }

    public ProjectDto Project { get; }
    public string Code => Project.Code;
    public string Name => Project.Name;
    public string Customer => Project.Customer;
    public string Status => ProjectEditDialog.StatusDisplay(Project.Status);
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
    public static readonly IReadOnlyList<string> StatusFilters = new[] { string.Empty, "Activo", "Borrador", "Completado" };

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

    /// <summary>Opciones del filtro de estado (texto localizado; el índice 0 es «Todos»).</summary>
    public IReadOnlyList<string> StatusOptions { get; } = StatusFilters
        .Select((s, i) => i == 0 ? UiText.Get("Projects_StatusAll", "Todos los estados") : ProjectEditDialog.StatusDisplay(s)).ToArray();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _statusFilterIndex;

    [ObservableProperty]
    private string _errorText = string.Empty;

    public bool HasError => ErrorText.Length > 0;

    public string CountText => _all.Count == 1
        ? UiText.Get("Projects_CountOne", "1 proyecto")
        : string.Format(CultureInfo.CurrentCulture, UiText.Get("Projects_CountOther", "{0} proyectos"), _all.Count);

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
            ErrorText = string.Empty;
        }
        catch (Exception ex)
        {
            // ORC-253: los errores de carga se muestran en la InfoBar de la página (nunca se tragan).
            ErrorText = ex.Message;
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
