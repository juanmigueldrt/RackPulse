using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;
using RackPulse.Core.Collections;
using RackPulse.Core.Selection;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels;

/// <summary>Opción del filtro por tipo de equipo final; <see cref="Kind"/> nulo significa "todos".</summary>
public sealed class EndpointKindOption
{
    public EndpointKindOption(EndpointKind? kind, string label)
    {
        Kind = kind;
        Label = label;
    }

    public EndpointKind? Kind { get; }
    public string Label { get; }

    /// <summary>Geometría del icono del tipo (ORC-236; <c>RpIconDevices</c> para «Todos»).</summary>
    public string IconKey => Kind is { } k ? EndpointKindCatalog.Get(k).IconKey : "RpIconDevices";

    public override string ToString() => Label;
}

/// <summary>Fila de presentación de un equipo final: textos e icono ya resueltos.</summary>
public sealed class EndpointRowItem : INotifyPropertyChanged
{
    private const string Missing = "—";

    public EndpointRowItem(EndpointDeviceDto endpoint)
    {
        Endpoint = endpoint;
        KindLabel = EndpointsViewModel.GetKindLabel(endpoint.Kind);
        IpText = string.IsNullOrWhiteSpace(endpoint.Ip) ? Missing : endpoint.Ip;
        MacText = string.IsNullOrWhiteSpace(endpoint.Mac) ? Missing : endpoint.Mac;
        AssignedText = string.IsNullOrWhiteSpace(endpoint.AssignedTo) ? Missing : endpoint.AssignedTo;
        OutletText = string.IsNullOrWhiteSpace(endpoint.OutletCode) ? Missing : endpoint.OutletCode;
    }

    public EndpointDeviceDto Endpoint { get; }
    public string Name => Endpoint.Name;
    public EndpointKind Kind => Endpoint.Kind;
    public string KindLabel { get; }
    public string IpText { get; }
    public string MacText { get; }
    public string AssignedText { get; }
    public string OutletText { get; }

    /// <summary>Clave del icono del tipo en <c>Themes/Icons.xaml</c> (ORC-236: <see cref="EndpointKindCatalog"/>).</summary>
    public string KindIconKey => EndpointKindCatalog.Get(Kind).IconKey;

    private Geometry? _kindIcon;

    /// <summary>
    /// Geometría del icono del tipo (ORC-236: un único <c>PathIcon</c> dinámico dentro de un <c>Viewbox</c>). Una
    /// instancia por fila: cada <c>PathIcon</c> necesita la suya.
    /// </summary>
    public Geometry? KindIcon => _kindIcon ??= EndpointsViewModel.CreateIconGeometry(KindIconKey);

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
        TextMatch.Contains(Name, query)
        || TextMatch.Contains(KindLabel, query)
        || EndpointKindCatalog.MatchesQuery(Kind, query)
        || TextMatch.Contains(Endpoint.Ip, query)
        || TextMatch.Contains(Endpoint.Mac, query)
        || TextMatch.Contains(Endpoint.AssignedTo, query)
        || TextMatch.Contains(Endpoint.OutletCode, query);
}

/// <summary>Listado de equipos finales con filtro de texto, tipo y selección en lote (ORC-270).</summary>
public sealed partial class EndpointsViewModel : ObservableObject
{
    private readonly IRackQueryService _queryService;
    private readonly SelectionModel<EndpointId> _selection = new();
    private List<EndpointRowItem> _all = new();
    private string _searchQuery = string.Empty;
    private EndpointKindOption _selectedKind;
    private bool _isLoading;
    private bool _hasLoaded;
    private int _loadVersion;

    public EndpointsViewModel(IRackQueryService queryService)
    {
        _queryService = queryService;
        // ORC-236: «Todos» + los 13 tipos del catálogo único, en su orden de presentación.
        KindOptions = new[] { new EndpointKindOption(null, UiText.Get("Endpoints_KindAll", "Todos los tipos")) }
            .Concat(EndpointKindCatalog.All.Select(i => new EndpointKindOption(i.Kind, GetKindLabel(i.Kind))))
            .ToArray();
        _selectedKind = KindOptions[0];
        _selection.SelectionChanged += (_, _) => RaiseSelectionChanged();
    }

    /// <summary>Equipos visibles tras aplicar los filtros.</summary>
    public ObservableCollection<EndpointRowItem> Endpoints { get; } = new();

    // -------------------------------------------------------------------------
    // ORC-270: selección en lote
    // -------------------------------------------------------------------------

    public int SelectedCount => _selection.Count;
    public bool HasSelection => _selection.HasSelection;

    public string SelectionCountText => _selection.Count == 1
        ? UiText.Get("Batch_SelectionCountSingle", "1 seleccionado")
        : string.Format(UiText.Get("Batch_SelectionCountMultiple", "{0} seleccionados"), _selection.Count);

    public IReadOnlyCollection<EndpointId> SelectedIds => _selection.SelectedIds;

    public void ToggleSelection(EndpointRowItem row)
    {
        _selection.Toggle(row.Endpoint.Id);
        SyncSelectionToItems();
    }

    public void RangeSelect(EndpointRowItem row)
    {
        var visible = Endpoints.Select(e => e.Endpoint.Id).ToList();
        _selection.SelectRange(visible, row.Endpoint.Id);
        SyncSelectionToItems();
    }

    public void SelectAll()
    {
        _selection.SelectAll(Endpoints.Select(e => e.Endpoint.Id).ToList());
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
            item.IsSelected = _selection.SelectedIds.Contains(item.Endpoint.Id);
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionCountText));
    }

    /// <summary>Opciones del filtro por tipo ("Todos" primero).</summary>
    public IReadOnlyList<EndpointKindOption> KindOptions { get; }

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

    /// <summary>Tipo seleccionado en el filtro; nunca nulo (la opción "Todos" tiene Kind nulo).</summary>
    public EndpointKindOption SelectedKind
    {
        get => _selectedKind;
        set
        {
            if (SetProperty(ref _selectedKind, value ?? KindOptions[0]))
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

    /// <summary>Número total de equipos cargados.</summary>
    public int TotalCount => _all.Count;

    /// <summary>Número de equipos que cumplen los filtros.</summary>
    public int FilteredCount => Endpoints.Count;

    /// <summary>Verdadero cuando la carga terminó y no hay filas que mostrar.</summary>
    public bool IsEmpty => _hasLoaded && !_isLoading && Endpoints.Count == 0;

    /// <summary>Texto del contador: "N equipos" o "X de N equipos" si hay filtro.</summary>
    public string CountText
    {
        get
        {
            var noun = TotalCount == 1 ? "equipo" : "equipos";
            return FilteredCount == TotalCount
                ? $"{TotalCount} {noun}"
                : $"{FilteredCount} de {TotalCount} {noun}";
        }
    }

    /// <summary>Mensaje del estado vacío según haya datos o no.</summary>
    public string EmptyText => TotalCount == 0
        ? "No hay equipos documentados"
        : "Ningún equipo coincide con los filtros";

    /// <summary>Etiqueta localizada (idioma activo) de un tipo de equipo final (ORC-236: <see cref="EndpointKindCatalog"/>).</summary>
    public static string GetKindLabel(EndpointKind kind) => EndpointKindCatalog.Label(kind, UiCulture.CurrentLanguage);

    /// <summary>Crea una geometría nueva a partir de una clave <c>RpIcon*</c> de <c>Themes/Icons.xaml</c>, o nula.</summary>
    /// <param name="key">Clave del recurso.</param>
    /// <returns>Geometría o nula.</returns>
    internal static Geometry? CreateIconGeometry(string key)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is string data)
            {
                return XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry;
            }
        }
        catch
        {
            // Sin icono: la fila sigue siendo legible por su etiqueta.
        }

        return null;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var endpoints = await _queryService.GetEndpointsAsync().ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _all = endpoints.Select(e => new EndpointRowItem(e)).ToList();
            _selection.Clear();
            Endpoints.Clear();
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
        var kind = _selectedKind.Kind;
        IReadOnlyList<EndpointRowItem> desired = query.Length == 0 && kind is null
            ? _all
            : _all.Where(e => (kind is null || e.Kind == kind) && (query.Length == 0 || e.Matches(query))).ToList();

        ObservableCollectionSync.Sync(Endpoints, desired);
        _selection.Prune(desired.Select(e => e.Endpoint.Id).ToList());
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
