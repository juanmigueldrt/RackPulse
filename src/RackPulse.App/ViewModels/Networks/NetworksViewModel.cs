using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.Tags;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Resources;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Collections;
using RackPulse.Core.Tags;

namespace RackPulse.App.ViewModels.Networks;

/// <summary>Fila de la tabla LAN/VLAN (D15): textos ya formateados y pincel del token de color.</summary>
public sealed class NetworkRowItem : ObservableObject
{
    private Brush? _colorBrush;

    public NetworkRowItem(NetworkDto network, Microsoft.UI.Xaml.FrameworkElement? tagScope = null)
    {
        Network = network;
        TagChips = TagChipItem.From(network.Tags, tagScope);
        FoldedTags = network.Tags?.Select(t => TagQuery.Fold(t.Name)).ToArray() ?? Array.Empty<string>();
    }

    /// <summary>Chips de etiquetas de la red (ORC-259).</summary>
    public IReadOnlyList<TagChipItem> TagChips { get; }

    /// <summary>Tooltip con todas las etiquetas («#a #b»).</summary>
    public string TagsTooltip => string.Join(' ', TagChips.Select(t => t.HashName));

    /// <summary>Hay etiquetas que mostrar.</summary>
    public bool HasTags => TagChips.Count > 0;

    /// <summary>Nombres de etiqueta normalizados (filtro).</summary>
    public IReadOnlyList<string> FoldedTags { get; }

    /// <summary>Vuelve a resolver los colores de las etiquetas (cambio de tema).</summary>
    public void RefreshTags(Microsoft.UI.Xaml.FrameworkElement? scope)
    {
        foreach (var chip in TagChips)
        {
            chip.Refresh(scope);
        }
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
    private readonly INetworkDiscoveryService? _discovery;
    private readonly ISnmpTopologyImportService? _snmp;
    private DiscoveryScanRunId? _runId;
    private bool _runIsSnmp;
    private List<NetworkRowItem> _all = new();
    private Func<string?, Brush?>? _brushResolver;
    private IReadOnlyList<TagFilterChip> _tagChips = Array.Empty<TagFilterChip>();
    private string _searchQuery = string.Empty;
    private int _kindFilterIndex;
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _loadVersion;

    public NetworksViewModel(INetworkService networkService, INavigationService navigation, INetworkDiscoveryService? discovery = null, ISnmpTopologyImportService? snmp = null)
    {
        _discovery = discovery;
        _snmp = snmp;
        _networkService = networkService ?? throw new ArgumentNullException(nameof(networkService));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
    }

    /// <summary>Servicio de redes (lo usa <c>NetworkEditorDialog</c> para guardar).</summary>
    public INetworkService NetworkService => _networkService;

    /// <summary>Filas visibles tras búsqueda y filtro.</summary>
    public ObservableCollection<NetworkRowItem> Networks { get; } = new();

    /// <summary>Todas las redes cargadas (validación de VLAN ID única en el editor).</summary>
    public IReadOnlyList<NetworkDto> AllNetworks => _all.Select(r => r.Network).ToList();

    /// <summary>Elemento cuyo tema resuelve el color de las etiquetas (lo fija la vista).</summary>
    public Microsoft.UI.Xaml.FrameworkElement? TagScope { get; set; }

    /// <summary>Chips de filtro por etiqueta (ORC-259; multi-selección AND).</summary>
    public IReadOnlyList<TagFilterChip> TagChips
    {
        get => _tagChips;
        private set
        {
            if (SetProperty(ref _tagChips, value))
            {
                OnPropertyChanged(nameof(HasTagChips));
            }
        }
    }

    public bool HasTagChips => _tagChips.Count > 0;

    /// <summary>Marca o desmarca un chip y reaplica el filtro.</summary>
    public void SetTagSelected(TagFilterChip chip, bool selected)
    {
        ArgumentNullException.ThrowIfNull(chip);
        chip.IsSelected = selected;
        ApplyFilter();
    }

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

            _all = networks.Select(n => new NetworkRowItem(n, TagScope)).ToList();
            RebuildTagChips();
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

    // ------------------------------------------------------------------ Descubrimiento (ORC-257)

    private bool _isDiscovering;
    private bool _discoveryIndeterminate;
    private double _discoveryProgressValue;
    private string _discoveryTitle = string.Empty;
    private string _discoveryMessage = string.Empty;
    private bool _showDiscoveryDone;
    private string _discoveryDoneMessage = string.Empty;
    private int _pendingProposals;
    private NetworkRowItem? _selectedNetwork;

    /// <summary>Entrega una acción en el hilo de interfaz (la fija la vista): los eventos del servicio llegan de otro hilo.</summary>
    public Func<Action, bool>? UiDispatch { get; set; }

    /// <summary>Hay un barrido en curso.</summary>
    public bool IsDiscovering
    {
        get => _isDiscovering;
        private set
        {
            if (SetProperty(ref _isDiscovering, value))
            {
                OnPropertyChanged(nameof(CanDiscover));
                OnPropertyChanged(nameof(CanImportSnmp));
            }
        }
    }

    /// <summary>Barra de progreso sin valor (barrido recuperado al volver a la página).</summary>
    public bool DiscoveryIndeterminate { get => _discoveryIndeterminate; private set => SetProperty(ref _discoveryIndeterminate, value); }

    /// <summary>Progreso 0-100.</summary>
    public double DiscoveryProgressValue { get => _discoveryProgressValue; private set => SetProperty(ref _discoveryProgressValue, value); }

    /// <summary>Título del aviso de progreso.</summary>
    public string DiscoveryTitle { get => _discoveryTitle; private set => SetProperty(ref _discoveryTitle, value); }

    /// <summary>Mensaje del aviso de progreso.</summary>
    public string DiscoveryMessage { get => _discoveryMessage; private set => SetProperty(ref _discoveryMessage, value); }

    /// <summary>Aviso final visible.</summary>
    public bool ShowDiscoveryDone
    {
        get => _showDiscoveryDone;
        set => SetProperty(ref _showDiscoveryDone, value);
    }

    /// <summary>Mensaje del aviso final.</summary>
    public string DiscoveryDoneMessage { get => _discoveryDoneMessage; private set => SetProperty(ref _discoveryDoneMessage, value); }

    /// <summary>Propuestas pendientes.</summary>
    public int PendingProposals
    {
        get => _pendingProposals;
        private set
        {
            if (SetProperty(ref _pendingProposals, value))
            {
                OnPropertyChanged(nameof(PendingProposalsText));
            }
        }
    }

    /// <summary>«(3)» o vacío.</summary>
    public string PendingProposalsText => _pendingProposals > 0 ? string.Create(CultureInfo.CurrentCulture, $"({_pendingProposals})") : string.Empty;

    /// <summary>Red seleccionada en la tabla (acción de la barra de herramientas).</summary>
    public NetworkRowItem? SelectedNetwork
    {
        get => _selectedNetwork;
        set
        {
            if (SetProperty(ref _selectedNetwork, value))
            {
                OnPropertyChanged(nameof(CanDiscover));
            }
        }
    }

    /// <summary>Se puede lanzar un barrido de la red seleccionada.</summary>
    public bool CanDiscover => _discovery is not null && !_isDiscovering && _selectedNetwork is not null;

    /// <summary>Se puede lanzar la importación SNMP/LLDP (ORC-258).</summary>
    public bool CanImportSnmp => _snmp is not null && !_isDiscovering;

    /// <summary>Servicio de perfiles SNMP (lo usa la vista para abrir el diálogo de perfiles).</summary>
    public ISnmpTopologyImportService? SnmpService => _snmp;

    /// <summary>Se suscribe a los eventos del servicio y recupera el estado (la suscripción se retira al salir; el barrido sigue).</summary>
    public void AttachDiscovery()
    {
        if (_snmp is not null)
        {
            _snmp.ProgressChanged += OnSnmpProgress;
            _snmp.RunCompleted += OnDiscoveryCompleted;
            _snmp.ProposalsChanged += OnProposalsChanged;
            if (_snmp.IsRunning && !_isDiscovering)
            {
                _runIsSnmp = true;
                DiscoveryTitle = UiText.Get("Snmp_RunningTitleGeneric", "Snmp_RunningTitleGeneric");
                DiscoveryMessage = string.Empty;
                DiscoveryIndeterminate = true;
                IsDiscovering = true;
            }
        }

        if (_discovery is null)
        {
            return;
        }

        _discovery.ProgressChanged += OnDiscoveryProgress;
        _discovery.RunCompleted += OnDiscoveryCompleted;
        _discovery.ProposalsChanged += OnProposalsChanged;
        if (_discovery.IsRunning && !_isDiscovering)
        {
            DiscoveryTitle = UiText.Get("Discovery_RunningTitleGeneric", "Discovery_RunningTitleGeneric");
            DiscoveryMessage = string.Empty;
            DiscoveryIndeterminate = true;
            IsDiscovering = true;
        }

        _ = RefreshPendingAsync();
    }

    /// <summary>Retira la suscripción (no cancela el barrido).</summary>
    public void DetachDiscovery()
    {
        if (_snmp is not null)
        {
            _snmp.ProgressChanged -= OnSnmpProgress;
            _snmp.RunCompleted -= OnDiscoveryCompleted;
            _snmp.ProposalsChanged -= OnProposalsChanged;
        }

        if (_discovery is null)
        {
            return;
        }

        _discovery.ProgressChanged -= OnDiscoveryProgress;
        _discovery.RunCompleted -= OnDiscoveryCompleted;
        _discovery.ProposalsChanged -= OnProposalsChanged;
    }

    private void Post(Action action)
    {
        if (UiDispatch is null || !UiDispatch(action))
        {
            return; // sin hilo de interfaz (vista descargada): nada que actualizar
        }
    }

    private void OnDiscoveryProgress(object? sender, DiscoveryProgress p) => Post(() =>
    {
        DiscoveryIndeterminate = false;
        DiscoveryProgressValue = p.Total == 0 ? 0 : 100d * p.Done / p.Total;
        DiscoveryMessage = string.Format(CultureInfo.CurrentCulture, UiText.Get("Discovery_ProgressFormat", "Discovery_ProgressFormat"), p.Done, p.Total, p.Found);
    });

    private void OnSnmpProgress(object? sender, DiscoveryProgress p) => Post(() =>
    {
        DiscoveryIndeterminate = false;
        DiscoveryProgressValue = p.Total == 0 ? 0 : 100d * p.Done / p.Total;
        DiscoveryMessage = string.Format(CultureInfo.CurrentCulture, UiText.Get("Snmp_ProgressFormat", "Snmp_ProgressFormat"), p.Done, p.Total, p.Found);
    });

    private void OnDiscoveryCompleted(object? sender, DiscoveryScanRunDto run) => Post(() =>
    {
        IsDiscovering = false;
        switch (run.Status)
        {
            case DiscoveryRunStatus.Completed:
                DiscoveryDoneMessage = string.Format(CultureInfo.CurrentCulture,
                    run.Source == DiscoverySource.Snmp ? UiText.Get("Snmp_DoneFormat", "Snmp_DoneFormat") : UiText.Get("Discovery_DoneFormat", "Discovery_DoneFormat"),
                    run.NewProposals, run.HostsResponded);
                ShowDiscoveryDone = true;
                break;
            case DiscoveryRunStatus.Cancelled:
                DiscoveryDoneMessage = UiText.Get("Discovery_CancelledMessage", "Discovery_CancelledMessage");
                ShowDiscoveryDone = true;
                break;
            default:
                ErrorMessage = run.ErrorMessage ?? UiText.Get("Discovery_FailedMessage", "Discovery_FailedMessage");
                break;
        }

        _ = RefreshPendingAsync();
    });

    private void OnProposalsChanged(object? sender, EventArgs e) => Post(() => _ = RefreshPendingAsync());

    private async Task RefreshPendingAsync()
    {
        if (_discovery is null)
        {
            return;
        }

        try
        {
            PendingProposals = await _discovery.CountPendingAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.EntityFrameworkCore.DbUpdateException or Microsoft.Data.Sqlite.SqliteException)
        {
            System.Diagnostics.Debug.WriteLine($"NetworksViewModel: no se pudo contar propuestas: {ex.GetType().Name}");
        }
    }

    /// <summary>Lanza el barrido de la red indicada (o la seleccionada). Nunca abre diálogos.</summary>
    [RelayCommand]
    private async Task DiscoverAsync(NetworkRowItem? row)
    {
        var target = row ?? _selectedNetwork;
        if (_discovery is null || target is null || _isDiscovering)
        {
            return;
        }

        ShowDiscoveryDone = false;
        var result = await _discovery.StartArpScanAsync(target.Network.Id).ConfigureAwait(true);
        if (result.Failed)
        {
            ErrorMessage = result.ErrorMessage;
            return;
        }

        ErrorMessage = null;
        _runIsSnmp = false;
        _runId = result.Value!.Id;
        DiscoveryProgressValue = 0;
        DiscoveryIndeterminate = false;
        DiscoveryTitle = string.Format(CultureInfo.CurrentCulture, UiText.Get("Discovery_RunningTitle", "Discovery_RunningTitle"), target.Cidr);
        DiscoveryMessage = string.Format(CultureInfo.CurrentCulture, UiText.Get("Discovery_ProgressFormat", "Discovery_ProgressFormat"), 0, result.Value.HostsPlanned, 0);
        IsDiscovering = true;
    }

    /// <summary>Lanza la importación SNMP/LLDP de todos los equipos configurados. En segundo plano y sin diálogos.</summary>
    [RelayCommand]
    private async Task ImportSnmpAsync()
    {
        if (_snmp is null || _isDiscovering)
        {
            return;
        }

        ShowDiscoveryDone = false;
        var result = await _snmp.StartImportAsync().ConfigureAwait(true);
        if (result.Failed)
        {
            ErrorMessage = result.ErrorMessage;
            return;
        }

        ErrorMessage = null;
        _runIsSnmp = true;
        _runId = result.Value!.Id;
        DiscoveryProgressValue = 0;
        DiscoveryIndeterminate = false;
        DiscoveryTitle = string.Format(CultureInfo.CurrentCulture, UiText.Get("Snmp_RunningTitle", "Snmp_RunningTitle"), result.Value.Target);
        DiscoveryMessage = string.Format(CultureInfo.CurrentCulture, UiText.Get("Snmp_ProgressFormat", "Snmp_ProgressFormat"), 0, result.Value.HostsPlanned, 0);
        IsDiscovering = true;
    }

    [RelayCommand]
    private async Task CancelDiscoveryAsync()
    {
        if (_runId is not { } id)
        {
            return;
        }

        if (_runIsSnmp && _snmp is not null)
        {
            await _snmp.CancelAsync(id).ConfigureAwait(true);
        }
        else if (_discovery is not null)
        {
            await _discovery.CancelAsync(id).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void OpenProposals() => _navigation.NavigateTo(PageKeys.DiscoveryProposals);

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
            row.RefreshTags(TagScope);
        }
    }

    private void ApplyFilter()
    {
        // ORC-259: «#etiqueta», «tag:x» y los chips marcados se combinan en AND; el resto es texto libre.
        var parsed = TagQuery.Parse(_searchQuery);
        var wanted = parsed.Tags.Concat(_tagChips.Where(c => c.IsSelected).Select(c => c.Folded)).Distinct(StringComparer.Ordinal).ToArray();
        var query = parsed.Text.Trim();
        var desired = _all
            .Where(r => _kindFilterIndex switch
            {
                1 => r.IsLan,
                2 => r.IsVlan,
                _ => true,
            })
            .Where(r => wanted.Length == 0 || TagQuery.Matches(wanted, r.FoldedTags))
            .Where(r => query.Length == 0 || r.Matches(query))
            .ToList();

        SyncCollection(Networks, desired);
        RaiseSummaryChanged();
    }

    /// <summary>Chips con las etiquetas que usan las redes cargadas; conserva las marcadas que siguen existiendo.</summary>
    private void RebuildTagChips()
    {
        var keep = _tagChips.Where(c => c.IsSelected).Select(c => c.Folded).ToHashSet(StringComparer.Ordinal);
        TagChips = _all
            .SelectMany(r => r.Network.Tags ?? Array.Empty<TagRefDto>())
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new TagFilterChip(t))
            .ToArray();
        foreach (var chip in _tagChips)
        {
            chip.IsSelected = keep.Contains(chip.Folded);
        }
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
    /// <remarks>
    /// OPT-B2 · B5: delega en <see cref="ObservableCollectionSync.Sync{T}"/> (identidad por referencia, O(n) en el caso
    /// habitual) en lugar del bucle propio con <c>IndexOf</c> (O(n²)). Lo usan también WLAN y asignación de puertos.
    /// </remarks>
    internal static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
        => ObservableCollectionSync.Sync(target, desired);
}
