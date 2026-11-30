using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;

namespace RackPulse.App.ViewModels.Sites;

/// <summary>Pestaña («pill») de planta: <c>P0</c>, <c>P1</c>…</summary>
public sealed class FloorTabItem
{
    public FloorTabItem(FloorDto floor)
    {
        Floor = floor;
        ShortLabel = string.Create(CultureInfo.InvariantCulture, $"P{floor.Level}");
    }

    public FloorDto Floor { get; }
    public FloorId Id => Floor.Id;
    public string ShortLabel { get; }
    public string Name => Floor.Name;
    public override string ToString() => ShortLabel;
}

/// <summary>Fila del resumen de habitaciones del panel lateral.</summary>
public sealed class RoomSummaryItem
{
    public RoomSummaryItem(RoomDto room, double areaM2, int outlets, int racks)
    {
        Room = room;
        OutletCount = outlets;
        RackCount = racks;
        AreaText = string.Create(CultureInfo.CurrentCulture, $"{areaM2:0.#} m²");
        CountsText = $"{outlets} {(outlets == 1 ? "roseta" : "rosetas")}" + (racks > 0 ? $" · {racks} {(racks == 1 ? "rack" : "racks")}" : string.Empty);
    }

    /// <summary>P1 · ORC-212: fila de la sala lógica DEFAULT (sin contorno, sin acciones).</summary>
    /// <param name="defaultRoomId">Sala DEFAULT, o nula.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="outlets">Rosetas asignadas (incluidas las sin sala).</param>
    /// <param name="racks">Racks asignados (incluidos los sin sala).</param>
    /// <returns>Fila.</returns>
    public static RoomSummaryItem ForDefault(RoomId? defaultRoomId, FloorId floorId, int outlets, int racks)
    {
        var room = new RoomDto(defaultRoomId ?? default, floorId, "DEFAULT (Sin asignar)", "Sala lógica sin contorno", Array.Empty<PlanPoint>(), RoomShapeKind.Polygon, IsDefault: true);
        return new RoomSummaryItem(room, 0, outlets, racks) { AreaText = "sin contorno" };
    }

    public RoomDto Room { get; }
    public string Name => Room.Name;
    public string Category => Room.Category;
    public string AreaText { get; private init; }
    public string CountsText { get; }

    /// <summary>P1 · ORC-231: rosetas asignadas a la sala (para la confirmación de borrado).</summary>
    public int OutletCount { get; }

    /// <summary>P1 · ORC-231: racks asignados a la sala (para la confirmación de borrado).</summary>
    public int RackCount { get; }

    /// <summary>Es la sala lógica DEFAULT.</summary>
    public bool IsDefault => Room.IsDefault;

    /// <summary>P1 · ORC-231: la sala se puede editar o borrar (todas salvo la DEFAULT).</summary>
    public bool IsEditable => !Room.IsDefault;

    /// <summary>Visibilidad del badge «Predeterminada».</summary>
    public Microsoft.UI.Xaml.Visibility DefaultBadgeVisibility => IsDefault ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
}

/// <summary>Fila del resumen de rosetas del panel lateral.</summary>
public sealed class OutletSummaryItem
{
    public OutletSummaryItem(OutletPlacementDto outlet, string? roomName)
    {
        Outlet = outlet;
        RoomName = roomName ?? "Sin habitación";
        EndpointText = string.IsNullOrWhiteSpace(outlet.EndpointName) ? "Libre" : outlet.EndpointName!;
        IsConnected = !string.IsNullOrWhiteSpace(outlet.EndpointName);
    }

    public OutletPlacementDto Outlet { get; }
    public string Code => Outlet.Code;
    public string RoomName { get; }
    public string EndpointText { get; }
    public bool IsConnected { get; }
    public bool IsFree => !IsConnected;
}

/// <summary>Selector de local en la cabecera del plano.</summary>
public sealed class SiteOptionItem
{
    public SiteOptionItem(SiteDto site) => Site = site;

    public SiteDto Site { get; }
    public SiteId Id => Site.Id;
    public string Name => Site.Name;
    public override string ToString() => Site.Name;
}

/// <summary>
/// ViewModel del plano de planta de solo lectura (ORC-186 · D02/L02). Acepta como parámetro de navegación
/// un <see cref="SiteId"/> (abre la planta más baja) o un <see cref="FloorId"/> (busca su local).
/// </summary>
public sealed partial class FloorPlanViewModel : ObservableObject
{
    private readonly ISiteQueryService _sites;
    private readonly INavigationService _navigation;
    private CancellationTokenSource? _cts;
    private bool _suppressSelection;

    private bool _isLoading;
    private int _selectedSiteIndex = -1;
    private int _selectedFloorIndex = -1;
    private FloorPlanDto? _plan;
    private string _title = "Plano de planta";
    private string _breadcrumb = "Locales";
    private string _areaText = "—";
    private string _roomsText = "0";
    private string _racksText = "0";
    private string _outletsText = "0";
    private string _outletsDetailText = string.Empty;
    private bool _hasPlan;
    private bool _isEmpty;

    public FloorPlanViewModel(ISiteQueryService sites, INavigationService navigation)
    {
        _sites = sites;
        _navigation = navigation;
    }

    /// <summary>Plano cargado: la vista llama a <c>FloorPlanCanvas.Load</c>.</summary>
    public event EventHandler<FloorPlanDto>? PlanLoaded;

    public ObservableCollection<SiteOptionItem> SiteOptions { get; } = new();

    public ObservableCollection<FloorTabItem> Floors { get; } = new();

    public ObservableCollection<RoomSummaryItem> Rooms { get; } = new();

    public ObservableCollection<OutletSummaryItem> Outlets { get; } = new();

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Índice del local en el selector de cabecera.</summary>
    public int SelectedSiteIndex
    {
        get => _selectedSiteIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _selectedSiteIndex, value) || _suppressSelection)
            {
                return;
            }

            if (value < SiteOptions.Count)
            {
                Restart();
                _ = LoadSiteAsync(SiteOptions[value].Id, preferredFloor: null);
            }
        }
    }

    /// <summary>Índice de la planta activa en las pills.</summary>
    public int SelectedFloorIndex
    {
        get => _selectedFloorIndex;
        set
        {
            if (value < 0 || !SetProperty(ref _selectedFloorIndex, value) || _suppressSelection)
            {
                return;
            }

            if (value < Floors.Count)
            {
                Restart();
                _ = LoadPlanAsync(Floors[value].Floor);
            }
        }
    }

    public FloorPlanDto? Plan
    {
        get => _plan;
        private set => SetProperty(ref _plan, value);
    }

    /// <summary>Planta activa, o nulo.</summary>
    public FloorTabItem? ActiveFloor =>
        _selectedFloorIndex >= 0 && _selectedFloorIndex < Floors.Count ? Floors[_selectedFloorIndex] : null;

    /// <summary>Local activo, o nulo.</summary>
    public SiteOptionItem? ActiveSite =>
        _selectedSiteIndex >= 0 && _selectedSiteIndex < SiteOptions.Count ? SiteOptions[_selectedSiteIndex] : null;

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Breadcrumb
    {
        get => _breadcrumb;
        private set => SetProperty(ref _breadcrumb, value);
    }

    public string AreaText
    {
        get => _areaText;
        private set => SetProperty(ref _areaText, value);
    }

    public string RoomsText
    {
        get => _roomsText;
        private set => SetProperty(ref _roomsText, value);
    }

    public string RacksText
    {
        get => _racksText;
        private set => SetProperty(ref _racksText, value);
    }

    public string OutletsText
    {
        get => _outletsText;
        private set => SetProperty(ref _outletsText, value);
    }

    /// <summary>«8 conectadas · 3 libres».</summary>
    public string OutletsDetailText
    {
        get => _outletsDetailText;
        private set => SetProperty(ref _outletsDetailText, value);
    }

    public bool HasPlan
    {
        get => _hasPlan;
        private set => SetProperty(ref _hasPlan, value);
    }

    /// <summary>Sin plano que mostrar (local sin plantas o planta inexistente).</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Carga a partir del parámetro de navegación (<see cref="SiteId"/>, <see cref="FloorId"/> o nada).</summary>
    public async Task LoadAsync(object? parameter)
    {
        var ct = Restart();
        IsLoading = true;
        try
        {
            var sites = await _sites.GetSitesAsync(ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _suppressSelection = true;
            SiteOptions.Clear();
            foreach (var s in sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                SiteOptions.Add(new SiteOptionItem(s));
            }

            _suppressSelection = false;

            SiteId? siteId = null;
            FloorId? floorId = null;
            switch (parameter)
            {
                case SiteId sid:
                    siteId = sid;
                    break;
                case FloorId fid:
                    floorId = fid;
                    siteId = await FindSiteOfFloorAsync(fid, ct);
                    break;
            }

            siteId ??= SiteOptions.FirstOrDefault()?.Id;
            if (siteId is null)
            {
                ShowEmpty("No hay locales");
                return;
            }

            await LoadSiteAsync(siteId.Value, floorId);
        }
        catch (OperationCanceledException)
        {
            // Sustituida por otra carga.
        }
        finally
        {
            _suppressSelection = false;
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private void BackToSites() => _navigation.NavigateTo(PageKeys.Sites, ActiveSite?.Id);

    [RelayCommand]
    private void OpenRackOnPlan()
    {
        if (ActiveFloor is { } floor)
        {
            _navigation.NavigateTo(PageKeys.RackOnPlan, floor.Id);
        }
    }

    [RelayCommand]
    private void OpenEditor()
    {
        if (ActiveFloor is { } floor)
        {
            _navigation.NavigateTo(PageKeys.FloorPlanEditor, floor.Id);
        }
    }

    private async Task LoadSiteAsync(SiteId siteId, FloorId? preferredFloor)
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        try
        {
            var floors = await _sites.GetFloorsAsync(siteId, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _suppressSelection = true;
            var siteIndex = IndexOf(SiteOptions, s => s.Id == siteId);
            // Se notifica siempre: al vaciar las colecciones el control pudo quedarse en -1.
            _selectedSiteIndex = siteIndex;
            OnPropertyChanged(nameof(SelectedSiteIndex));
            OnPropertyChanged(nameof(ActiveSite));

            Floors.Clear();
            foreach (var f in floors.OrderBy(f => f.Level))
            {
                Floors.Add(new FloorTabItem(f));
            }

            var floorIndex = preferredFloor is { } pf ? IndexOf(Floors, f => f.Id == pf) : -1;
            if (floorIndex < 0 && Floors.Count > 0)
            {
                floorIndex = 0;
            }

            _selectedFloorIndex = floorIndex;
            OnPropertyChanged(nameof(SelectedFloorIndex));
            _suppressSelection = false;

            if (floorIndex < 0)
            {
                ShowEmpty("Este local aún no tiene plantas");
                return;
            }

            await LoadPlanAsync(Floors[floorIndex].Floor);
        }
        catch (OperationCanceledException)
        {
            // Sustituida por otra carga.
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    private async Task LoadPlanAsync(FloorDto floor)
    {
        var ct = _cts?.Token ?? CancellationToken.None;
        OnPropertyChanged(nameof(ActiveFloor));
        try
        {
            var plan = await _sites.GetFloorPlanAsync(floor.Id, ct);
            if (ct.IsCancellationRequested || ActiveFloor?.Id != floor.Id)
            {
                return;
            }

            if (plan is null)
            {
                ShowEmpty("La planta no tiene plano");
                return;
            }

            ApplyPlan(plan, floor);
        }
        catch (OperationCanceledException)
        {
            // Sustituida por otra carga.
        }
    }

    private void ApplyPlan(FloorPlanDto plan, FloorDto floor)
    {
        Plan = plan;
        HasPlan = true;
        IsEmpty = false;

        var siteName = string.IsNullOrWhiteSpace(plan.SiteName) ? ActiveSite?.Name ?? string.Empty : plan.SiteName;
        Title = $"{siteName} — Plano de planta";
        Breadcrumb = $"Locales  ›  {siteName}  ›  {(string.IsNullOrWhiteSpace(plan.FloorName) ? floor.Name : plan.FloorName)}";

        var pxPerM = plan.PxPerMeter > 0 ? plan.PxPerMeter : floor.PxPerMeter;
        var roomAreas = plan.Rooms.ToDictionary(r => r.Id, r => AreaM2(r.Outline, pxPerM));
        var total = roomAreas.Count > 0
            ? roomAreas.Values.Sum()
            : pxPerM > 0 ? plan.PlanWidthPx * plan.PlanHeightPx / (pxPerM * pxPerM) : 0;

        AreaText = string.Create(CultureInfo.CurrentCulture, $"{total:0} m²");
        RoomsText = plan.Rooms.Count.ToString(CultureInfo.CurrentCulture);
        RacksText = plan.Racks.Count.ToString(CultureInfo.CurrentCulture);
        OutletsText = plan.Outlets.Count.ToString(CultureInfo.CurrentCulture);
        var connected = plan.Outlets.Count(o => !string.IsNullOrWhiteSpace(o.EndpointName));
        OutletsDetailText = $"{connected} conectadas · {plan.Outlets.Count - connected} libres";

        Rooms.Clear();
        // P1 · ORC-212: la sala lógica DEFAULT va primero, con su recuento real (sala asignada; si falta, por geometría).
        var occupancy = RoomOccupancy.Compute(plan);
        int RacksIn(RoomDto room) => plan.Racks.Count(r => r.RoomId is { } id ? id == room.Id : Contains(room.Outline, r.Position));
        var defaultRacks = plan.Racks.Count(r => r.RoomId is { } id
            ? id == plan.DefaultRoomId || plan.Rooms.All(x => x.Id != id)
            : plan.Rooms.All(x => !Contains(x.Outline, r.Position)));
        var defaultOutlets = plan.Outlets.Count(o => o.RoomId is not { } id || id == plan.DefaultRoomId || plan.Rooms.All(x => x.Id != id));
        Rooms.Add(RoomSummaryItem.ForDefault(plan.DefaultRoomId, plan.FloorId, defaultOutlets, defaultRacks));
        foreach (var room in plan.Rooms.Where(r => !r.IsDefault).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var outlets = occupancy.CountOf(room.Id).Outlets;
            Rooms.Add(new RoomSummaryItem(room, roomAreas[room.Id], outlets, RacksIn(room)));
        }

        var roomNames = plan.Rooms.ToDictionary(r => r.Id, r => r.Name);
        if (plan.DefaultRoomId is { } defaultId)
        {
            roomNames[defaultId] = "DEFAULT (Sin asignar)";
        }
        Outlets.Clear();
        foreach (var outlet in plan.Outlets.OrderBy(o => o.Code, StringComparer.OrdinalIgnoreCase))
        {
            var roomName = outlet.RoomId is { } rid && roomNames.TryGetValue(rid, out var n) ? n : null;
            Outlets.Add(new OutletSummaryItem(outlet, roomName));
        }

        PlanLoaded?.Invoke(this, plan);
    }

    private void ShowEmpty(string message)
    {
        Plan = null;
        HasPlan = false;
        IsEmpty = true;
        AreaText = "—";
        RoomsText = RacksText = OutletsText = "0";
        OutletsDetailText = message;
        Rooms.Clear();
        Outlets.Clear();
        Title = ActiveSite is { } s ? $"{s.Name} — Plano de planta" : "Plano de planta";
        Breadcrumb = ActiveSite is { } site ? $"Locales  ›  {site.Name}" : "Locales";
        OnPropertyChanged(nameof(ActiveFloor));
    }

    private async Task<SiteId?> FindSiteOfFloorAsync(FloorId floorId, CancellationToken ct)
    {
        // OPT-B1 (ORC-240): una consulta (plantas de la organización activa) en lugar de una por local.
        var floors = await _sites.GetAllFloorsAsync(ct);
        if (floors.FirstOrDefault(f => f.Id == floorId) is not { } floor)
        {
            return null;
        }

        return SiteOptions.Any(o => o.Id == floor.SiteId) ? floor.SiteId : null;
    }

    private CancellationToken Restart()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private static int IndexOf<T>(IList<T> list, Func<T, bool> predicate)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (predicate(list[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Área (fórmula del lazo) en m².</summary>
    private static double AreaM2(IReadOnlyList<PlanPoint> outline, double pxPerMeter)
    {
        if (outline.Count < 3 || pxPerMeter <= 0)
        {
            return 0;
        }

        var sum = 0d;
        for (int i = 0, j = outline.Count - 1; i < outline.Count; j = i++)
        {
            sum += (outline[j].X * outline[i].Y) - (outline[i].X * outline[j].Y);
        }

        return Math.Abs(sum) / 2 / (pxPerMeter * pxPerMeter);
    }

    private static bool Contains(IReadOnlyList<PlanPoint> polygon, PlanPoint p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }
}
