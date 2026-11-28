using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Networks;

/// <summary>Red de la paleta lateral (D18): color, nombre y número de asignaciones en la planta.</summary>
public sealed class PaletteNetworkItem : ObservableObject
{
    private Brush? _colorBrush;
    private int _count;

    public PaletteNetworkItem(NetworkDto network)
    {
        Network = network;
    }

    public NetworkDto Network { get; }

    public string Label => WlanText.Network(Network);

    public string ColorTokenKey => Network.ColorTokenKey;

    public string CidrText => Network.Cidr;

    public Brush? ColorBrush
    {
        get => _colorBrush;
        set => SetProperty(ref _colorBrush, value);
    }

    public int Count
    {
        get => _count;
        set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public string CountText => _count.ToString(CultureInfo.CurrentCulture);
}

/// <summary>Puerto cableado (roseta o puerto de rack) o interfaz inalámbrica de un AP, asignable a una red.</summary>
public sealed class AssignmentTargetItem : ObservableObject
{
    private NetworkDto? _network;
    private Brush? _colorBrush;
    private bool _isSelected;

    public AssignmentTargetItem(string key, PortId? portId, OutletId? outletId, string label, PlanPoint? position, bool isWireless, NetworkDto? network)
    {
        Key = key;
        PortId = portId;
        OutletId = outletId;
        Label = label;
        Position = position;
        IsWireless = isWireless;
        _network = network;
    }

    public string Key { get; }

    public PortId? PortId { get; }

    public OutletId? OutletId { get; }

    public string Label { get; }

    public PlanPoint? Position { get; }

    public bool IsWireless { get; }

    public bool IsWired => !IsWireless;

    public string KindText => IsWireless ? "Wi-Fi" : PortId is not null ? "Puerto" : "Roseta";

    /// <summary>Glifo Segoe Fluent: Wi-Fi para inalámbrico, conector de red para cableado.</summary>
    public string KindGlyph => IsWireless ? "" : "";

    public NetworkDto? Network
    {
        get => _network;
        set
        {
            if (SetProperty(ref _network, value))
            {
                OnPropertyChanged(nameof(NetworkId));
                OnPropertyChanged(nameof(NetworkText));
                OnPropertyChanged(nameof(ColorTokenKey));
                OnPropertyChanged(nameof(IsAssigned));
                OnPropertyChanged(nameof(IsUnassigned));
            }
        }
    }

    public NetworkId? NetworkId => _network?.Id;

    public string NetworkText => _network is null ? "Sin asignar" : WlanText.Network(_network);

    public string? ColorTokenKey => _network?.ColorTokenKey;

    public bool IsAssigned => _network is not null;

    public bool IsUnassigned => _network is null;

    public Brush? ColorBrush
    {
        get => _colorBrush;
        set => SetProperty(ref _colorBrush, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Indica si la asignación del servicio corresponde a este destino.</summary>
    public bool Matches(PortAssignmentDto a) =>
        a.PortId == PortId
        && a.OutletId == OutletId
        && a.IsWireless == IsWireless
        && (!IsWireless || string.Equals(a.Label, Label, StringComparison.Ordinal));

    public bool MatchesQuery(string query) =>
        NetworkRowItem.Contains(Label, query)
        || NetworkRowItem.Contains(NetworkText, query)
        || NetworkRowItem.Contains(KindText, query);
}

/// <summary>
/// Asignación de puertos sobre plano (ORC-188, D18): selector de local/planta, plano con la capa de
/// asignación, paleta de redes y lista de puertos/rosetas con asignación en un clic.
/// </summary>
public sealed partial class PortAssignmentViewModel : ObservableObject
{
    private readonly INetworkService _networkService;
    private readonly ISiteQueryService _siteService;
    private readonly List<AssignmentTargetItem> _targets = new();
    private List<PortAssignmentDto> _assignments = new();
    private Func<string?, Brush?>? _brushResolver;
    private FloorPlanDto? _plan;
    private PaletteNetworkItem? _activeNetwork;
    private AssignmentTargetItem? _selectedTarget;
    private int _selectedSiteIndex = -1;
    private int _selectedFloorIndex = -1;
    private int _scopeFilterIndex;
    private string _searchQuery = string.Empty;
    private bool _isLoading;
    private bool _isBusy;
    private string? _errorMessage;
    private string _statusText = string.Empty;
    private int _floorsVersion;
    private int _planVersion;

    public PortAssignmentViewModel(INetworkService networkService, ISiteQueryService siteService)
    {
        _networkService = networkService ?? throw new ArgumentNullException(nameof(networkService));
        _siteService = siteService ?? throw new ArgumentNullException(nameof(siteService));
    }

    /// <summary>Se lanza al cargar (o vaciar) el plano de la planta seleccionada.</summary>
    public event EventHandler<FloorPlanDto?>? PlanChanged;

    /// <summary>Se lanza cuando cambian marcadores, colores o filtro: la vista redibuja la capa.</summary>
    public event EventHandler? MarkersChanged;

    /// <summary>Se lanza al cambiar el destino seleccionado (clave, o nulo).</summary>
    public event EventHandler<string?>? SelectionChanged;

    public ObservableCollection<SiteDto> Sites { get; } = new();

    public ObservableCollection<FloorDto> Floors { get; } = new();

    public ObservableCollection<PaletteNetworkItem> PaletteNetworks { get; } = new();

    /// <summary>Destinos visibles tras filtro y búsqueda.</summary>
    public ObservableCollection<AssignmentTargetItem> Targets { get; } = new();

    public IReadOnlyList<string> ScopeFilters { get; } = new[] { "Todos", "Cableado", "Inalámbrico" };

    public FloorPlanDto? Plan => _plan;

    public FloorId? CurrentFloorId => _plan?.FloorId;

    public Func<string?, Brush?>? BrushResolver
    {
        get => _brushResolver;
        set
        {
            _brushResolver = value;
            RefreshBrushes();
        }
    }

    public int SelectedSiteIndex
    {
        get => _selectedSiteIndex;
        set
        {
            if (SetProperty(ref _selectedSiteIndex, value) && value >= 0 && value < Sites.Count)
            {
                _ = LoadFloorsAsync(Sites[value].Id);
            }
        }
    }

    public int SelectedFloorIndex
    {
        get => _selectedFloorIndex;
        set
        {
            if (SetProperty(ref _selectedFloorIndex, value) && value >= 0 && value < Floors.Count)
            {
                _ = LoadPlanAsync(Floors[value].Id);
            }
        }
    }

    /// <summary>0 = Todos, 1 = Cableado, 2 = Inalámbrico. Filtra lista y plano.</summary>
    public int ScopeFilterIndex
    {
        get => _scopeFilterIndex;
        set
        {
            if (SetProperty(ref _scopeFilterIndex, Math.Clamp(value, 0, 2)))
            {
                ApplyFilter();
                MarkersChanged?.Invoke(this, EventArgs.Empty);
            }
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

    /// <summary>Red activa de la paleta (la que se asigna en un clic).</summary>
    public PaletteNetworkItem? ActiveNetwork
    {
        get => _activeNetwork;
        private set
        {
            if (SetProperty(ref _activeNetwork, value))
            {
                OnPropertyChanged(nameof(ActivePaletteIndex));
                OnPropertyChanged(nameof(ActiveNetworkText));
            }
        }
    }

    /// <summary>Índice de la red activa en la paleta. Los valores negativos (vaciado de la lista) se ignoran.</summary>
    public int ActivePaletteIndex
    {
        get => _activeNetwork is null ? -1 : PaletteNetworks.IndexOf(_activeNetwork);
        set
        {
            if (value >= 0 && value < PaletteNetworks.Count)
            {
                ActiveNetwork = PaletteNetworks[value];
            }
        }
    }

    public string ActiveNetworkText => _activeNetwork is null
        ? "Elige una red de la paleta para asignar en un clic"
        : $"Asignando a {_activeNetwork.Label}";

    public AssignmentTargetItem? SelectedTarget
    {
        get => _selectedTarget;
        set
        {
            var previous = _selectedTarget;
            if (SetProperty(ref _selectedTarget, value))
            {
                if (previous is not null)
                {
                    previous.IsSelected = false;
                }

                if (value is not null)
                {
                    value.IsSelected = true;
                }

                OnPropertyChanged(nameof(SelectedTargetIndex));
                OnPropertyChanged(nameof(HasSelectedTarget));
                OnPropertyChanged(nameof(SelectedTargetText));
                SelectionChanged?.Invoke(this, value?.Key);
            }
        }
    }

    public int SelectedTargetIndex
    {
        get => _selectedTarget is null ? -1 : Targets.IndexOf(_selectedTarget);
        set => SelectedTarget = value >= 0 && value < Targets.Count ? Targets[value] : null;
    }

    public bool HasSelectedTarget => _selectedTarget is not null;

    public string SelectedTargetText => _selectedTarget is null
        ? "Ningún puerto seleccionado"
        : $"{_selectedTarget.Label} · {_selectedTarget.NetworkText}";

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsPlanEmpty));
                OnPropertyChanged(nameof(IsTargetListEmpty));
            }
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsPlanEmpty => !_isLoading && _plan is null;

    public bool HasPlan => _plan is not null;

    public string PlanTitle => _plan is null ? "Asignación de puertos" : $"Asignación de puertos · {_plan.FloorName}";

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

    /// <summary>Último resultado de una asignación (cabecera, estilo «Guardado»).</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => _statusText.Length > 0;

    public int TotalTargets => _targets.Count;

    public int AssignedTargets => _targets.Count(t => t.IsAssigned);

    /// <summary>Contador de cabecera de la lista: «12 de 18 asignados».</summary>
    public string AssignedCountText => string.Create(
        CultureInfo.CurrentCulture,
        $"{AssignedTargets} de {TotalTargets} asignados");

    public bool IsTargetListEmpty => !_isLoading && Targets.Count == 0;

    public string TargetEmptyText => _targets.Count == 0
        ? "Esta planta no tiene rosetas ni puertos documentados"
        : "Ningún puerto coincide con el filtro";

    [RelayCommand]
    private async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var sites = await _siteService.GetSitesAsync().ConfigureAwait(true);
            Sites.Clear();
            foreach (var site in sites)
            {
                Sites.Add(site);
            }

            var networks = await _networkService.GetNetworksAsync().ConfigureAwait(true);
            BuildPalette(networks);

            if (Sites.Count == 0)
            {
                IsLoading = false;
                SetPlan(null);
                return;
            }

            var preferred = 0;
            for (var i = 0; i < Sites.Count; i++)
            {
                if (Sites[i].FloorCount > 0)
                {
                    preferred = i;
                    break;
                }
            }

            _selectedSiteIndex = -1;
            SelectedSiteIndex = preferred;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
            IsLoading = false;
        }
    }

    /// <summary>Activa una red de la paleta y, si hay un destino seleccionado, se lo asigna (1 clic).</summary>
    public async Task ActivateNetworkAsync(PaletteNetworkItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ActiveNetwork = item;
        if (_selectedTarget is not null && _selectedTarget.NetworkId != item.Network.Id)
        {
            await AssignAsync(_selectedTarget).ConfigureAwait(true);
        }
    }

    /// <summary>Asigna el destino a la red activa de la paleta (sustituye la asignación previa).</summary>
    public async Task AssignAsync(AssignmentTargetItem target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var floorId = CurrentFloorId;
        var network = _activeNetwork?.Network;
        if (floorId is null || _isBusy)
        {
            return;
        }

        if (network is null)
        {
            StatusText = "Elige primero una red en la paleta";
            return;
        }

        if (target.NetworkId == network.Id)
        {
            return;
        }

        var dto = new PortAssignmentDto(target.PortId, target.OutletId, target.Label, network.Id, target.Position, target.IsWireless);
        IsBusy = true;
        try
        {
            await _networkService.AssignAsync(floorId.Value, dto).ConfigureAwait(true);
            _assignments.RemoveAll(target.Matches);
            _assignments.Add(dto);
            target.Network = network;
            target.ColorBrush = _brushResolver?.Invoke(target.ColorTokenKey);
            StatusText = $"{target.Label} → {WlanText.Network(network)}";
            ErrorMessage = null;
            AfterAssignmentChange(target);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Quita la asignación del destino. El servicio retira todas las asignaciones del mismo
    /// puerto/roseta (incluidos los SSID de un AP), así que las hermanas se vuelven a asignar.
    /// </summary>
    public async Task UnassignAsync(AssignmentTargetItem target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var floorId = CurrentFloorId;
        if (floorId is null || _isBusy || target.IsUnassigned)
        {
            return;
        }

        var siblings = _assignments
            .Where(a => a.PortId == target.PortId && a.OutletId == target.OutletId && !target.Matches(a))
            .ToList();

        IsBusy = true;
        try
        {
            await _networkService.UnassignAsync(floorId.Value, target.PortId, target.OutletId).ConfigureAwait(true);
            foreach (var sibling in siblings)
            {
                await _networkService.AssignAsync(floorId.Value, sibling).ConfigureAwait(true);
            }

            _assignments.RemoveAll(target.Matches);
            target.Network = null;
            target.ColorBrush = null;
            StatusText = $"{target.Label} → sin asignar";
            ErrorMessage = null;
            AfterAssignmentChange(target);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Selecciona el destino de un marcador pulsado en el plano.</summary>
    public void SelectByKey(string? key)
    {
        var target = key is null ? null : _targets.FirstOrDefault(t => t.Key == key);
        if (target is not null && !Targets.Contains(target))
        {
            // Visible en el plano pero oculto por la búsqueda: se limpia para poder mostrarlo.
            _searchQuery = string.Empty;
            OnPropertyChanged(nameof(SearchQuery));
            ApplyFilter();
        }

        SelectedTarget = target;
    }

    /// <summary>Marcadores para <see cref="PortAssignmentLayer"/> según el filtro cableado/inalámbrico.</summary>
    public IReadOnlyList<PortAssignmentMarker> BuildMarkers() =>
        _targets
            .Where(PassesScope)
            .Where(t => t.Position is not null)
            .Select(t => new PortAssignmentMarker(t.Key, t.Position!.Value, t.Label, t.ColorTokenKey, t.IsWireless))
            .ToList();

    /// <summary>Leyenda: redes con al menos un destino visible asignado, en el orden de la paleta.</summary>
    public IReadOnlyList<PortAssignmentLegendEntry> BuildLegend()
    {
        var used = _targets.Where(PassesScope).Where(t => t.NetworkId is not null).Select(t => t.NetworkId!.Value).ToHashSet();
        return PaletteNetworks
            .Where(p => used.Contains(p.Network.Id))
            .Select(p => new PortAssignmentLegendEntry(p.Label, p.ColorTokenKey))
            .ToList();
    }

    /// <summary>Vuelve a resolver los pinceles de color (tras cambiar el tema).</summary>
    public void RefreshBrushes()
    {
        foreach (var p in PaletteNetworks)
        {
            p.ColorBrush = _brushResolver?.Invoke(p.ColorTokenKey);
        }

        foreach (var t in _targets)
        {
            t.ColorBrush = t.ColorTokenKey is null ? null : _brushResolver?.Invoke(t.ColorTokenKey);
        }
    }

    private async Task LoadFloorsAsync(SiteId siteId)
    {
        var version = ++_floorsVersion;
        IsLoading = true;
        try
        {
            var floors = await _siteService.GetFloorsAsync(siteId).ConfigureAwait(true);
            if (version != _floorsVersion)
            {
                return;
            }

            Floors.Clear();
            foreach (var floor in floors)
            {
                Floors.Add(floor);
            }

            _selectedFloorIndex = -1;
            if (Floors.Count > 0)
            {
                SelectedFloorIndex = 0;
            }
            else
            {
                OnPropertyChanged(nameof(SelectedFloorIndex));
                IsLoading = false;
                SetPlan(null);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
            IsLoading = false;
        }
    }

    private async Task LoadPlanAsync(FloorId floorId)
    {
        var version = ++_planVersion;
        IsLoading = true;
        try
        {
            var planTask = _siteService.GetFloorPlanAsync(floorId);
            var assignmentsTask = _networkService.GetPortAssignmentsAsync(floorId);
            var networksTask = _networkService.GetNetworksAsync();
            var plan = await planTask.ConfigureAwait(true);
            var assignments = await assignmentsTask.ConfigureAwait(true);
            var networks = await networksTask.ConfigureAwait(true);
            if (version != _planVersion)
            {
                return;
            }

            BuildPalette(networks);
            _assignments = assignments.ToList();
            BuildTargets(plan, networks);
            IsLoading = false;
            SetPlan(plan);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
            IsLoading = false;
        }
    }

    private void SetPlan(FloorPlanDto? plan)
    {
        _plan = plan;
        if (plan is null)
        {
            _targets.Clear();
            _assignments.Clear();
            ApplyFilter();
        }

        OnPropertyChanged(nameof(Plan));
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(IsPlanEmpty));
        OnPropertyChanged(nameof(PlanTitle));
        PlanChanged?.Invoke(this, plan);
        MarkersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BuildPalette(IReadOnlyList<NetworkDto> networks)
    {
        var activeId = _activeNetwork?.Network.Id;
        PaletteNetworks.Clear();
        foreach (var n in networks)
        {
            PaletteNetworks.Add(new PaletteNetworkItem(n) { ColorBrush = _brushResolver?.Invoke(n.ColorTokenKey) });
        }

        _activeNetwork = null;
        ActiveNetwork = activeId is null ? null : PaletteNetworks.FirstOrDefault(p => p.Network.Id == activeId);
        OnPropertyChanged(nameof(ActivePaletteIndex));
        UpdatePaletteCounts();
    }

    private void BuildTargets(FloorPlanDto? plan, IReadOnlyList<NetworkDto> networks)
    {
        var byId = networks.ToDictionary(n => n.Id);
        NetworkDto? Resolve(PortAssignmentDto? a) => a is not null && byId.TryGetValue(a.NetworkId, out var n) ? n : null;

        SelectedTarget = null;
        _targets.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Rosetas del plano (cableado), estén o no asignadas.
        if (plan is not null)
        {
            foreach (var outlet in plan.Outlets.OrderBy(o => o.Code, StringComparer.CurrentCultureIgnoreCase))
            {
                var key = OutletKey(outlet.OutletId);
                var wired = _assignments.FirstOrDefault(a => !a.IsWireless && a.PortId is null && a.OutletId == outlet.OutletId);
                var label = outlet.EndpointName is null ? outlet.Code : $"{outlet.Code} · {outlet.EndpointName}";
                _targets.Add(new AssignmentTargetItem(key, null, outlet.OutletId, wired?.Label ?? label, outlet.Position, false, Resolve(wired)));
                seen.Add(key);
            }
        }

        // Resto de asignaciones: puertos de rack (cableado) e interfaces Wi-Fi de los AP.
        foreach (var a in _assignments
            .OrderBy(a => a.IsWireless)
            .ThenBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase))
        {
            var key = a.IsWireless
                ? $"wlan:{a.PortId?.Value}:{a.OutletId?.Value}:{a.Label}"
                : a.PortId is { } portId ? $"port:{portId.Value}" : a.OutletId is { } outletId ? OutletKey(outletId) : $"label:{a.Label}";
            if (!seen.Add(key))
            {
                continue;
            }

            _targets.Add(new AssignmentTargetItem(key, a.PortId, a.OutletId, a.Label, a.PlanPosition, a.IsWireless, Resolve(a)));
        }

        foreach (var t in _targets)
        {
            t.ColorBrush = t.ColorTokenKey is null ? null : _brushResolver?.Invoke(t.ColorTokenKey);
        }

        UpdatePaletteCounts();
        ApplyFilter();
    }

    private static string OutletKey(OutletId id) => $"outlet:{id.Value}";

    private bool PassesScope(AssignmentTargetItem t) => _scopeFilterIndex switch
    {
        1 => t.IsWired,
        2 => t.IsWireless,
        _ => true,
    };

    private void ApplyFilter()
    {
        var query = _searchQuery.Trim();
        var desired = _targets
            .Where(PassesScope)
            .Where(t => query.Length == 0 || t.MatchesQuery(query))
            .ToList();

        NetworksViewModel.SyncCollection(Targets, desired);
        if (_selectedTarget is not null && !Targets.Contains(_selectedTarget))
        {
            SelectedTarget = null;
        }

        OnPropertyChanged(nameof(SelectedTargetIndex));
        RaiseCountsChanged();
    }

    private void AfterAssignmentChange(AssignmentTargetItem target)
    {
        UpdatePaletteCounts();
        RaiseCountsChanged();
        if (ReferenceEquals(target, _selectedTarget))
        {
            OnPropertyChanged(nameof(SelectedTargetText));
        }

        MarkersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdatePaletteCounts()
    {
        foreach (var p in PaletteNetworks)
        {
            p.Count = _targets.Count(t => t.NetworkId == p.Network.Id);
        }
    }

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(TotalTargets));
        OnPropertyChanged(nameof(AssignedTargets));
        OnPropertyChanged(nameof(AssignedCountText));
        OnPropertyChanged(nameof(IsTargetListEmpty));
        OnPropertyChanged(nameof(TargetEmptyText));
    }
}
