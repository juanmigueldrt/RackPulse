using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels;

/// <summary>Fila de presentación de una roseta: textos ya formateados para la tabla.</summary>
public sealed class OutletRowItem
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

    /// <summary>Indica si la fila coincide con el texto de búsqueda (sin distinguir mayúsculas ni acentos).</summary>
    public bool Matches(string query) =>
        TextMatch.Contains(Code, query)
        || TextMatch.Contains(Location, query)
        || TextMatch.Contains(PatchText, query)
        || TextMatch.Contains(Outlet.EndpointName, query);
}

/// <summary>Utilidades de búsqueda y sincronización compartidas por las vistas de tabla.</summary>
internal static class TextMatch
{
    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public static bool Contains(string? source, string query) =>
        source is not null
        && CultureInfo.CurrentCulture.CompareInfo.IndexOf(source, query, Options) >= 0;

    /// <summary>
    /// Ajusta <paramref name="target"/> para que contenga exactamente <paramref name="desired"/> en orden,
    /// eliminando e insertando solo lo necesario (sin Clear, para evitar parpadeo).
    /// Requiere que ambos sean subsecuencias ordenadas de la misma lista origen.
    /// </summary>
    public static void Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
    {
        var keep = new HashSet<T>(desired);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i]))
            {
                continue;
            }

            target.Insert(i, desired[i]);
        }
    }
}

/// <summary>Listado de rosetas de pared con filtro de texto local (solo lectura).</summary>
public sealed partial class OutletsViewModel : ObservableObject
{
    private readonly IRackQueryService _queryService;
    private List<OutletRowItem> _all = new();
    private string _searchQuery = string.Empty;
    private bool _isLoading;
    private bool _hasLoaded;
    private int _loadVersion;

    public OutletsViewModel(IRackQueryService queryService)
    {
        _queryService = queryService;
    }

    /// <summary>Rosetas visibles tras aplicar el filtro.</summary>
    public ObservableCollection<OutletRowItem> Outlets { get; } = new();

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

        TextMatch.Sync(Outlets, desired);
        RaiseCountsChanged();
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
