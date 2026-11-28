using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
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

    public override string ToString() => Label;
}

/// <summary>Fila de presentación de un equipo final: textos e icono ya resueltos.</summary>
public sealed class EndpointRowItem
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

    // Visibilidad del icono de tipo (una geometría de Icons.xaml por tipo).
    public bool IsPc => Kind == EndpointKind.Pc;
    public bool IsAccessPoint => Kind == EndpointKind.AccessPoint;
    public bool IsIpCamera => Kind == EndpointKind.IpCamera;
    public bool IsPrinter => Kind == EndpointKind.Printer;
    public bool IsOther => Kind == EndpointKind.Other;

    /// <summary>Indica si la fila coincide con el texto de búsqueda (sin distinguir mayúsculas ni acentos).</summary>
    public bool Matches(string query) =>
        TextMatch.Contains(Name, query)
        || TextMatch.Contains(KindLabel, query)
        || TextMatch.Contains(Endpoint.Ip, query)
        || TextMatch.Contains(Endpoint.Mac, query)
        || TextMatch.Contains(Endpoint.AssignedTo, query)
        || TextMatch.Contains(Endpoint.OutletCode, query);
}

/// <summary>Listado de equipos finales con filtro de texto y por tipo (solo lectura).</summary>
public sealed partial class EndpointsViewModel : ObservableObject
{
    private readonly IRackQueryService _queryService;
    private List<EndpointRowItem> _all = new();
    private string _searchQuery = string.Empty;
    private EndpointKindOption _selectedKind;
    private bool _isLoading;
    private bool _hasLoaded;
    private int _loadVersion;

    public EndpointsViewModel(IRackQueryService queryService)
    {
        _queryService = queryService;
        KindOptions = new[]
        {
            new EndpointKindOption(null, "Todos los tipos"),
            new EndpointKindOption(EndpointKind.Pc, GetKindLabel(EndpointKind.Pc)),
            new EndpointKindOption(EndpointKind.AccessPoint, GetKindLabel(EndpointKind.AccessPoint)),
            new EndpointKindOption(EndpointKind.IpCamera, GetKindLabel(EndpointKind.IpCamera)),
            new EndpointKindOption(EndpointKind.Printer, GetKindLabel(EndpointKind.Printer)),
            new EndpointKindOption(EndpointKind.Other, GetKindLabel(EndpointKind.Other)),
        };
        _selectedKind = KindOptions[0];
    }

    /// <summary>Equipos visibles tras aplicar los filtros.</summary>
    public ObservableCollection<EndpointRowItem> Endpoints { get; } = new();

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

    /// <summary>Etiqueta en español de un tipo de equipo final.</summary>
    public static string GetKindLabel(EndpointKind kind) => kind switch
    {
        EndpointKind.Pc => "PC",
        EndpointKind.AccessPoint => "Punto de acceso",
        EndpointKind.IpCamera => "Cámara IP",
        EndpointKind.Printer => "Impresora",
        _ => "Otro",
    };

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

        TextMatch.Sync(Endpoints, desired);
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
