using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;

namespace RackPulse.App.ViewModels.Networks;

/// <summary>Fila de la tabla de propuestas (ORC-257): textos ya localizados.</summary>
public sealed class DiscoveryProposalRow
{
    private static readonly string Dash = "—";

    public DiscoveryProposalRow(DiscoveryProposalDto proposal)
    {
        Proposal = proposal;
    }

    public DiscoveryProposalDto Proposal { get; }

    public bool IsPending => Proposal.Status == DiscoveryProposalStatus.Pending;

    public bool IsNew => Proposal.Kind == DiscoveryProposalKind.NewEndpoint;

    public bool IsUpdate => Proposal.Kind == DiscoveryProposalKind.EndpointAddressUpdate;

    public bool IsConflict => Proposal.Kind == DiscoveryProposalKind.AddressConflict;

    /// <summary>Solo las altas y actualizaciones se aceptan; un conflicto solo se revisa.</summary>
    public bool CanAccept => IsPending && !IsConflict;

    public string KindText => UiText.Get("Discovery_Kind_" + Proposal.Kind, "Discovery_Kind_" + Proposal.Kind);

    public string StatusText => UiText.Get("Discovery_Status_" + Proposal.Status, "Discovery_Status_" + Proposal.Status);

    public string Ip => Proposal.Ip ?? Dash;

    public string Mac => string.IsNullOrEmpty(Proposal.Mac) ? Dash
        : Proposal.IsLocallyAdministered ? $"{Proposal.Mac} · {UiText.Get("Discovery_PrivateMac", "Discovery_PrivateMac")}" : Proposal.Mac;

    public string Vendor => Proposal.Vendor ?? Dash;

    public string Network => Proposal.NetworkName ?? Dash;

    public string Target => Proposal.TargetEndpointName ?? Dash;

    public string LastSeenText => Proposal.LastSeenAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string DetailText => Proposal.Detail ?? string.Empty;
}

/// <summary>Propuestas de descubrimiento (ORC-257): revisión, filtros y resolución. Nada se escribe sin una acción explícita.</summary>
public sealed partial class DiscoveryProposalsViewModel : ObservableObject
{
    private static readonly DiscoveryProposalStatus?[] StatusOrder =
    {
        DiscoveryProposalStatus.Pending, DiscoveryProposalStatus.Accepted, DiscoveryProposalStatus.Rejected,
        DiscoveryProposalStatus.Ignored, DiscoveryProposalStatus.Superseded, null,
    };

    private readonly INetworkDiscoveryService _discovery;
    private readonly INetworkService _networks;
    private readonly INavigationService _navigation;
    private List<DiscoveryProposalRow> _all = new();
    private List<NetworkId?> _networkIds = new() { null };
    private int _statusFilterIndex;
    private int _networkFilterIndex;
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _loadVersion;

    public DiscoveryProposalsViewModel(INetworkDiscoveryService discovery, INetworkService networks, INavigationService navigation)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _networks = networks ?? throw new ArgumentNullException(nameof(networks));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
    }

    /// <summary>Entrega una acción en el hilo de interfaz (la fija la vista).</summary>
    public Func<Action, bool>? UiDispatch { get; set; }

    public ObservableCollection<DiscoveryProposalRow> Rows { get; } = new();

    /// <summary>Opciones del filtro de estado (localizadas).</summary>
    public IReadOnlyList<string> StatusFilters { get; } = StatusOrder
        .Select(s => UiText.Get(s is null ? "Discovery_Status_All" : "Discovery_Status_" + s, "Discovery_Status_" + s))
        .ToArray();

    /// <summary>Opciones del filtro de red.</summary>
    public ObservableCollection<string> NetworkFilters { get; } = new();

    public int StatusFilterIndex
    {
        get => _statusFilterIndex;
        set
        {
            if (SetProperty(ref _statusFilterIndex, Math.Clamp(value, 0, StatusOrder.Length - 1)))
            {
                _ = LoadAsync();
            }
        }
    }

    public int NetworkFilterIndex
    {
        get => _networkFilterIndex;
        set
        {
            if (value >= 0 && SetProperty(ref _networkFilterIndex, value))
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

    public bool IsEmpty => _hasLoaded && !_isLoading && Rows.Count == 0;

    public string CountText => string.Format(CultureInfo.CurrentCulture, UiText.Get("Discovery_CountFormat", "Discovery_CountFormat"), Rows.Count);

    /// <summary>Se suscribe a cambios de propuestas (el servicio los lanza fuera del hilo de interfaz).</summary>
    public void Attach() => _discovery.ProposalsChanged += OnProposalsChanged;

    /// <summary>Retira la suscripción.</summary>
    public void Detach() => _discovery.ProposalsChanged -= OnProposalsChanged;

    private void OnProposalsChanged(object? sender, EventArgs e)
    {
        if (UiDispatch is { } dispatch)
        {
            dispatch(() => _ = LoadAsync());
        }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var proposals = await _discovery.GetProposalsAsync(StatusOrder[_statusFilterIndex]).ConfigureAwait(true);
            var networks = await _networks.GetNetworksAsync().ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _all = proposals.Select(p => new DiscoveryProposalRow(p)).ToList();
            var previous = _networkFilterIndex < _networkIds.Count ? _networkIds[_networkFilterIndex] : null;
            _networkIds = new List<NetworkId?> { null };
            var names = new List<string> { UiText.Get("Discovery_AllNetworks", "Discovery_AllNetworks") };
            foreach (var n in networks.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                _networkIds.Add(n.Id);
                names.Add(n.Name);
            }

            NetworkFilters.Clear();
            foreach (var name in names)
            {
                NetworkFilters.Add(name);
            }

            var index = previous is null ? 0 : _networkIds.IndexOf(previous);
            SetProperty(ref _networkFilterIndex, Math.Max(index, 0), nameof(NetworkFilterIndex));
            ApplyFilter();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            if (version == _loadVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Acepta con lo confirmado por el usuario; el error queda en <see cref="ErrorMessage"/>.</summary>
    public async Task<bool> AcceptAsync(DiscoveryProposalRow row, DiscoveryAcceptOptions options)
        => await ResolveAsync(await _discovery.AcceptAsync(row.Proposal.Id, options).ConfigureAwait(true)).ConfigureAwait(true);

    public async Task<bool> RejectAsync(DiscoveryProposalRow row)
        => await ResolveAsync(await _discovery.RejectAsync(row.Proposal.Id).ConfigureAwait(true)).ConfigureAwait(true);

    public async Task<bool> IgnoreAsync(DiscoveryProposalRow row)
        => await ResolveAsync(await _discovery.IgnoreAsync(row.Proposal.Id).ConfigureAwait(true)).ConfigureAwait(true);

    private async Task<bool> ResolveAsync(CommandResult result)
    {
        ErrorMessage = result.Succeeded ? null : result.ErrorMessage;
        await LoadAsync().ConfigureAwait(true);
        return result.Succeeded;
    }

    [RelayCommand]
    private void OpenNetworks() => _navigation.NavigateTo(PageKeys.Networks);

    private void ApplyFilter()
    {
        var net = _networkFilterIndex < _networkIds.Count ? _networkIds[_networkFilterIndex] : null;
        var desired = _all.Where(r => net is null || r.Proposal.NetworkId == net).ToList();
        ObservableCollectionSync.Sync(Rows, desired);
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
