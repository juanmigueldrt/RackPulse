using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Networks;

/// <summary>Fila de la tabla LAN/VLAN (D15): textos ya formateados y pincel del token de color.</summary>
public sealed class NetworkRowItem : ObservableObject
{
    private Brush? _colorBrush;

    public NetworkRowItem(NetworkDto network)
    {
        Network = network;
    }

    public NetworkDto Network { get; }

    public string Name => Network.Name;

    public bool IsVlan => Network.Kind == NetworkKind.Vlan;

    public bool IsLan => !IsVlan;

    public string KindText => IsVlan ? "VLAN" : "LAN";

    public string VlanText => Network.VlanTag?.ToString(CultureInfo.InvariantCulture) ?? "—";

    public string Cidr => Network.Cidr;

    public string GatewayText => string.IsNullOrWhiteSpace(Network.Gateway) ? "—" : Network.Gateway!;

    public string AssignedText => Network.AssignedPorts.ToString(CultureInfo.CurrentCulture);

    public string ColorTokenKey => Network.ColorTokenKey;

    public string Description => Network.Description ?? string.Empty;

    /// <summary>Pincel del token <see cref="ColorTokenKey"/> resuelto para el tema actual.</summary>
    public Brush? ColorBrush
    {
        get => _colorBrush;
        set => SetProperty(ref _colorBrush, value);
    }

    public bool Matches(string query) =>
        Contains(Name, query)
        || Contains(KindText, query)
        || Contains(VlanText, query)
        || Contains(Cidr, query)
        || Contains(Network.Gateway, query)
        || Contains(Network.Description, query);

    internal static bool Contains(string? source, string query) =>
        source is not null
        && CultureInfo.CurrentCulture.CompareInfo.IndexOf(source, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}

/// <summary>Redes LAN / VLAN (ORC-188, D15/D16): tabla con KPIs, búsqueda, filtro por tipo y CRUD.</summary>
public sealed partial class NetworksViewModel : ObservableObject
{
    private readonly INetworkService _networkService;
    private readonly INavigationService _navigation;
    private List<NetworkRowItem> _all = new();
    private Func<string?, Brush?>? _brushResolver;
    private string _searchQuery = string.Empty;
    private int _kindFilterIndex;
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _loadVersion;

    public NetworksViewModel(INetworkService networkService, INavigationService navigation)
    {
        _networkService = networkService ?? throw new ArgumentNullException(nameof(networkService));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
    }

    /// <summary>Servicio de redes (lo usa <c>NetworkEditorDialog</c> para guardar).</summary>
    public INetworkService NetworkService => _networkService;

    /// <summary>Filas visibles tras búsqueda y filtro.</summary>
    public ObservableCollection<NetworkRowItem> Networks { get; } = new();

    /// <summary>Todas las redes cargadas (validación de VLAN ID única en el editor).</summary>
    public IReadOnlyList<NetworkDto> AllNetworks => _all.Select(r => r.Network).ToList();

    /// <summary>Opciones del filtro por tipo.</summary>
    public IReadOnlyList<string> KindFilters { get; } = new[] { "Todas", "LAN", "VLAN" };

    /// <summary>Resolvedor de token <c>Rp*Brush</c> → pincel del tema; lo fija la vista.</summary>
    public Func<string?, Brush?>? BrushResolver
    {
        get => _brushResolver;
        set
        {
            _brushResolver = value;
            RefreshBrushes();
        }
    }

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

    /// <summary>0 = Todas, 1 = LAN, 2 = VLAN.</summary>
    public int KindFilterIndex
    {
        get => _kindFilterIndex;
        set
        {
            if (SetProperty(ref _kindFilterIndex, Math.Clamp(value, 0, 2)))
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

    /// <summary>Último error de una operación (InfoBar), o nulo.</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError
    {
        get => _errorMessage is not null;
        set
        {
            if (!value)
            {
                ErrorMessage = null;
            }
        }
    }

    public bool IsEmpty => _hasLoaded && !_isLoading && Networks.Count == 0;

    public string EmptyText => _all.Count == 0
        ? "No hay redes LAN / VLAN definidas"
        : "Ninguna red coincide con la búsqueda o el filtro";

    // KPIs (D15).
    public string TotalNetworksText => _all.Count.ToString(CultureInfo.CurrentCulture);

    public string ActiveVlansText => _all.Count(r => r.IsVlan).ToString(CultureInfo.CurrentCulture);

    public string AssignedPortsText => _all.Sum(r => r.Network.AssignedPorts).ToString(CultureInfo.CurrentCulture);

    /// <summary>Pie de tabla: «1–9 de 9 redes».</summary>
    public string CountText
    {
        get
        {
            var noun = _all.Count == 1 ? "red" : "redes";
            return Networks.Count == _all.Count
                ? string.Create(CultureInfo.CurrentCulture, $"{_all.Count} {noun}")
                : string.Create(CultureInfo.CurrentCulture, $"{Networks.Count} de {_all.Count} {noun}");
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var networks = await _networkService.GetNetworksAsync().ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _all = networks.Select(n => new NetworkRowItem(n)).ToList();
            RefreshBrushes();
            Networks.Clear();
            ApplyFilter();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            if (version == _loadVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
                RaiseSummaryChanged();
            }
        }
    }

    /// <summary>Elimina la red; si está vinculada a una WLAN, deja el motivo en <see cref="ErrorMessage"/>.</summary>
    public async Task<bool> DeleteAsync(NetworkRowItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            await _networkService.DeleteNetworkAsync(row.Network.Id).ConfigureAwait(true);
            ErrorMessage = null;
            await LoadAsync().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    private void OpenWlan() => _navigation.NavigateTo(PageKeys.Wlan);

    [RelayCommand]
    private void OpenPortAssignment() => _navigation.NavigateTo(PageKeys.PortAssignment);

    /// <summary>Vuelve a resolver los pinceles de color (tras cambiar el tema).</summary>
    public void RefreshBrushes()
    {
        foreach (var row in _all)
        {
            row.ColorBrush = _brushResolver?.Invoke(row.ColorTokenKey);
        }
    }

    private void ApplyFilter()
    {
        var query = _searchQuery.Trim();
        var desired = _all
            .Where(r => _kindFilterIndex switch
            {
                1 => r.IsLan,
                2 => r.IsVlan,
                _ => true,
            })
            .Where(r => query.Length == 0 || r.Matches(query))
            .ToList();

        SyncCollection(Networks, desired);
        RaiseSummaryChanged();
    }

    private void RaiseSummaryChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(TotalNetworksText));
        OnPropertyChanged(nameof(ActiveVlansText));
        OnPropertyChanged(nameof(AssignedPortsText));
    }

    /// <summary>Ajusta <paramref name="target"/> al orden de <paramref name="desired"/> sin Clear (evita parpadeo).</summary>
    internal static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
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

            var existing = target.IndexOf(desired[i]);
            if (existing >= 0)
            {
                target.Move(existing, i);
            }
            else
            {
                target.Insert(i, desired[i]);
            }
        }
    }
}
