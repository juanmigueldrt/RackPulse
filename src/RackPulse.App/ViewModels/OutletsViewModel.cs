using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.App.Services;
using RackPulse.Core.Collections;
using RackPulse.Core.Selection;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels;

/// <summary>Fila de presentación de una roseta: textos ya formateados para la tabla.</summary>
public sealed class OutletRowItem : INotifyPropertyChanged
{
    public OutletRowItem(WallOutletDto outlet)
    {
        Outlet = outlet;
        PatchText = outlet.PatchPanelName is null
            ? "—"
            : outlet.PatchPanelPort is int port
                ? string.Create(CultureInfo.CurrentCulture, $"{outlet.PatchPanelName} · {port}")
                : outlet.PatchPanelName;
        HasEndpoint = !string.IsNullOrWhiteSpace(outlet.EndpointName);
        EndpointText = HasEndpoint ? outlet.EndpointName! : "Sin equipo";
    }

    public WallOutletDto Outlet { get; }
    public string Code => Outlet.Code;
    public string Location => Outlet.Location;
    public string PatchText { get; }
    public string EndpointText { get; }
    public bool HasEndpoint { get; }
    public bool HasNoEndpoint => !HasEndpoint;

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Indica si la fila coincide con el texto de búsqueda (sin distinguir mayúsculas ni acentos).</summary>
    public bool Matches(string query) =>
        TextMatch.Contains(Code, query)
        || TextMatch.Contains(Location, query)
        || TextMatch.Contains(PatchText, query)
        || TextMatch.Contains(Outlet.EndpointName, query);
}

/// <summary>
/// Utilidades de búsqueda de texto compartidas por las vistas de tabla.
/// La sincronización incremental de colecciones vive en <see cref="ObservableCollectionSync"/>.
/// </summary>
internal static class TextMatch
{
    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public static bool Contains(string? source, string query) =>
        source is not null
        && CultureInfo.CurrentCulture.CompareInfo.IndexOf(source, query, Options) >= 0;
}

/// <summary>Listado de rosetas de pared con filtro de texto local y selección en lote (ORC-270).</summary>
public sealed partial class OutletsViewModel : ObservableObject
{
    private readonly IRackQueryService _queryService;
    private readonly SelectionModel<OutletId> _selection = new();
    private List<OutletRowItem> _all = new();
    private string _searchQuery = string.Empty;
    private bool _isLoading;
    private bool _hasLoaded;
    private int _loadVersion;

    public OutletsViewModel(IRackQueryService queryService)
    {
        _queryService = queryService;
        _selection.SelectionChanged += (_, _) => RaiseSelectionChanged();
    }

    /// <summary>Rosetas visibles tras aplicar el filtro.</summary>
    public ObservableCollection<OutletRowItem> Outlets { get; } = new();

    // -------------------------------------------------------------------------
    // ORC-270: selección en lote
    // -------------------------------------------------------------------------

    public int SelectedCount => _selection.Count;
    public bool HasSelection => _selection.HasSelection;

    public string SelectionCountText => _selection.Count == 1
        ? UiText.Get("Batch_SelectionCountSingle", "1 seleccionado")
        : string.Format(UiText.Get("Batch_SelectionCountMultiple", "{0} seleccionados"), _selection.Count);

    public IReadOnlyCollection<OutletId> SelectedIds => _selection.SelectedIds;

    public void ToggleSelection(OutletRowItem row)
    {
        _selection.Toggle(row.Outlet.Id);
        SyncSelectionToItems();
    }

    public void RangeSelect(OutletRowItem row)
    {
        var visible = Outlets.Select(o => o.Outlet.Id).ToList();
        _selection.SelectRange(visible, row.Outlet.Id);
        SyncSelectionToItems();
    }

    public void SelectAll()
    {
        _selection.SelectAll(Outlets.Select(o => o.Outlet.Id).ToList());
        SyncSelectionToItems();
    }

    public void ClearSelection()
    {
        _selection.Clear();
        SyncSelectionToItems();
    }

    private void SyncSelectionToItems()
    {
        foreach (var item in _all)
            item.IsSelected = _selection.SelectedIds.Contains(item.Outlet.Id);
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionCountText));
    }

    /// <summary>Texto de búsqueda; filtra en tiempo real.</summary>
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Número total de rosetas cargadas.</summary>
    public int TotalCount => _all.Count;

    /// <summary>Número de rosetas que cumplen el filtro.</summary>
    public int FilteredCount => Outlets.Count;

    /// <summary>Verdadero cuando la carga terminó y no hay filas que mostrar.</summary>
    public bool IsEmpty => _hasLoaded && !_isLoading && Outlets.Count == 0;

    /// <summary>Texto del contador: "N rosetas" o "X de N rosetas" si hay filtro.</summary>
    public string CountText
    {
        get
        {
            var noun = TotalCount == 1 ? "roseta" : "rosetas";
            return FilteredCount == TotalCount
                ? $"{TotalCount} {noun}"
                : $"{FilteredCount} de {TotalCount} {noun}";
        }
    }

    /// <summary>Mensaje del estado vacío según haya datos o no.</summary>
    public string EmptyText => TotalCount == 0
        ? "No hay rosetas documentadas"
        : "Ninguna roseta coincide con la búsqueda";

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var outlets = await _queryService.GetWallOutletsAsync().ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _all = outlets.Select(o => new OutletRowItem(o)).ToList();
            _selection.Clear();
            Outlets.Clear();
            ApplyFilter();
        }
        finally
        {
            if (version == _loadVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
                RaiseCountsChanged();
            }
        }
    }

    private void ApplyFilter()
    {
        var query = _searchQuery.Trim();
        IReadOnlyList<OutletRowItem> desired = query.Length == 0
            ? _all
            : _all.Where(o => o.Matches(query)).ToList();

        ObservableCollectionSync.Sync(Outlets, desired);
        _selection.Prune(desired.Select(o => o.Outlet.Id).ToList());
        SyncSelectionToItems();
        RaiseCountsChanged();
        RaiseSelectionChanged();
    }

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
