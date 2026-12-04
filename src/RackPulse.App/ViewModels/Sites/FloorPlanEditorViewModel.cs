using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;
using RackPulse.Core.Geometry;
using RackPulse.Core.Naming;
using RackPulse.Core.Sites;

namespace RackPulse.App.ViewModels.Sites;

/// <summary>Herramienta activa del editor de plano.</summary>
public enum FloorPlanEditorTool
{
    /// <summary>Seleccionar / mover / girar racks y seleccionar cables.</summary>
    Select,

    /// <summary>Trazar cable UTP (clic, mover, clic).</summary>
    Cable,
}

/// <summary>
/// Fila de la lista de salas del editor (P1 · ORC-212). La sala lógica <c>DEFAULT</c> va primero, marcada con su badge,
/// sin contorno y sin acciones destructivas.
/// </summary>
public sealed class RoomListItem
{
    /// <summary>Nombre visible de la sala DEFAULT.</summary>
    public const string DefaultDisplayName = "DEFAULT (Sin asignar)";

    private RoomListItem(RoomId? id, RoomDto? room, string name, string detail, RoomElementCount count, bool isDefault)
    {
        Id = id;
        Room = room;
        Name = name;
        Detail = detail;
        IsDefault = isDefault;
        CountsText = count.Total == 0
            ? "Vacía"
            : RoomOccupancy.Describe(count.Racks, count.Outlets);
    }

    /// <summary>Sala dibujada.</summary>
    /// <param name="room">Sala.</param>
    /// <param name="pxPerMeter">Escala.</param>
    /// <param name="count">Recuento.</param>
    /// <returns>Fila.</returns>
    public static RoomListItem ForRoom(RoomDto room, double pxPerMeter, RoomElementCount count)
    {
        ArgumentNullException.ThrowIfNull(room);
        var area = pxPerMeter > 0 ? RoomGeometryHelper.Area(room.Outline) / (pxPerMeter * pxPerMeter) : 0;
        var shape = room.ShapeKind == RoomShapeKind.Rectangle ? "Rectángulo" : $"Polígono · {room.Outline.Count} vértices";
        var detail = string.Create(CultureInfo.CurrentCulture, $"{shape} · {area:0.#} m²");
        if (!string.IsNullOrWhiteSpace(room.Category))
        {
            detail = room.Category + " · " + detail;
        }

        return new RoomListItem(room.Id, room, room.Name, detail, count, isDefault: false);
    }

    /// <summary>Sala lógica DEFAULT.</summary>
    /// <param name="id">Sala DEFAULT, o nula.</param>
    /// <param name="count">Recuento (incluidos los elementos sin sala).</param>
    /// <returns>Fila.</returns>
    public static RoomListItem ForDefault(RoomId? id, RoomElementCount count) =>
        new(id, null, DefaultDisplayName, "Sala lógica sin contorno · recoge lo que no cae en ninguna sala", count, isDefault: true);

    /// <summary>Sala, o nula si es DEFAULT sin identificador.</summary>
    public RoomId? Id { get; }

    /// <summary>Sala dibujada, o nula para DEFAULT.</summary>
    public RoomDto? Room { get; }

    public string Name { get; }

    public string Detail { get; }

    /// <summary>«2 racks y 3 rosetas».</summary>
    public string CountsText { get; }

    /// <summary>Es la sala lógica DEFAULT.</summary>
    public bool IsDefault { get; }

    /// <summary>Visibilidad del badge DEFAULT.</summary>
    public Microsoft.UI.Xaml.Visibility DefaultBadgeVisibility => IsDefault ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
}

/// <summary>Opción del selector de planta.</summary>
public sealed class FloorOption : ObservableObject
{
    private bool _isActive;

    public FloorOption(FloorDto floor, string siteName)
    {
        Floor = floor;
        SiteName = siteName;
        ShortName = string.Create(CultureInfo.InvariantCulture, $"P{floor.Level}");
        TabText = string.IsNullOrWhiteSpace(floor.Code) ? floor.Level.ToString(CultureInfo.InvariantCulture) : floor.Code!;
    }

    /// <summary>ORC-252: texto de la pestaña de planta (ID si existe; si no, el nivel).</summary>
    public string TabText { get; }

    /// <summary>ORC-252: es la planta activa (pastilla con el acento).</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public FloorDto Floor { get; }

    public string SiteName { get; }

    /// <summary>«P0», «P1»…</summary>
    public string ShortName { get; }

    /// <summary>Nombre completo de la planta.</summary>
    public string Name => Floor.Name;

    public override string ToString() => Floor.Name;
}

/// <summary>Fila de la lista de cables UTP del panel lateral.</summary>
public sealed class CableRunItem
{
    public CableRunItem(CableRunDto run, double pxPerMeter)
    {
        Run = run;
        var meters = OrthogonalCableRouter.MeasureLength(run.Vertices) / Math.Max(0.0001, pxPerMeter);
        var bends = Math.Max(0, run.Vertices.Count - 2);
        DetailText = string.Create(
            CultureInfo.CurrentCulture,
            $"{run.Category} · {meters:0.0} m · {bends} codo{(bends == 1 ? string.Empty : "s")} 90° · {CableRunTool.FormatOrder(run.FirstBend)}");
    }

    public CableRunDto Run { get; }

    public CableRunId Id => Run.Id;

    public string Label => Run.Label;

    /// <summary>«Cat6A · 16,4 m · 2 codos 90° · H→V».</summary>
    public string DetailText { get; }
}

/// <summary>Fila de rack o roseta disponible en la planta.</summary>
public sealed class PlanEquipmentItem
{
    public PlanEquipmentItem(string code, string kindText, string detail, RackId? rackId = null, OutletId? outletId = null)
    {
        Code = code;
        KindText = kindText;
        Detail = detail;
        RackId = rackId;
        OutletId = outletId;
    }

    public string Code { get; }

    public string KindText { get; }

    public string Detail { get; }

    public RackId? RackId { get; }

    public OutletId? OutletId { get; }

    public bool IsRack => RackId is not null;
}

/// <summary>
/// Editor del plano de planta (D32 / L32): racks movibles, trazado UTP ortogonal «clic, mover, clic»,
/// lista de cables y equipos. Nunca llama a servicios durante el movimiento del puntero.
/// </summary>
public sealed partial class FloorPlanEditorViewModel : ObservableObject
{
    /// <summary>Reglas activas que muestra el indicador de estado.</summary>
    public const string RulesText = "Ortogonal 90° · Clic-mover-clic · Separación 1 px · Auto H→V/V→H";

    private readonly ISiteQueryService _sites;
    private readonly IFloorPlanEditService _edit;

    // ORC-198 / M3-05: mover o girar un rack en el plano pasa por ISiteCommandService (valida, registra la actividad e
    // invalida el grafo de trazabilidad). Sin él (mock de la Fase 1) se usa IFloorPlanEditService.MoveRackAsync.
    private readonly ISiteCommandService? _siteCommands;
    private int _loadVersion;

    private FloorPlanDto? _plan;
    private FloorOption? _selectedFloor;
    private FloorPlanEditorTool _tool = FloorPlanEditorTool.Cable;
    private CableRunItem? _selectedCable;
    private string _siteName = string.Empty;
    private string _statusText = "Listo";
    private string _liveText = string.Empty;
    private string? _errorText;
    private bool _isLoading;
    private bool _isRouting;

    // P3 · ORC-224: paleta de dispositivos. Las altas pasan por los comandos reales (PermissionGate + ActivityRecorder) y
    // los nombres por el esquema configurable. Sin comandos (datos simulados) la paleta queda en solo lectura.
    private readonly IInfrastructureCommandService? _infra;
    private readonly INamingSchemeService? _naming;
    private readonly IRackLayoutEditService? _rackLayout;

    public FloorPlanEditorViewModel(
        ISiteQueryService sites,
        IFloorPlanEditService edit,
        ISiteCommandService? siteCommands = null,
        IInfrastructureCommandService? infra = null,
        INamingSchemeService? naming = null,
        IRackLayoutEditService? rackLayout = null)
    {
        _sites = sites;
        _edit = edit;
        _siteCommands = siteCommands;
        _infra = infra;
        _naming = naming;
        _rackLayout = rackLayout;
    }

    /// <summary>Indica si se pueden colocar dispositivos desde la paleta (requiere los comandos de infraestructura).</summary>
    public bool CanPlaceDevices => _infra is not null;

    /// <summary>Reglas activas (enlazable con x:Bind).</summary>
    public string Rules => RulesText;

    /// <summary>Servicio de edición (lo usa <see cref="CableRunTool"/> para guardar cables).</summary>
    public IFloorPlanEditService EditService => _edit;

    /// <summary>Plantas del local.</summary>
    public ObservableCollection<FloorOption> Floors { get; } = new();

    /// <summary>Cables UTP trazados en la planta.</summary>
    public ObservableCollection<CableRunItem> Cables { get; } = new();

    /// <summary>Racks y rosetas disponibles como extremos.</summary>
    public ObservableCollection<PlanEquipmentItem> Equipment { get; } = new();

    /// <summary>Salas de la planta, con la sala DEFAULT primero (P1 · ORC-212).</summary>
    public ObservableCollection<RoomListItem> RoomItems { get; } = new();

    /// <summary>Ocupación y elementos desfasados del plano actual, o nula.</summary>
    public RoomOccupancy? Occupancy { get; private set; }

    /// <summary>Indica si hay servicio de comandos (no con datos simulados): dibujar y editar salas lo requiere.</summary>
    public bool CanEditRooms => _siteCommands is not null;

    /// <summary>Tras guardar geometría de salas, reasignar automáticamente los elementos desfasados (se recuerda en la sesión).</summary>
    public bool AutoReassign
    {
        get => s_autoReassign;
        set
        {
            if (s_autoReassign != value)
            {
                s_autoReassign = value;
                OnPropertyChanged();
            }
        }
    }

    private static bool s_autoReassign = true;

    /// <summary>Plano cargado, o nulo.</summary>
    public FloorPlanDto? Plan
    {
        get => _plan;
        private set
        {
            if (SetProperty(ref _plan, value))
            {
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(FloorText));
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    public FloorOption? SelectedFloor
    {
        get => _selectedFloor;
        private set
        {
            var previous = _selectedFloor;
            if (SetProperty(ref _selectedFloor, value))
            {
                if (previous is not null)
                {
                    previous.IsActive = false;
                }

                if (value is not null)
                {
                    value.IsActive = true;
                }
            }
        }
    }

    /// <summary>Herramienta activa.</summary>
    public FloorPlanEditorTool Tool
    {
        get => _tool;
        set
        {
            if (SetProperty(ref _tool, value))
            {
                OnPropertyChanged(nameof(IsSelectTool));
                OnPropertyChanged(nameof(IsCableTool));
                OnPropertyChanged(nameof(ModeText));
            }
        }
    }

    public bool IsSelectTool => _tool == FloorPlanEditorTool.Select;

    public bool IsCableTool => _tool == FloorPlanEditorTool.Cable;

    /// <summary>Cable seleccionado en la lista o en el plano.</summary>
    public CableRunItem? SelectedCable
    {
        get => _selectedCable;
        set
        {
            if (SetProperty(ref _selectedCable, value))
            {
                OnPropertyChanged(nameof(HasSelectedCable));
            }
        }
    }

    public bool HasSelectedCable => _selectedCable is not null;

    public string SiteName
    {
        get => _siteName;
        private set
        {
            if (SetProperty(ref _siteName, value))
            {
                OnPropertyChanged(nameof(TitleText));
            }
        }
    }

    /// <summary>«Sede Central (HQ) — Trazado UTP».</summary>
    public string TitleText => string.IsNullOrEmpty(_siteName) ? "Trazado UTP" : $"{_siteName} — Trazado UTP";

    public string FloorText => _plan?.FloorName ?? string.Empty;

    /// <summary>Texto del modo activo para el indicador de estado.</summary>
    public string ModeText => IsCableTool
        ? "Modo clic-mover-clic (sin mantener pulsado)"
        : "Seleccionar · clic en un rack seleccionado para moverlo · R gira 90°";

    /// <summary>Estado del trazado (esperando origen, trazando, guardado…).</summary>
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>HUD de la trayectoria viva (orientación y distancia).</summary>
    public string LiveText
    {
        get => _liveText;
        set => SetProperty(ref _liveText, value);
    }

    public bool IsRouting
    {
        get => _isRouting;
        set => SetProperty(ref _isRouting, value);
    }

    /// <summary>ORC-253: local solicitado por navegación (<see cref="SiteId"/>), o nulo si se abrió por planta/rack.</summary>
    public SiteId? RequestedSiteId { get; private set; }

    /// <summary>ORC-253: local en contexto para «+ Planta»: el de la planta activa o, sin ella, el solicitado.</summary>
    public SiteId? ContextSiteId => SelectedFloor?.Floor.SiteId ?? RequestedSiteId;

    /// <summary>ORC-253: el local solicitado no tiene plantas (estado vacío específico).</summary>
    public bool IsSiteEmpty
    {
        get => _isSiteEmpty;
        private set => SetProperty(ref _isSiteEmpty, value);
    }

    private bool _isSiteEmpty;

    public string? ErrorText
    {
        get => _errorText;
        set
        {
            if (SetProperty(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    private int _savingCount;
    private bool _lastSaveFailed;

    /// <summary>ORC-252: hay un guardado en curso («Saving…»).</summary>
    public bool IsSaving => _savingCount > 0;

    /// <summary>ORC-252: el último guardado falló.</summary>
    public bool LastSaveFailed
    {
        get => _lastSaveFailed;
        private set => SetProperty(ref _lastSaveFailed, value);
    }

    /// <summary>ORC-252: marca el inicio de un guardado (insignia «Saving…»).</summary>
    public void BeginSaving()
    {
        _savingCount++;
        OnPropertyChanged(nameof(IsSaving));
    }

    /// <summary>ORC-252: marca el fin de un guardado (insignia «Saved»).</summary>
    /// <param name="succeeded">Si el guardado fue bien.</param>
    public void EndSaving(bool succeeded = true)
    {
        _savingCount = Math.Max(0, _savingCount - 1);
        LastSaveFailed = !succeeded;
        OnPropertyChanged(nameof(IsSaving));
    }

    /// <summary>ORC-252: guarda ID, nombre, nivel, notas y responsable de la planta activa.</summary>
    public async Task<CommandResult<FloorDto>?> SaveFloorSettingsAsync(FloorSettingsDraft draft, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands || _plan is not { } plan)
        {
            return null;
        }

        BeginSaving();
        var ok = false;
        try
        {
            var result = await commands.UpdateFloorSettingsAsync(plan.FloorId, draft, ct).ConfigureAwait(true);
            ok = result.Succeeded;
            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.SaveFloorSettingsAsync: {ex}");
            return null;
        }
        finally
        {
            EndSaving(ok);
        }
    }

    /// <summary>ORC-252: guarda opacidad (0..1) y contraste (0..2) del plano activo (sin historial).</summary>
    public async Task<bool> SaveAppearanceAsync(double? opacity, double? contrast, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands || _plan is not { } plan)
        {
            return false;
        }

        BeginSaving();
        var ok = false;
        try
        {
            var result = await commands.SetFloorPlanAppearanceAsync(plan.FloorId, opacity, contrast, ct).ConfigureAwait(true);
            ok = result.Succeeded;
            if (!ok)
            {
                ErrorText = result.ErrorMessage ?? "No se pudo guardar la apariencia del plano.";
            }

            return ok;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.SaveAppearanceAsync: {ex}");
            return false;
        }
        finally
        {
            EndSaving(ok);
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>«9 cables UTP ortogonales (0 diagonales) · 2 racks · 18 rosetas».</summary>
    public string SummaryText
    {
        get
        {
            if (_plan is null)
            {
                return string.Empty;
            }

            var diagonals = _plan.CableRuns.Count(r => !OrthogonalCableRouter.IsOrthogonal(r.Vertices));
            return string.Create(
                CultureInfo.CurrentCulture,
                $"{Cables.Count} cables UTP ortogonales ({diagonals} diagonales) · {_plan.Racks.Count} racks · {_plan.Outlets.Count} rosetas");
        }
    }

    /// <summary>Carga la planta indicada por el parámetro de navegación.</summary>
    public async Task LoadAsync(object? parameter, CancellationToken ct = default)
    {
        var version = ++_loadVersion;
        IsLoading = true;
        ErrorText = null;
        try
        {
            // ORC-253: un SiteId abre la primera planta (por nivel) de ese local y se recuerda como contexto.
            RequestedSiteId = parameter as SiteId?;
            var located = await PlanLocator.ResolveAsync(_sites, parameter, ct).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            if (located is not { } found)
            {
                if (RequestedSiteId is { } emptySiteId)
                {
                    // El local pedido no tiene plantas: estado vacío propio, sin saltar a otro local.
                    var site = (await _sites.GetSitesAsync(ct).ConfigureAwait(true)).FirstOrDefault(s => s.Id == emptySiteId);
                    SiteName = site?.Name ?? string.Empty;
                    ObservableCollectionSync.Sync(Floors, new List<FloorOption>());
                    SelectedFloor = null;
                    Plan = null;
                    IsSiteEmpty = true;
                    return;
                }

                ErrorText = "No hay plantas disponibles.";
                return;
            }

            IsSiteEmpty = false;
            SiteName = found.Site.Name;

            // OPT-B1 (ORC-240): reutiliza las opciones idénticas (misma planta y local) y sincroniza en sitio en lugar de
            // Clear/Add: el selector conserva sus contenedores y la opción seleccionada si no cambió.
            var desired = new List<FloorOption>(found.SiteFloors.Count);
            FloorOption? selected = null;
            foreach (var floor in found.SiteFloors.OrderBy(f => f.Level))
            {
                var option = Floors.FirstOrDefault(o => o.Floor == floor && o.SiteName == found.Site.Name)
                    ?? new FloorOption(floor, found.Site.Name);
                desired.Add(option);
                if (floor.Id == found.Floor.Id)
                {
                    selected = option;
                }
            }

            ObservableCollectionSync.Sync(Floors, desired);
            SelectedFloor = selected;
            await LoadPlanAsync(found.Floor.Id, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Página abandonada.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.LoadAsync: {ex}");
            ErrorText = "No se pudo cargar el plano.";
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>Cambia de planta desde el selector.</summary>
    public async Task SelectFloorAsync(FloorOption? option, CancellationToken ct = default)
    {
        if (option is null || option == _selectedFloor)
        {
            return;
        }

        SelectedFloor = option;
        try
        {
            await LoadPlanAsync(option.Floor.Id, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.SelectFloorAsync: {ex}");
            ErrorText = "No se pudo cargar la planta.";
        }
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Indica si <paramref name="floorId"/> es la planta cargada y seleccionada (y sigue en el selector),
    /// de modo que basta con <see cref="ReloadCurrentFloorPlanAsync"/> para refrescarla.
    /// </summary>
    /// <param name="floorId">Planta a recargar.</param>
    /// <returns>Verdadero si la recarga incremental es válida.</returns>
    public bool CanReloadIncrementally(FloorId floorId) =>
        !_isLoading
        && _plan is { } plan
        && plan.FloorId == floorId
        && _selectedFloor is { } selected
        && selected.Floor.Id == floorId
        && Floors.Contains(selected);

    /// <summary>
    /// OPT-B1 (ORC-240) · Recarga incremental tras editar la planta actual (geometría, giro, duplicado, redimensionado,
    /// deshacer/rehacer…): solo <c>GetFloorPlanAsync</c> de la planta activa, sin <see cref="PlanLocator"/> ni reconstruir el
    /// selector de plantas. Devuelve falso (sin hacer nada) si no procede; el llamador usa entonces la recarga completa.
    /// </summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se recargó (o se intentó) por la vía incremental.</returns>
    public async Task<bool> ReloadCurrentFloorPlanAsync(CancellationToken ct = default)
    {
        if (_plan is not { } plan || !CanReloadIncrementally(plan.FloorId))
        {
            return false;
        }

        var version = ++_loadVersion;
        ErrorText = null;
        try
        {
            await LoadPlanAsync(plan.FloorId, ct, version).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Sustituida por otra carga o página abandonada.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.ReloadCurrentFloorPlanAsync: {ex}");
            ErrorText = "No se pudo cargar el plano.";
        }

        return true;
    }

    /// <summary>Vuelve a leer el plano actual (tras mover un rack).</summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        if (_plan is not null)
        {
            await LoadPlanAsync(_plan.FloorId, ct).ConfigureAwait(true);
        }
    }

    /// <summary>Registra un cable recién trazado (ya guardado por <see cref="CableRunTool"/>).</summary>
    public void OnCableAdded(CableRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var item = new CableRunItem(run, _plan?.PxPerMeter ?? 1);
        Cables.Add(item);
        SelectedCable = item;
        ErrorText = null;
        StatusText = $"Cable {run.Label} guardado";
        OnPropertyChanged(nameof(SummaryText));
    }

    /// <summary>Borra un cable en el servicio y en la lista.</summary>
    public async Task<bool> DeleteCableAsync(CableRunId id, CancellationToken ct = default)
    {
        if (_plan is null)
        {
            return false;
        }

        try
        {
            await _edit.RemoveCableRunAsync(_plan.FloorId, id, ct).ConfigureAwait(true);
            var item = Cables.FirstOrDefault(c => c.Id == id);
            if (item is not null)
            {
                Cables.Remove(item);
            }

            if (_selectedCable?.Id == id)
            {
                SelectedCable = null;
            }

            StatusText = "Cable eliminado";
            OnPropertyChanged(nameof(SummaryText));
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.DeleteCableAsync: {ex}");
            ErrorText = "No se pudo eliminar el cable.";
            return false;
        }
    }

    /// <summary>Guarda la nueva posición o giro de un rack.</summary>
    public async Task<bool> MoveRackAsync(RackId rackId, PlanPoint position, double rotationDeg, CancellationToken ct = default)
    {
        if (_plan is null)
        {
            return false;
        }

        try
        {
            var placement = _plan.Racks.FirstOrDefault(r => r.RackId == rackId);
            if (_siteCommands is { } commands && placement is not null)
            {
                var updated = placement with { Position = position, RotationDeg = rotationDeg };
                var result = await commands.PlaceRackAsync(_plan.FloorId, updated, ct).ConfigureAwait(true);
                if (result.Failed)
                {
                    ErrorText = result.ErrorMessage ?? "No se pudo mover el rack.";
                    return false;
                }

                _plan = _plan with { Racks = _plan.Racks.Select(r => r.RackId == rackId ? updated : r).ToArray() };
            }
            else
            {
                await _edit.MoveRackAsync(_plan.FloorId, rackId, position, rotationDeg, ct).ConfigureAwait(true);
            }

            StatusText = string.Create(CultureInfo.CurrentCulture, $"Rack movido a ({position.X:0}, {position.Y:0}) · {rotationDeg:0}°");
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.MoveRackAsync: {ex}");
            ErrorText = "No se pudo mover el rack.";
            return false;
        }
    }

    /// <summary>ORC-251: retira un rack del plano (el rack sigue existiendo). Permiso y Actividad los aplica el comando.</summary>
    public Task<bool> RemoveRackFromPlanAsync(RackId rackId, CancellationToken ct = default) =>
        RunPinCommandAsync(c => c.RemoveRackFromPlanAsync(rackId, ct), "No se pudo quitar el rack del plano.", "Rack quitado del plano");

    /// <summary>ORC-251: retira una roseta / endpoint del plano (sigue existiendo, con sus enlaces y trazabilidad).</summary>
    public Task<bool> RemoveOutletFromPlanAsync(OutletId outletId, CancellationToken ct = default) =>
        RunPinCommandAsync(c => c.RemoveOutletFromPlanAsync(outletId, ct), "No se pudo quitar la roseta del plano.", "Roseta quitada del plano");

    /// <summary>ORC-251: elimina definitivamente el rack (no es deshacible: vacía el historial).</summary>
    public async Task<bool> DeleteRackPermanentlyAsync(RackId rackId, CancellationToken ct = default)
    {
        if (_infra is null)
        {
            ErrorText = "No se pudo eliminar el rack.";
            return false;
        }

        return await RunPermanentDeleteAsync(() => _infra.DeleteRackAsync(rackId, false, ct), "No se pudo eliminar el rack.", "Rack eliminado").ConfigureAwait(true);
    }

    /// <summary>ORC-251: elimina definitivamente la roseta (no es deshacible: vacía el historial).</summary>
    public async Task<bool> DeleteOutletPermanentlyAsync(OutletId outletId, CancellationToken ct = default)
    {
        if (_infra is null)
        {
            ErrorText = "No se pudo eliminar la roseta.";
            return false;
        }

        return await RunPermanentDeleteAsync(() => _infra.DeleteOutletAsync(outletId, ct), "No se pudo eliminar la roseta.", "Roseta eliminada").ConfigureAwait(true);
    }

    private async Task<bool> RunPinCommandAsync(Func<ISiteCommandService, Task<CommandResult>> call, string failure, string success)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = failure;
            return false;
        }

        try
        {
            var result = await call(commands).ConfigureAwait(true);
            if (result.Failed)
            {
                ErrorText = result.ErrorMessage ?? failure;
                return false;
            }

            StatusText = success;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.RunPinCommandAsync: {ex}");
            ErrorText = failure;
            return false;
        }
    }

    private async Task<bool> RunPermanentDeleteAsync(Func<Task<CommandResult>> call, string failure, string success)
    {
        try
        {
            var result = await call().ConfigureAwait(true);
            if (result.Failed)
            {
                ErrorText = result.ErrorMessage ?? failure;
                return false;
            }

            ClearHistory(); // el borrado definitivo no se rastrea: las entradas previas quedarían obsoletas.
            StatusText = success;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.RunPermanentDeleteAsync: {ex}");
            ErrorText = failure;
            return false;
        }
    }

    /// <summary>Selecciona en la lista el cable indicado (desde el plano).</summary>
    public void SelectCable(CableRunId? id) =>
        SelectedCable = id is CableRunId runId ? Cables.FirstOrDefault(c => c.Id == runId) : null;

    // ===================== P1 · ORC-212: geometría de salas y reasignación =====================

    /// <summary>Guarda el nuevo contorno de una sala (sin reasignar: la página decide según «Auto-reasignar»).</summary>
    /// <param name="roomId">Sala.</param>
    /// <param name="outline">Contorno.</param>
    /// <param name="allowOverlap">Guardar aunque solape (falso: el solape es error <c>RoomOverlap</c>).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult<RoomGeometryResultDto>> SaveRoomGeometryAsync(RoomId roomId, IReadOnlyList<PlanPoint> outline, bool allowOverlap, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (_siteCommands is not { } commands)
        {
            return CommandResult<RoomGeometryResultDto>.Fail(CommandErrorCode.InvalidInput, "Editar salas requiere la base de datos (no está disponible con datos simulados).");
        }

        var draft = RoomGeometryHelper.ShapeOf(outline) == RoomShapeKind.Rectangle
            ? new RoomGeometryDraft(RoomShapeKind.Rectangle, Rectangle: RoomGeometryHelper.ComputeBoundingBox(outline), RejectOverlaps: !allowOverlap, ReassignElements: false)
            : new RoomGeometryDraft(RoomShapeKind.Polygon, Polygon: outline, RejectOverlaps: !allowOverlap, ReassignElements: false);
        return await commands.UpdateRoomGeometryAsync(roomId, draft, ct).ConfigureAwait(true);
    }

    /// <summary>ORC-234 · Gira una o varias salas de la planta actual (con sus racks, rosetas y cables) sin reasignar.</summary>
    /// <param name="roomIds">Salas a girar (la DEFAULT se ignora en el backend).</param>
    /// <param name="angleDeg">Ángulo en grados (positivo = horario en pantalla).</param>
    /// <param name="pivot">Pivote; nulo = centroide común de la selección.</param>
    /// <param name="allowOverlap">Guardar aunque solape (falso: el solape es error <c>RoomOverlap</c>).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult<RoomRotationResultDto>> RotateRoomsAsync(
        IReadOnlyList<RoomId> roomIds,
        double angleDeg,
        PlanPoint? pivot,
        bool allowOverlap,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        if (_plan is null)
        {
            return CommandResult<RoomRotationResultDto>.Fail(CommandErrorCode.NotFound, "No hay planta cargada.");
        }

        if (_siteCommands is not { } commands)
        {
            return CommandResult<RoomRotationResultDto>.Fail(CommandErrorCode.InvalidInput, "Girar salas requiere la base de datos SQLite activa.");
        }

        var draft = new RoomRotationDraft(roomIds, angleDeg, pivot, RejectOverlaps: !allowOverlap, ReassignElements: false);
        return await commands.RotateRoomsAsync(_plan.FloorId, draft, ct).ConfigureAwait(true);
    }

    // ===================== ORC-237: duplicar / pegar y redimensionar salas =====================

    /// <summary>ORC-267 · Fusiona salas en una sola con <see cref="ISiteCommandService.MergeRoomsAsync"/> (atómico; la DEFAULT nunca se fusiona).</summary>
    /// <param name="draft">Petición de fusión.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult<RoomMergeResultDto>> MergeRoomsAsync(RoomMergeDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (_plan is null)
        {
            return CommandResult<RoomMergeResultDto>.Fail(CommandErrorCode.NotFound, "No hay planta cargada.");
        }

        if (_siteCommands is not { } commands)
        {
            return CommandResult<RoomMergeResultDto>.Fail(CommandErrorCode.InvalidInput, "Fusionar salas requiere la base de datos SQLite activa.");
        }

        return await commands.MergeRoomsAsync(_plan.FloorId, draft, ct).ConfigureAwait(true);
    }

    /// <summary>ORC-237 · Portapapeles interno de salas (en memoria, por sesión del editor); nunca contiene la DEFAULT.</summary>
    public RoomClipboard? Clipboard { get; private set; }

    /// <summary>ORC-237 · Copia al portapapeles las salas indicadas (excluye la DEFAULT y las salas sin contorno).</summary>
    /// <param name="rooms">Salas seleccionadas.</param>
    /// <returns>Número de salas copiadas (0 deja el portapapeles como estaba).</returns>
    public int CopyRoomsToClipboard(IEnumerable<RoomDto> rooms)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        if (_plan is null)
        {
            return 0;
        }

        var copies = rooms
            .Where(r => r is { IsDefault: false } && r.Outline is { Count: >= 3 } && !RoomCloneNaming.IsReserved(r.Name))
            .Select(r => new RoomClipboardEntry(r.Id, r.Name, r.Category, r.ShapeKind, r.Outline.ToArray(), r.ResponsiblePerson))
            .ToArray();
        if (copies.Length == 0)
        {
            return 0;
        }

        Clipboard = new RoomClipboard(_plan.FloorId, copies);
        return copies.Length;
    }

    /// <summary>
    /// ORC-237 · Crea copias de salas en la planta actual (duplicar / pegar) con <see cref="ISiteCommandService.CloneRoomsAsync"/>
    /// (atómico, con permiso <c>EditRacks</c> y registro de actividad en el backend).
    /// </summary>
    /// <param name="draft">Copias ya colocadas (<c>RoomClonePlanner.PlaceCopies</c>).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult<RoomCloneResultDto>> CloneRoomsAsync(RoomCloneDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (_plan is null)
        {
            return CommandResult<RoomCloneResultDto>.Fail(CommandErrorCode.NotFound, "No hay planta cargada.");
        }

        if (_siteCommands is not { } commands)
        {
            return CommandResult<RoomCloneResultDto>.Fail(CommandErrorCode.InvalidInput, "Duplicar salas requiere la base de datos SQLite activa.");
        }

        return await commands.CloneRoomsAsync(_plan.FloorId, draft, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// ORC-237 · Guarda el contorno de una sala redimensionada como polígono y reasigna sus elementos en la misma operación
    /// (<c>UpdateRoomGeometryAsync</c>, atómico con permiso y actividad).
    /// </summary>
    /// <param name="roomId">Sala.</param>
    /// <param name="outline">Nuevo contorno.</param>
    /// <param name="allowOverlap">Guardar aunque solape (falso: el solape es error <c>RoomOverlap</c>).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult<RoomGeometryResultDto>> ResizeRoomAsync(RoomId roomId, IReadOnlyList<PlanPoint> outline, bool allowOverlap, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (_siteCommands is not { } commands)
        {
            return CommandResult<RoomGeometryResultDto>.Fail(CommandErrorCode.InvalidInput, "Editar salas requiere la base de datos (no está disponible con datos simulados).");
        }

        var draft = new RoomGeometryDraft(RoomShapeKind.Polygon, Polygon: outline, RejectOverlaps: !allowOverlap, ReassignElements: true);
        return await commands.UpdateRoomGeometryAsync(roomId, draft, ct).ConfigureAwait(true);
    }

    /// <summary>Reasigna racks y rosetas de la planta actual a su sala por geometría (o a DEFAULT).</summary>
    /// <param name="mode">Todos o solo los desfasados.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult<RoomReassignmentDto>> ReassignAsync(RoomReassignMode mode, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands || _plan is null)
        {
            return CommandResult<RoomReassignmentDto>.Fail(CommandErrorCode.InvalidInput, "Reasignar elementos requiere la base de datos (no está disponible con datos simulados).");
        }

        return await commands.ReassignRoomElementsAsync(_plan.FloorId, mode, ct).ConfigureAwait(true);
    }

    /// <summary>Borra una sala dibujada (la DEFAULT está protegida en el backend).</summary>
    /// <param name="roomId">Sala.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado del comando.</returns>
    public async Task<CommandResult> DeleteRoomAsync(RoomId roomId, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            return CommandResult.Fail(CommandErrorCode.InvalidInput, "Borrar salas requiere la base de datos (no está disponible con datos simulados).");
        }

        return await commands.DeleteRoomAsync(roomId, ct).ConfigureAwait(true);
    }

    // ===================== P3 · ORC-224: paleta de dispositivos =====================

    /// <summary>
    /// Coloca un elemento de la paleta en un punto del plano (coordenadas de mundo): rack en el plano, toma de red, equipo
    /// final (toma nueva + equipo conectado) o equipo de rack (montado en el rack que hay bajo el punto). El nombre sale de
    /// <see cref="INamingSchemeService"/>; permisos y Actividad los aplican los comandos.
    /// </summary>
    /// <param name="item">Elemento de la paleta.</param>
    /// <param name="position">Punto del plano.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado con el mensaje de éxito («Switch SW-CPD-03 montado en RACK-CPD (U40)»).</returns>
    public async Task<CommandResult<string>> PlacePaletteItemAsync(DevicePaletteItem item, PlanPoint position, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_plan is not { } plan)
        {
            return CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "No hay ninguna planta cargada.");
        }

        if (_infra is not { } infra)
        {
            return CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "Colocar dispositivos requiere la base de datos (no está disponible con datos simulados).");
        }

        // ORC-233: lienzo infinito; cualquier coordenada finita (negativa o fuera del plano nominal) es válida.
        if (!PlanCoordinates.IsValid(position))
        {
            return CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "Posición no válida.");
        }

        try
        {
            var room = RoomAt(plan, position);
            var location = room is null ? plan.FloorName : $"{plan.FloorName} · {room.Name}";
            var result = await DispatchPlacementAsync(infra, plan, item, position, room, location, ct).ConfigureAwait(true);
            if (result.Succeeded)
            {
                await ReloadAsync(ct).ConfigureAwait(true);
                ErrorText = null;
                StatusText = result.Value ?? "Elemento colocado";
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.PlacePaletteItemAsync: {ex}");
            return CommandResult<string>.Fail(CommandErrorCode.Unexpected, $"No se pudo colocar {item.DisplayName}.");
        }
    }

    /// <summary>OPT-A1 · Despacha la colocación según el tipo de elemento de la paleta (sin recarga ni feedback).</summary>
    private Task<CommandResult<string>> DispatchPlacementAsync(
        IInfrastructureCommandService infra, FloorPlanDto plan, DevicePaletteItem item, PlanPoint position, RoomDto? room, string location, CancellationToken ct) =>
        item.Placement switch
        {
            DevicePalettePlacement.Rack => PlaceRackAsync(infra, plan, item, position, room, location, ct),
            DevicePalettePlacement.Outlet => PlaceOutletAsync(infra, plan, position, room, location, ct),
            DevicePalettePlacement.Endpoint => PlaceEndpointAsync(infra, plan, item, position, room, location, ct),
            DevicePalettePlacement.RackDevice => MountOnRackAsync(infra, item, position, ct),
            _ => Task.FromResult(CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "Elemento de paleta no soportado.")),
        };

    /// <summary>Crea un rack con nombre sugerido y lo coloca en el plano (la sala se asigna por geometría).</summary>
    private async Task<CommandResult<string>> PlaceRackAsync(
        IInfrastructureCommandService infra, FloorPlanDto plan, DevicePaletteItem item, PlanPoint position, RoomDto? room, string location, CancellationToken ct)
    {
        var name = await SuggestNameAsync(item.NamingCategory, room?.Id, plan.Racks.Select(r => r.RackName), ct).ConfigureAwait(true);
        var created = await infra.CreateRackAsync(new CreateRackCommand(name, location, item.HeightU, plan.FloorId, position), ct).ConfigureAwait(true);
        if (created.Failed || created.Value is null)
        {
            return CommandResult<string>.FromFailure(created);
        }

        // La sala del rack se asigna por geometría al colocarlo (PlaceRackAsync usa RoomAssignment).
        if (_siteCommands is { } commands)
        {
            var placed = await commands.PlaceRackAsync(plan.FloorId, new RackPlacementDto(created.Value.Id, created.Value.Name, position, 0), ct).ConfigureAwait(true);
            if (placed.Failed)
            {
                Debug.WriteLine($"FloorPlanEditorViewModel: rack creado sin asignar sala: {placed.ErrorMessage}");
            }
        }

        return CommandResult.Ok($"Rack {created.Value.Name} colocado en {location}");
    }

    /// <summary>Crea una toma (roseta) en el punto indicado.</summary>
    private async Task<CommandResult<string>> PlaceOutletAsync(
        IInfrastructureCommandService infra, FloorPlanDto plan, PlanPoint position, RoomDto? room, string location, CancellationToken ct)
    {
        var outlet = await CreateOutletAtAsync(infra, plan, position, room, location, ct).ConfigureAwait(true);
        if (outlet.Failed || outlet.Value is null)
        {
            return CommandResult<string>.FromFailure(outlet);
        }

        return CommandResult.Ok($"Toma {outlet.Value.Code} creada en {location}");
    }

    /// <summary>Crea una toma y el equipo final conectado a ella; si falla el equipo, la toma se conserva.</summary>
    private async Task<CommandResult<string>> PlaceEndpointAsync(
        IInfrastructureCommandService infra, FloorPlanDto plan, DevicePaletteItem item, PlanPoint position, RoomDto? room, string location, CancellationToken ct)
    {
        var outlet = await CreateOutletAtAsync(infra, plan, position, room, location, ct).ConfigureAwait(true);
        if (outlet.Failed || outlet.Value is null)
        {
            return CommandResult<string>.FromFailure(outlet);
        }

        var name = await SuggestNameAsync(item.NamingCategory, room?.Id, Array.Empty<string>(), ct).ConfigureAwait(true);
        var endpoint = await infra.CreateEndpointAsync(
            new EndpointDraft(name, item.EndpointKind ?? EndpointKind.Other, AssignedTo: room?.Name),
            outlet.Value.Id,
            ct).ConfigureAwait(true);
        if (endpoint.Failed)
        {
            // La toma queda creada: es un punto de red válido aunque el equipo no se haya podido dar de alta.
            await ReloadAsync(ct).ConfigureAwait(true);
            return CommandResult<string>.Fail(
                CommandErrorCode.Unexpected,
                $"Toma {outlet.Value.Code} creada, pero no el equipo {item.DisplayName}: {endpoint.ErrorMessage}");
        }

        return CommandResult.Ok($"{item.DisplayName} {endpoint.Value?.Name ?? name} conectado a la toma {outlet.Value.Code}");
    }

    /// <summary>Rack del plano bajo un punto (con margen de 6 px), o nulo.</summary>
    /// <param name="position">Punto del plano.</param>
    /// <returns>Rack, o nulo.</returns>
    public RackPlacementDto? RackAt(PlanPoint position)
    {
        if (_plan is null)
        {
            return null;
        }

        const double inflate = 6;
        return _plan.Racks.LastOrDefault(r =>
        {
            var swap = Math.Abs(Math.IEEERemainder(r.RotationDeg, 180)) > 45;
            var w = swap ? r.DepthPx : r.WidthPx;
            var h = swap ? r.WidthPx : r.DepthPx;
            return Math.Abs(position.X - r.Position.X) <= (w / 2) + inflate && Math.Abs(position.Y - r.Position.Y) <= (h / 2) + inflate;
        });
    }

    private async Task<CommandResult<string>> MountOnRackAsync(IInfrastructureCommandService infra, DevicePaletteItem item, PlanPoint position, CancellationToken ct)
    {
        if (RackAt(position) is not { } rack)
        {
            return CommandResult<string>.Fail(
                CommandErrorCode.InvalidInput,
                $"Suelta «{item.DisplayName}» sobre un rack del plano (o coloca antes un Rack desde la paleta).");
        }

        var height = Math.Max(1, item.HeightU);
        var positionU = await FirstFreeUAsync(rack.RackId, height, ct).ConfigureAwait(true);
        if (positionU is not { } u)
        {
            return CommandResult<string>.Fail(CommandErrorCode.Conflict, $"No quedan {height}U libres contiguas en {rack.RackName}.");
        }

        // Nombre nulo: el comando lo genera con el esquema de nombres (contador único dentro del rack).
        var created = await infra.CreateDeviceAsync(
            new CreateDeviceCommand(rack.RackId, item.DeviceKind ?? DeviceKind.Accessory, u, height),
            ct).ConfigureAwait(true);
        if (created.Failed || created.Value is null)
        {
            return CommandResult<string>.FromFailure(created);
        }

        return CommandResult.Ok($"{item.DisplayName} {created.Value.Name} montado en {rack.RackName} (U{u})");
    }

    /// <summary>Primera posición libre empezando por arriba (U más alta) con <paramref name="heightU"/> unidades contiguas.</summary>
    private async Task<int?> FirstFreeUAsync(RackId rackId, int heightU, CancellationToken ct)
    {
        if (_rackLayout is null)
        {
            return 1;
        }

        var face = await _rackLayout.GetRackFaceAsync(rackId, RackFace.Front, ct).ConfigureAwait(true);
        if (face is null)
        {
            return null;
        }

        return RackUnitSlots.FirstFreeFromTop(face.HeightU, face.Devices.Select(d => (d.PositionU, d.HeightU)), heightU);
    }

    private async Task<CommandResult<WallOutletDto>> CreateOutletAtAsync(
        IInfrastructureCommandService infra, FloorPlanDto plan, PlanPoint position, RoomDto? room, string location, CancellationToken ct)
    {
        var code = await SuggestNameAsync(NamingCategory.Outlet, room?.Id, plan.Outlets.Select(o => o.Code), ct).ConfigureAwait(true);
        // Sin RoomId: el comando asigna la sala por geometría (o DEFAULT) a partir de la posición.
        return await infra.CreateOutletAsync(new OutletDraft(code, location, FloorId: plan.FloorId, PlanPosition: position), ct).ConfigureAwait(true);
    }

    /// <summary>Nombre sugerido por el esquema; sin servicio, la regla por defecto frente a los nombres conocidos del plano.</summary>
    private async Task<string> SuggestNameAsync(string category, RoomId? roomId, IEnumerable<string> knownNames, CancellationToken ct)
    {
        if (_naming is { } naming && _plan is { } plan)
        {
            try
            {
                var generated = await naming.GenerateNameAsync(new GenerateDeviceNameRequest(category, FloorId: plan.FloorId, RoomId: roomId), ct).ConfigureAwait(true);
                if (generated.Succeeded && !string.IsNullOrWhiteSpace(generated.Value))
                {
                    return generated.Value;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"FloorPlanEditorViewModel: esquema de nombres no disponible: {ex.Message}");
            }
        }

        return DeviceNameFormatter.NextAvailable(NamingSchemeDefaults.RuleFor(category), NamingContext.Empty, knownNames);
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Lista de equipos sincronizada en sitio: las filas idénticas (mismo código, tipo, detalle e id) se
    /// conservan y solo se insertan/quitan las que cambian (la lista no tiene selección que preservar).
    /// </summary>
    private void SyncEquipment(FloorPlanDto plan)
    {
        var pool = new Dictionary<(string Code, string Kind, string Detail, RackId? Rack, OutletId? Outlet), PlanEquipmentItem>(Equipment.Count);
        foreach (var item in Equipment)
        {
            pool.TryAdd((item.Code, item.KindText, item.Detail, item.RackId, item.OutletId), item);
        }

        var desired = new List<PlanEquipmentItem>(plan.Racks.Count + plan.Outlets.Count);
        foreach (var rack in plan.Racks)
        {
            var detail = string.Create(CultureInfo.CurrentCulture, $"({rack.Position.X:0}, {rack.Position.Y:0}) · {rack.RotationDeg:0}°");
            desired.Add(pool.Remove((rack.RackName, "Rack", detail, rack.RackId, null), out var reused)
                ? reused
                : new PlanEquipmentItem(rack.RackName, "Rack", detail, rackId: rack.RackId));
        }

        foreach (var outlet in plan.Outlets.OrderBy(o => o.Code, StringComparer.Ordinal))
        {
            var detail = outlet.EndpointName ?? "Sin equipo";
            desired.Add(pool.Remove((outlet.Code, "Roseta", detail, null, outlet.OutletId), out var reused)
                ? reused
                : new PlanEquipmentItem(outlet.Code, "Roseta", detail, outletId: outlet.OutletId));
        }

        ObservableCollectionSync.Sync(Equipment, desired);
    }

    private static RoomDto? RoomAt(FloorPlanDto plan, PlanPoint position) =>
        plan.Rooms.FirstOrDefault(r => !r.IsDefault && r.Outline.Count >= 3 && RoomGeometryHelper.PointInPolygon(r.Outline, position));

    private void RebuildRooms(FloorPlanDto plan)
    {
        RoomItems.Clear();
        var occupancy = RoomOccupancy.Compute(plan);
        Occupancy = occupancy;
        RoomItems.Add(RoomListItem.ForDefault(plan.DefaultRoomId, occupancy.DefaultCount));
        foreach (var room in plan.Rooms.Where(r => !r.IsDefault).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            RoomItems.Add(RoomListItem.ForRoom(room, plan.PxPerMeter, occupancy.CountOf(room.Id)));
        }

        OnPropertyChanged(nameof(Occupancy));
    }

    private async Task LoadPlanAsync(FloorId floorId, CancellationToken ct, int? version = null)
    {
        var plan = await _sites.GetFloorPlanAsync(floorId, ct).ConfigureAwait(true);
        if (version is { } v && v != _loadVersion)
        {
            return; // OPT-B1: una carga posterior ya sustituyó a esta recarga incremental.
        }

        Cables.Clear();
        RoomItems.Clear();
        Occupancy = null;
        SelectedCable = null;

        if (plan is null)
        {
            Equipment.Clear();
            ClearHistory(); // ORC-238
            Plan = null;
            ErrorText = "La planta no tiene plano.";
            return;
        }

        SyncHistoryFloor(plan.FloorId); // ORC-238: el historial es por planta.
        foreach (var run in plan.CableRuns)
        {
            Cables.Add(new CableRunItem(run, plan.PxPerMeter));
        }

        SyncEquipment(plan);

        RebuildRooms(plan);
        Plan = plan;
        StatusText = IsCableTool ? "Esperando clic en origen (rack o roseta)" : "Listo";
    }
}

/// <summary>ORC-237 · Sala copiada al portapapeles interno del editor.</summary>
/// <param name="SourceRoomId">Sala de origen.</param>
/// <param name="BaseName">Nombre base (el backend calcula el nombre único de la copia).</param>
/// <param name="Category">Categoría.</param>
/// <param name="ShapeKind">Forma.</param>
/// <param name="Outline">Contorno original (px de mundo).</param>
/// <param name="ResponsiblePerson">Responsable propio de la sala.</param>
public sealed record RoomClipboardEntry(
    RoomId SourceRoomId,
    string BaseName,
    string Category,
    RoomShapeKind ShapeKind,
    IReadOnlyList<PlanPoint> Outline,
    string? ResponsiblePerson);

/// <summary>ORC-237 · Portapapeles interno de salas (nunca incluye la DEFAULT).</summary>
/// <param name="SourceFloorId">Planta de origen.</param>
/// <param name="Rooms">Salas copiadas.</param>
public sealed record RoomClipboard(FloorId SourceFloorId, IReadOnlyList<RoomClipboardEntry> Rooms);
