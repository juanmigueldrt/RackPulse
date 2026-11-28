using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Networks;

/// <summary>Textos legibles de los enumerados WLAN, compartidos por la tabla y el editor.</summary>
public static class WlanText
{
    public static string Security(WlanSecurity security) => security switch
    {
        WlanSecurity.Open => "Abierta",
        WlanSecurity.Wpa2Personal => "WPA2-Personal",
        WlanSecurity.Wpa3Personal => "WPA3-Personal",
        WlanSecurity.Wpa2Enterprise => "WPA2-Enterprise",
        _ => security.ToString(),
    };

    public static string Band(WlanBand band) => band switch
    {
        WlanBand.Ghz24 => "2.4 GHz",
        WlanBand.Ghz5 => "5 GHz",
        WlanBand.Ghz6 => "6 GHz",
        WlanBand.Dual => "Dual (2.4 + 5 GHz)",
        _ => band.ToString(),
    };

    /// <summary>Nombre de una red como se muestra al vincularla («VLAN 10 · Wi-Fi Corporativa»).</summary>
    public static string Network(NetworkDto network) =>
        network.VlanTag is int tag
            ? string.Create(CultureInfo.CurrentCulture, $"VLAN {tag} · {network.Name}")
            : $"LAN · {network.Name}";
}

/// <summary>Fila de la tabla WLAN (D17).</summary>
public sealed class WlanRowItem : ObservableObject
{
    private Brush? _networkBrush;

    public WlanRowItem(WlanDto wlan, NetworkDto? network)
    {
        Wlan = wlan;
        Network = network;
    }

    public WlanDto Wlan { get; }

    public NetworkDto? Network { get; }

    public string Ssid => Wlan.Ssid;

    public string SecurityText => WlanText.Security(Wlan.Security);

    /// <summary>Seguridad fuerte (WPA3 o Enterprise): pill en verde; abierta: pill en rojo.</summary>
    public bool IsStrongSecurity => Wlan.Security is WlanSecurity.Wpa3Personal or WlanSecurity.Wpa2Enterprise;

    public bool IsOpenSecurity => Wlan.Security == WlanSecurity.Open;

    public bool IsStandardSecurity => !IsStrongSecurity && !IsOpenSecurity;

    public string BandText => WlanText.Band(Wlan.Band);

    public string NetworkText => Network is null ? Wlan.NetworkName : WlanText.Network(Network);

    public string? ColorTokenKey => Network?.ColorTokenKey;

    public bool IsHidden => Wlan.Hidden;

    public bool IsVisible => !Wlan.Hidden;

    public string VisibilityText => Wlan.Hidden ? "Oculta" : "Visible";

    public string AccessPointsText => Wlan.AccessPointCount.ToString(CultureInfo.CurrentCulture);

    public Brush? NetworkBrush
    {
        get => _networkBrush;
        set => SetProperty(ref _networkBrush, value);
    }

    public bool Matches(string query) =>
        NetworkRowItem.Contains(Ssid, query)
        || NetworkRowItem.Contains(SecurityText, query)
        || NetworkRowItem.Contains(BandText, query)
        || NetworkRowItem.Contains(NetworkText, query)
        || NetworkRowItem.Contains(VisibilityText, query);
}

/// <summary>Redes WLAN / Wi-Fi (ORC-188, D17): tabla con búsqueda, filtro por banda y CRUD.</summary>
public sealed partial class WlanViewModel : ObservableObject
{
    private readonly INetworkService _networkService;
    private List<WlanRowItem> _all = new();
    private IReadOnlyList<NetworkDto> _networks = Array.Empty<NetworkDto>();
    private Func<string?, Brush?>? _brushResolver;
    private string _searchQuery = string.Empty;
    private int _bandFilterIndex;
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _loadVersion;

    public WlanViewModel(INetworkService networkService)
    {
        _networkService = networkService ?? throw new ArgumentNullException(nameof(networkService));
    }

    /// <summary>Servicio de redes (lo usa <c>WlanEditorDialog</c> para guardar).</summary>
    public INetworkService NetworkService => _networkService;

    /// <summary>Redes cableadas disponibles para vincular.</summary>
    public IReadOnlyList<NetworkDto> AvailableNetworks => _networks;

    public ObservableCollection<WlanRowItem> Wlans { get; } = new();

    /// <summary>Todas las WLAN cargadas (validación de SSID único en el editor).</summary>
    public IReadOnlyList<WlanDto> AllWlans => _all.Select(r => r.Wlan).ToList();

    /// <summary>Opciones del filtro por banda.</summary>
    public IReadOnlyList<string> BandFilters { get; } = new[] { "Todas", "2.4 GHz", "5 GHz", "6 GHz", "Dual" };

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

    /// <summary>0 = Todas, 1 = 2.4 GHz, 2 = 5 GHz, 3 = 6 GHz, 4 = Dual.</summary>
    public int BandFilterIndex
    {
        get => _bandFilterIndex;
        set
        {
            if (SetProperty(ref _bandFilterIndex, Math.Clamp(value, 0, 4)))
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

    public bool IsEmpty => _hasLoaded && !_isLoading && Wlans.Count == 0;

    public string EmptyText => _all.Count == 0
        ? "No hay redes WLAN definidas"
        : "Ninguna WLAN coincide con la búsqueda o el filtro";

    public string CountText
    {
        get
        {
            var noun = _all.Count == 1 ? "WLAN" : "WLANs";
            return Wlans.Count == _all.Count
                ? string.Create(CultureInfo.CurrentCulture, $"{_all.Count} {noun}")
                : string.Create(CultureInfo.CurrentCulture, $"{Wlans.Count} de {_all.Count} {noun}");
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var networksTask = _networkService.GetNetworksAsync();
            var wlansTask = _networkService.GetWlansAsync();
            var networks = await networksTask.ConfigureAwait(true);
            var wlans = await wlansTask.ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _networks = networks;
            _all = wlans
                .Select(w => new WlanRowItem(w, networks.FirstOrDefault(n => n.Id == w.NetworkId)))
                .OrderBy(r => r.Ssid, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            RefreshBrushes();
            Wlans.Clear();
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

    public async Task<bool> DeleteAsync(WlanRowItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            await _networkService.DeleteWlanAsync(row.Wlan.Id).ConfigureAwait(true);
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

    public void RefreshBrushes()
    {
        foreach (var row in _all)
        {
            row.NetworkBrush = _brushResolver?.Invoke(row.ColorTokenKey);
        }
    }

    private void ApplyFilter()
    {
        var query = _searchQuery.Trim();
        WlanBand? band = _bandFilterIndex switch
        {
            1 => WlanBand.Ghz24,
            2 => WlanBand.Ghz5,
            3 => WlanBand.Ghz6,
            4 => WlanBand.Dual,
            _ => null,
        };

        var desired = _all
            .Where(r => band is null || r.Wlan.Band == band)
            .Where(r => query.Length == 0 || r.Matches(query))
            .ToList();

        NetworksViewModel.SyncCollection(Wlans, desired);
        RaiseSummaryChanged();
    }

    private void RaiseSummaryChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AvailableNetworks));
    }
}
