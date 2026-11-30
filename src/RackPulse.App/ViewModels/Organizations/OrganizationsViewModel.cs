using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;
using RackPulse.Core.Collections;
using RackPulse.Data.Organizations;

namespace RackPulse.App.ViewModels.Organizations;

/// <summary>Fila de organización con los textos ya resueltos (P3 · ORC-229).</summary>
public sealed class OrganizationRowItem
{
    public OrganizationRowItem(OrganizationDto organization, OrganizationUsage? usage, bool isActive, bool usageKnown)
    {
        Organization = organization;
        IsActive = isActive;
        var u = usage ?? new OrganizationUsage(organization.SiteCount, 0, 0);
        SitesCount = u.Sites.ToString(CultureInfo.CurrentCulture);
        RacksCount = usageKnown ? u.Racks.ToString(CultureInfo.CurrentCulture) : "—";
        ProjectsCount = usageKnown ? u.Projects.ToString(CultureInfo.CurrentCulture) : "—";
        DescriptionText = string.IsNullOrWhiteSpace(organization.Description) ? "Sin descripción" : organization.Description!.Trim();
        UpdatedText = "Actualizada " + organization.UpdatedAtUtc.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.CurrentCulture);
        IsInUse = u.IsInUse;
        DeleteBlockedReason = organization.IsDefault
            ? "La organización por defecto no se puede eliminar."
            : isActive
                ? "Es la organización activa: activa otra antes de eliminarla."
                : u.IsInUse
                    ? "Tiene locales, racks o proyectos: muévelos a otra organización antes de eliminarla."
                    : null;
    }

    public OrganizationDto Organization { get; }
    public OrganizationId Id => Organization.Id;
    public string Name => Organization.Name;
    public string Slug => Organization.Slug;
    public string Initials => Organization.Initials;
    public string DescriptionText { get; }
    public string SitesCount { get; }
    public string RacksCount { get; }
    public string ProjectsCount { get; }
    public string UpdatedText { get; }

    /// <summary>Organización activa de la sesión (badge «Activa»).</summary>
    public bool IsActive { get; }

    /// <summary>Organización por defecto (badge «Por defecto»).</summary>
    public bool IsDefault => Organization.IsDefault;

    /// <summary>Se puede activar (no es la activa).</summary>
    public bool CanActivate => !IsActive;

    /// <summary>Tiene locales, racks o proyectos.</summary>
    public bool IsInUse { get; }

    /// <summary>Motivo por el que no se puede eliminar, o nulo.</summary>
    public string? DeleteBlockedReason { get; }

    /// <summary>Se puede eliminar (protección de la por defecto, la activa y las que tienen datos).</summary>
    public bool CanDelete => DeleteBlockedReason is null;

    /// <summary>Tooltip del botón Eliminar.</summary>
    public string DeleteToolTip => DeleteBlockedReason ?? "Eliminar organización";
}

/// <summary>
/// Gestión de organizaciones (P3 · ORC-229): listado con uso, búsqueda, activar, crear, editar y eliminar. Escucha
/// <see cref="IActiveOrganizationContext.Changed"/> (p. ej. cambio desde el <c>OrganizationSwitcher</c>) mientras la página
/// está cargada (<see cref="Attach"/> / <see cref="Detach"/>).
/// </summary>
public sealed partial class OrganizationsViewModel : ObservableObject
{
    private readonly IOrganizationService _organizations;
    private readonly IActiveOrganizationContext _active;
    private readonly DispatcherQueue? _dispatcher;
    private readonly List<OrganizationDto> _all = new();
    private IReadOnlyDictionary<OrganizationId, OrganizationUsage>? _usage;
    private Dictionary<OrganizationDto, OrganizationRowItem> _rows = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyDictionary<OrganizationId, OrganizationUsage>? _rowsUsage;
    private OrganizationId? _rowsActiveId;
    private int _loadVersion;
    private bool _attached;

    public OrganizationsViewModel(IOrganizationService organizations, IActiveOrganizationContext active)
    {
        _organizations = organizations ?? throw new ArgumentNullException(nameof(organizations));
        _active = active ?? throw new ArgumentNullException(nameof(active));
        _dispatcher = DispatcherQueue.GetForCurrentThread();
    }

    /// <summary>Servicio (lo usa la página para abrir <c>OrganizationEditDialog</c>).</summary>
    public IOrganizationService Service => _organizations;

    /// <summary>Todas las organizaciones cargadas (validación inline de duplicados en el diálogo).</summary>
    public IReadOnlyList<OrganizationDto> AllOrganizations => _all;

    /// <summary>Organizaciones visibles tras la búsqueda.</summary>
    public ObservableCollection<OrganizationRowItem> Organizations { get; } = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _statusIsError;

    public bool HasStatus => StatusText.Length > 0;

    public string CountText => _all.Count == 1 ? "1 organización" : $"{_all.Count} organizaciones";

    public string ActiveName => _active.Current?.Name ?? _all.FirstOrDefault(o => o.Id == _active.CurrentId)?.Name ?? OrganizationDefaults.DefaultName;

    public bool IsEmpty => !IsLoading && Organizations.Count == 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    /// <summary>Empieza a escuchar los cambios de organización activa (página cargada).</summary>
    public void Attach()
    {
        if (_attached)
        {
            return;
        }

        _active.Changed += Active_Changed;
        _attached = true;
    }

    /// <summary>Deja de escuchar (página descargada).</summary>
    public void Detach()
    {
        if (!_attached)
        {
            return;
        }

        _active.Changed -= Active_Changed;
        _attached = false;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            await _active.InitializeAsync().ConfigureAwait(true);
            var list = await _organizations.GetOrganizationsAsync().ConfigureAwait(true);
            IReadOnlyDictionary<OrganizationId, OrganizationUsage>? usage = null;
            if (_organizations is SqliteOrganizationService sqlite)
            {
                usage = await sqlite.GetUsageAsync().ConfigureAwait(true);
            }

            if (version != _loadVersion)
            {
                return;
            }

            _all.Clear();
            _all.AddRange(list);
            _usage = usage;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            ShowStatus($"No se pudieron cargar las organizaciones: {ex.Message}", isError: true);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(ActiveName));
            }
        }
    }

    [RelayCommand]
    private async Task ActivateAsync(OrganizationRowItem? item)
    {
        if (item is null || item.IsActive || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _active.SwitchAsync(item.Id).ConfigureAwait(true);
            if (result.Failed)
            {
                ShowStatus(ErrorOf(result, "No se pudo activar la organización."), isError: true);
                return;
            }

            ShowStatus($"Organización activa: {item.Name}.", isError: false);
            ApplyFilter();
            OnPropertyChanged(nameof(ActiveName));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Tras crear o editar en el diálogo: recarga y refresca la organización activa si era ella.</summary>
    /// <param name="saved">Organización guardada.</param>
    /// <param name="created">Verdadero si es un alta.</param>
    /// <returns>Tarea.</returns>
    public async Task OnSavedAsync(OrganizationDto saved, bool created)
    {
        ArgumentNullException.ThrowIfNull(saved);
        if (!created && saved.Id == _active.CurrentId)
        {
            // Misma organización con datos nuevos: el contexto avisa al shell/switcher (nombre, iniciales…).
            await _active.SwitchAsync(saved.Id).ConfigureAwait(true);
        }

        ShowStatus(created ? $"Organización «{saved.Name}» creada." : $"Organización «{saved.Name}» actualizada.", isError: false);
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Elimina (la página ya pidió confirmación).</summary>
    /// <param name="item">Fila.</param>
    /// <returns>Resultado.</returns>
    public async Task<CommandResult> DeleteAsync(OrganizationRowItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        IsBusy = true;
        try
        {
            var result = await _organizations.DeleteOrganizationAsync(item.Id).ConfigureAwait(true);
            if (result.Failed)
            {
                ShowStatus(ErrorOf(result, "No se pudo eliminar la organización."), isError: true);
                return result;
            }

            ShowStatus($"Organización «{item.Name}» eliminada.", isError: false);
            await LoadAsync().ConfigureAwait(true);
            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void DismissStatus() => StatusText = string.Empty;

    private void ShowStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusText = message;
    }

    private static string ErrorOf(CommandResult result, string fallback)
        => string.IsNullOrWhiteSpace(result.ErrorMessage) ? fallback : result.ErrorMessage!;

    private void Active_Changed(object? sender, ActiveOrganizationChangedEventArgs e)
    {
        void Refresh()
        {
            ApplyFilter();
            OnPropertyChanged(nameof(ActiveName));
        }

        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            Refresh();
        }
        else
        {
            _dispatcher.TryEnqueue(Refresh);
        }
    }

    private void ApplyFilter()
    {
        var text = SearchText.Trim();
        var activeId = _active.CurrentId;
        // OPT-B2 · B5: la fila depende del DTO, del uso y de la organización activa; se reutiliza la misma instancia
        // mientras no cambie ninguno de los tres (si cambia el uso o la activa, se regeneran todas) y se sincroniza
        // de forma incremental en lugar de Clear() + Add().
        if (!ReferenceEquals(_rowsUsage, _usage) || _rowsActiveId != activeId)
        {
            _rows.Clear();
            _rowsUsage = _usage;
            _rowsActiveId = activeId;
        }

        var rows = new Dictionary<OrganizationDto, OrganizationRowItem>(ReferenceEqualityComparer.Instance);
        var visible = new List<OrganizationRowItem>();
        foreach (var o in _all)
        {
            if (!_rows.TryGetValue(o, out var row))
            {
                OrganizationUsage? usage = null;
                _usage?.TryGetValue(o.Id, out usage);
                row = new OrganizationRowItem(o, usage, o.Id == activeId, _usage is not null);
            }

            rows[o] = row;
            if (text.Length > 0
                && !o.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !o.Slug.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !(o.Description?.Contains(text, StringComparison.CurrentCultureIgnoreCase) ?? false))
            {
                continue;
            }

            visible.Add(row);
        }

        _rows = rows;
        ObservableCollectionSync.Sync(Organizations, visible);

        OnPropertyChanged(nameof(IsEmpty));
    }
}
