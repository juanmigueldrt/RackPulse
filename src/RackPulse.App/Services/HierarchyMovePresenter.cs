using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Services;

/// <summary>
/// P3 · ORC-223: orquesta los movimientos de jerarquía desde la UI. Carga los destinos válidos (plantas y locales con
/// <see cref="ISiteQueryService"/>, organizaciones con <see cref="IOrganizationService"/>), abre
/// <see cref="MoveToParentDialog"/> (con vista previa en seco), ejecuta <see cref="IHierarchyMoveService"/> y publica el
/// resultado en la InfoBar de la página. Puntos de entrada: <see cref="SiteStructurePresenter"/>, <c>SitesMapPage</c> y
/// (en P3-B Integración) <c>ResourcesPage</c> con <c>ResourceRowAction.Move</c>.
/// <para>
/// Registro DI recomendado: <c>services.AddTransient&lt;HierarchyMovePresenter&gt;()</c>. Mientras no esté registrado,
/// <see cref="TryResolve"/> lo construye con los servicios del contenedor.
/// </para>
/// Los métodos devuelven el resultado aplicado (para que la página refresque), o nulo si se canceló o falló. El llamador
/// comprueba antes <c>EditRacks</c> con <c>PageGate</c>; el servicio vuelve a comprobarlo en origen y destino.
/// </summary>
public sealed class HierarchyMovePresenter
{
    private const string UnavailableMessage = "Mover locales, plantas y salas requiere la base de datos (no está disponible con datos simulados).";

    private readonly IHierarchyMoveService _moves;
    private readonly ISiteQueryService _sites;
    private readonly IOrganizationService? _organizations;
    private readonly IActiveOrganizationContext? _activeOrganization;

    /// <summary>Crea el presentador.</summary>
    /// <param name="moves">Servicio de movimientos.</param>
    /// <param name="sites">Consulta de locales y plantas.</param>
    /// <param name="organizations">Organizaciones (destinos de un local), o nulo.</param>
    /// <param name="activeOrganization">Organización activa (para ofrecer el cambio tras mover un local), o nulo.</param>
    public HierarchyMovePresenter(
        IHierarchyMoveService moves,
        ISiteQueryService sites,
        IOrganizationService? organizations = null,
        IActiveOrganizationContext? activeOrganization = null)
    {
        _moves = moves ?? throw new ArgumentNullException(nameof(moves));
        _sites = sites ?? throw new ArgumentNullException(nameof(sites));
        _organizations = organizations;
        _activeOrganization = activeOrganization;
    }

    /// <summary>
    /// Presentador del contenedor (registrado o construido con <see cref="IHierarchyMoveService"/> y
    /// <see cref="ISiteQueryService"/>), o nulo con datos simulados.
    /// </summary>
    /// <returns>El presentador o nulo.</returns>
    public static HierarchyMovePresenter? TryResolve()
    {
        var services = App.Services;
        try
        {
            if (services.GetService<HierarchyMovePresenter>() is { } registered)
            {
                return registered;
            }
        }
        catch (InvalidOperationException)
        {
            // Registrado pero sin IHierarchyMoveService/ISiteQueryService (datos simulados): no disponible.
            return null;
        }

        return services.GetService<IHierarchyMoveService>() is { } moves && services.GetService<ISiteQueryService>() is { } sites
            ? new HierarchyMovePresenter(moves, sites, services.GetService<IOrganizationService>(), services.GetService<IActiveOrganizationContext>())
            : null;
    }

    /// <summary>Muestra en la InfoBar que los movimientos no están disponibles.</summary>
    /// <param name="infoBar">InfoBar, o nulo.</param>
    public static void ShowUnavailable(InfoBar? infoBar)
    {
        if (infoBar is null)
        {
            return;
        }

        infoBar.ActionButton = null;
        CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, "No disponible", UnavailableMessage);
    }

    /// <summary>Indica si una sala es la reservada DEFAULT (no se puede mover).</summary>
    /// <param name="isDefault">Flag de la sala.</param>
    /// <param name="name">Nombre.</param>
    /// <returns>Verdadero si está protegida.</returns>
    public static bool IsProtectedRoom(bool isDefault, string? name) => isDefault || RoomEditDialog.IsReservedName(name);

    // =================================================================================================
    // Sala → planta
    // =================================================================================================

    /// <summary>Mueve una sala concreta a otra planta.</summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="room">Sala.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public Task<HierarchyMoveResultDto?> MoveRoomAsync(FrameworkElement owner, InfoBar? infoBar, RoomDto room, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(room);
        return MoveRoomAsync(owner, infoBar, room.Id, room.FloorId, room.Name, room.IsDefault, ct);
    }

    /// <summary>Mueve una sala de la tabla de Recursos a otra planta.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="row">Fila de sala.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public Task<HierarchyMoveResultDto?> MoveRoomAsync(FrameworkElement owner, InfoBar? infoBar, RoomRowDto row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return MoveRoomAsync(owner, infoBar, row.Id, row.FloorId, row.Name, isDefault: false, ct);
    }

    /// <summary>Mueve una sala (por identificador) a otra planta.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="roomId">Sala.</param>
    /// <param name="currentFloorId">Planta actual.</param>
    /// <param name="roomName">Nombre de la sala.</param>
    /// <param name="isDefault">Si es la sala DEFAULT (se rechaza sin abrir el diálogo).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveRoomAsync(FrameworkElement owner, InfoBar? infoBar, RoomId roomId, FloorId currentFloorId, string roomName, bool isDefault = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (IsProtectedRoom(isDefault, roomName))
        {
            ShowProtectedRoom(infoBar);
            return null;
        }

        var floors = await LoadFloorsAsync(infoBar, ct).ConfigureAwait(true);
        if (floors is null)
        {
            return null;
        }

        var current = floors.FirstOrDefault(f => f.Floor.Id == currentFloorId);
        var source = new MoveSourceOption(roomId.Value, roomName, roomName, currentFloorId.Value, current?.Label ?? "Planta actual");
        return await ShowRoomDialogAsync(owner, infoBar, new[] { source }, floors).ConfigureAwait(true);
    }

    /// <summary>Elige una sala (no DEFAULT) de cualquier planta del local y la mueve a otra planta.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local de origen.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveRoomFromSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteId siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var floors = await LoadFloorsAsync(infoBar, ct).ConfigureAwait(true);
        if (floors is null)
        {
            return null;
        }

        var sources = new List<MoveSourceOption>();
        try
        {
            foreach (var floor in floors.Where(f => f.Floor.SiteId == siteId).OrderBy(f => f.Floor.Level))
            {
                var plan = await _sites.GetFloorPlanAsync(floor.Floor.Id, ct).ConfigureAwait(true);
                if (plan is null)
                {
                    continue;
                }

                foreach (var room in plan.Rooms.Where(r => !IsProtectedRoom(r.IsDefault, r.Name)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    sources.Add(new MoveSourceOption(room.Id.Value, $"{room.Name} · {floor.Floor.Name}", room.Name, floor.Floor.Id.Value, floor.Label));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar las salas", ex.Message);
            return null;
        }

        if (sources.Count == 0)
        {
            ShowInfo(infoBar, "No hay salas que mover", "Este local solo tiene salas DEFAULT, que no se pueden mover. Dibuja antes una sala en el plano.");
            return null;
        }

        return await ShowRoomDialogAsync(owner, infoBar, sources, floors).ConfigureAwait(true);
    }

    private async Task<HierarchyMoveResultDto?> ShowRoomDialogAsync(FrameworkElement owner, InfoBar? infoBar, IReadOnlyList<MoveSourceOption> sources, IReadOnlyList<FloorChoice> floors)
    {
        var targets = floors.Select(f => new MoveTargetOption(f.Floor.Id.Value, f.Label)).ToList();
        var dialog = new MoveToParentDialog(
            HierarchyMoveKind.RoomToFloor,
            sources,
            targets,
            (s, t, o, token) => _moves.MoveRoomToFloorAsync(new RoomId(s.Id), new FloorId(t.Id), o, token),
            owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Result is { } result && dialog.MovedSource is { } moved && dialog.MovedTarget is { } target)
        {
            ShowSuccess(infoBar, $"Sala «{moved.Name}» movida a {target.Label}", MoveToParentDialog.DescribeImpact(result));
        }

        return dialog.Result;
    }

    // =================================================================================================
    // Planta → local
    // =================================================================================================

    /// <summary>Mueve una planta concreta a otro local.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="floor">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public Task<HierarchyMoveResultDto?> MoveFloorAsync(FrameworkElement owner, InfoBar? infoBar, FloorDto floor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(floor);
        return MoveFloorAsync(owner, infoBar, floor.Id, floor.SiteId, floor.Name, floor.Level, ct);
    }

    /// <summary>Mueve una planta de la tabla de Recursos a otro local.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="row">Fila de planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public Task<HierarchyMoveResultDto?> MoveFloorAsync(FrameworkElement owner, InfoBar? infoBar, FloorRowDto row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return MoveFloorAsync(owner, infoBar, row.Id, row.SiteId, row.Name, row.Level, ct);
    }

    /// <summary>Mueve una planta (por identificador) a otro local.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="currentSiteId">Local actual.</param>
    /// <param name="floorName">Nombre de la planta.</param>
    /// <param name="level">Nivel actual.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveFloorAsync(FrameworkElement owner, InfoBar? infoBar, FloorId floorId, SiteId currentSiteId, string floorName, int level, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var sites = await LoadSitesAsync(infoBar, ct).ConfigureAwait(true);
        if (sites is null)
        {
            return null;
        }

        var current = sites.FirstOrDefault(s => s.Id == currentSiteId);
        var source = new MoveSourceOption(floorId.Value, $"{floorName} (nivel {level})", floorName, currentSiteId.Value, current?.Name ?? "Local actual", level);
        return await ShowFloorDialogAsync(owner, infoBar, new[] { source }, sites).ConfigureAwait(true);
    }

    /// <summary>Elige una planta del local y la mueve a otro local.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local de origen.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveFloorFromSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteId siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var sites = await LoadSitesAsync(infoBar, ct).ConfigureAwait(true);
        if (sites is null)
        {
            return null;
        }

        var site = sites.FirstOrDefault(s => s.Id == siteId);
        IReadOnlyList<FloorDto> floors;
        try
        {
            floors = await _sites.GetFloorsAsync(siteId, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar las plantas", ex.Message);
            return null;
        }

        if (floors.Count == 0)
        {
            ShowInfo(infoBar, "No hay plantas que mover", "Este local todavía no tiene plantas.");
            return null;
        }

        var sources = floors.OrderBy(f => f.Level)
            .Select(f => new MoveSourceOption(f.Id.Value, $"{f.Name} (nivel {f.Level})", f.Name, siteId.Value, site?.Name ?? "Local actual", f.Level))
            .ToList();
        return await ShowFloorDialogAsync(owner, infoBar, sources, sites).ConfigureAwait(true);
    }

    private async Task<HierarchyMoveResultDto?> ShowFloorDialogAsync(FrameworkElement owner, InfoBar? infoBar, IReadOnlyList<MoveSourceOption> sources, IReadOnlyList<SiteDto> sites)
    {
        var targets = sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new MoveTargetOption(s.Id.Value, string.IsNullOrWhiteSpace(s.City) ? s.Name : $"{s.Name} · {s.City}"))
            .ToList();
        var dialog = new MoveToParentDialog(
            HierarchyMoveKind.FloorToSite,
            sources,
            targets,
            (s, t, o, token) => _moves.MoveFloorToSiteAsync(new FloorId(s.Id), new SiteId(t.Id), o, token),
            owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Result is { } result && dialog.MovedSource is { } moved && dialog.MovedTarget is { } target)
        {
            ShowSuccess(infoBar, $"Planta «{moved.Name}» movida a {target.Label}", MoveToParentDialog.DescribeImpact(result));
        }

        return dialog.Result;
    }

    // =================================================================================================
    // Local → organización
    // =================================================================================================

    /// <summary>Mueve un local a otra organización.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="site">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteDto site, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(site);
        if (_organizations is null)
        {
            ShowUnavailable(infoBar);
            return null;
        }

        IReadOnlyList<OrganizationDto> organizations;
        try
        {
            organizations = await _organizations.GetOrganizationsAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar las organizaciones", ex.Message);
            return null;
        }

        var currentOrgId = site.OrganizationId ?? _activeOrganization?.CurrentId ?? OrganizationDefaults.DefaultOrganizationId;
        var currentOrg = organizations.FirstOrDefault(o => o.Id == currentOrgId);
        var source = new MoveSourceOption(site.Id.Value, site.Name, site.Name, currentOrgId.Value, currentOrg?.Name ?? "Organización actual");
        var targets = organizations.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(o => new MoveTargetOption(o.Id.Value, o.Name))
            .ToList();
        var dialog = new MoveToParentDialog(
            HierarchyMoveKind.SiteToOrganization,
            new[] { source },
            targets,
            (s, t, o, token) => _moves.MoveSiteToOrganizationAsync(new SiteId(s.Id), new OrganizationId(t.Id), o, token),
            owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Result is { } result && dialog.MovedTarget is { } target)
        {
            var leftActive = _activeOrganization is { } active && active.CurrentId.Value != target.Id;
            ShowSuccess(
                infoBar,
                $"Local «{site.Name}» movido a {target.Label}",
                MoveToParentDialog.DescribeImpact(result) + (leftActive ? " Ya no aparece en la organización activa." : string.Empty));
            if (leftActive && infoBar is not null)
            {
                infoBar.ActionButton = SwitchOrganizationButton(infoBar, new OrganizationId(target.Id), target.Label);
            }
        }

        return dialog.Result;
    }

    private Button SwitchOrganizationButton(InfoBar infoBar, OrganizationId id, string name)
    {
        var button = new Button { Content = $"Cambiar a «{name}»", Style = (Style)Application.Current.Resources["RpSubtleButtonStyle"] };
        button.Click += async (_, _) =>
        {
            infoBar.IsOpen = false;
            try
            {
                if (_activeOrganization is { } active)
                {
                    var switched = await active.SwitchAsync(id).ConfigureAwait(true);
                    if (switched.Failed)
                    {
                        infoBar.ActionButton = null;
                        CommandFeedback.ShowResult(infoBar, switched, string.Empty);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowError(infoBar, "No se pudo cambiar de organización", ex.Message);
            }
        };
        return button;
    }

    // =================================================================================================
    // ORC-255 · Inventario: rack / roseta → sala, equipo → rack/U, proyecto → organización
    // =================================================================================================

    private static ElementTheme ThemeOf(XamlRoot root) => (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default;

    /// <summary>Mueve un rack a otra sala (selector «Local › Planta › Sala»).</summary>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="rackId">Rack.</param>
    /// <param name="rackName">Nombre.</param>
    /// <param name="currentRoomId">Sala actual si se conoce (se excluye de los destinos), o nulo.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public Task<HierarchyMoveResultDto?> MoveRackToRoomAsync(XamlRoot xamlRoot, RackId rackId, string rackName, RoomId? currentRoomId = null, InfoBar? infoBar = null)
        => MoveToRoomAsync(xamlRoot, infoBar, HierarchyMoveKind.RackToRoom, rackId.Value, rackName, currentRoomId, "rack",
            (t, token) => _moves.MoveRackToRoomAsync(rackId, new RoomId(t), token));

    /// <summary>Mueve una roseta a otra sala (selector «Local › Planta › Sala»).</summary>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="outletId">Roseta.</param>
    /// <param name="outletName">Nombre.</param>
    /// <param name="currentRoomId">Sala actual si se conoce, o nulo.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public Task<HierarchyMoveResultDto?> MoveOutletToRoomAsync(XamlRoot xamlRoot, OutletId outletId, string outletName, RoomId? currentRoomId = null, InfoBar? infoBar = null)
        => MoveToRoomAsync(xamlRoot, infoBar, HierarchyMoveKind.OutletToRoom, outletId.Value, outletName, currentRoomId, "roseta",
            (t, token) => _moves.MoveOutletToRoomAsync(outletId, new RoomId(t), token));

    private async Task<HierarchyMoveResultDto?> MoveToRoomAsync(XamlRoot xamlRoot, InfoBar? infoBar, HierarchyMoveKind kind, Guid id, string name, RoomId? currentRoomId, string noun,
        Func<Guid, CancellationToken, Task<CommandResult<HierarchyMoveResultDto>>> move)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        if (App.Services.GetService<IResourceQueryService>() is not { } resources)
        {
            ShowUnavailable(infoBar);
            return null;
        }

        IReadOnlyList<RoomRowDto> rooms;
        try
        {
            rooms = await resources.GetRoomRowsAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar las salas", ex.Message);
            return null;
        }

        var current = currentRoomId is { } c ? rooms.FirstOrDefault(r => r.Id == c) : null;
        var source = new MoveSourceOption(id, name, name, current?.Id.Value ?? Guid.Empty, current is null ? "Sala actual" : RoomLabel(current));
        var targets = rooms.OrderBy(r => r.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.FloorName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new MoveTargetOption(r.Id.Value, RoomLabel(r))).ToList();
        var dialog = new MoveToParentDialog(kind, new[] { source }, targets, (_, t, o, token) => o.DryRun ? Task.FromResult(CommandResult<HierarchyMoveResultDto>.Ok(DryRunPlaceholder(kind, id, t.Id))) : move(t.Id, token), ThemeOf(xamlRoot)) { XamlRoot = xamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Result is { } result && dialog.MovedTarget is { } target)
        {
            ShowSuccess(infoBar, $"{char.ToUpperInvariant(noun[0])}{noun[1..]} «{name}» movido a {target.Label}", MoveToParentDialog.DescribeImpact(result));
        }

        return dialog.Result;
    }

    private static string RoomLabel(RoomRowDto r) => $"{r.SiteName} › {r.FloorName} › {r.Name}";

    // El servicio de inventario no tiene vista previa en seco: el diálogo solo ve un impacto vacío.
    private static HierarchyMoveResultDto DryRunPlaceholder(HierarchyMoveKind kind, Guid id, Guid to)
        => new(kind, id, Guid.Empty, to, 0, 0, 0, 0, 0, 0, false);

    /// <summary>Mueve un equipo a otro rack y U inicial.</summary>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="deviceId">Equipo.</param>
    /// <param name="deviceName">Nombre.</param>
    /// <param name="heightU">Altura en U.</param>
    /// <param name="currentRackId">Rack actual (preseleccionado), o nulo.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveDeviceToRackAsync(XamlRoot xamlRoot, DeviceId deviceId, string deviceName, int heightU, RackId? currentRackId = null, InfoBar? infoBar = null)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        if (App.Services.GetService<IRackQueryService>() is not { } racksQuery)
        {
            ShowUnavailable(infoBar);
            return null;
        }

        IReadOnlyList<RackSummaryDto> racks;
        try
        {
            racks = await racksQuery.GetRacksAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar los racks", ex.Message);
            return null;
        }

        var options = racks.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new MoveRackOption(r.Id, $"{r.Name} · {r.Location} · {r.HeightU} U", r.HeightU)).ToList();
        var dialog = new MoveDeviceToRackDialog(deviceName, heightU, options, currentRackId, (rack, startU) => _moves.MoveDeviceToRackAsync(deviceId, rack, startU), ThemeOf(xamlRoot)) { XamlRoot = xamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Result is { } result)
        {
            ShowSuccess(infoBar, $"Equipo «{deviceName}» movido", MoveToParentDialog.DescribeImpact(result));
        }

        return dialog.Result;
    }

    /// <summary>Mueve un proyecto a otra organización.</summary>
    /// <param name="xamlRoot">Raíz XAML de la página.</param>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="projectName">Nombre.</param>
    /// <param name="currentOrgId">Organización actual.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <returns>Resultado aplicado, o nulo.</returns>
    public async Task<HierarchyMoveResultDto?> MoveProjectToOrganizationAsync(XamlRoot xamlRoot, ProjectId projectId, string projectName, OrganizationId currentOrgId, InfoBar? infoBar = null)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        if (_organizations is null)
        {
            ShowUnavailable(infoBar);
            return null;
        }

        IReadOnlyList<OrganizationDto> organizations;
        try
        {
            organizations = await _organizations.GetOrganizationsAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar las organizaciones", ex.Message);
            return null;
        }

        var currentOrg = organizations.FirstOrDefault(o => o.Id == currentOrgId);
        var source = new MoveSourceOption(projectId.Value, projectName, projectName, currentOrgId.Value, currentOrg?.Name ?? "Organización actual");
        var targets = organizations.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).Select(o => new MoveTargetOption(o.Id.Value, o.Name)).ToList();
        var dialog = new MoveToParentDialog(
            HierarchyMoveKind.ProjectToOrganization,
            new[] { source },
            targets,
            (_, t, o, token) => o.DryRun
                ? Task.FromResult(CommandResult<HierarchyMoveResultDto>.Ok(DryRunPlaceholder(HierarchyMoveKind.ProjectToOrganization, projectId.Value, t.Id)))
                : _moves.MoveProjectToOrganizationAsync(projectId, new OrganizationId(t.Id), token),
            ThemeOf(xamlRoot)) { XamlRoot = xamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Result is { } result && dialog.MovedTarget is { } target)
        {
            ShowSuccess(infoBar, $"Proyecto «{projectName}» movido a {target.Label}", result.ElementsUnplaced > 0 ? $"{result.ElementsUnplaced} vínculos retirados." : "Sin vínculos afectados.");
        }

        return dialog.Result;
    }

    // =================================================================================================
    // ORC-270: movimientos en lote
    // =================================================================================================

    /// <summary>Abre el selector de sala y mueve en lote las rosetas seleccionadas (ORC-270).</summary>
    public async Task<bool> MoveOutletsBatchAsync(XamlRoot xamlRoot, IReadOnlyList<OutletId> outletIds, InfoBar? infoBar = null)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        if (outletIds.Count == 0) return false;

        var batch = App.Services.GetService<IBatchInfraCommandService>();
        if (batch is null) { ShowUnavailable(infoBar); return false; }
        if (App.Services.GetService<IResourceQueryService>() is not { } resources) { ShowUnavailable(infoBar); return false; }

        IReadOnlyList<RoomRowDto> rooms;
        try { rooms = await resources.GetRoomRowsAsync().ConfigureAwait(true); }
        catch (Exception ex) when (ex is not OperationCanceledException) { ShowError(infoBar, "No se pudieron cargar las salas", ex.Message); return false; }

        var source = new MoveSourceOption(outletIds[0].Value, $"{outletIds.Count} rosetas seleccionadas", $"{outletIds.Count} rosetas", Guid.Empty, "");
        var targets = rooms.OrderBy(r => r.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.FloorName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => new MoveTargetOption(r.Id.Value, RoomLabel(r))).ToList();
        var dialog = new MoveToParentDialog(HierarchyMoveKind.OutletToRoom, new[] { source }, targets,
            (_, t, _, _) => Task.FromResult(CommandResult<HierarchyMoveResultDto>.Ok(DryRunPlaceholder(HierarchyMoveKind.OutletToRoom, outletIds[0].Value, t.Id))),
            ThemeOf(xamlRoot)) { XamlRoot = xamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);

        if (dialog.MovedTarget is not { } target) return false;

        var result = await batch.MoveOutletsBatchAsync(outletIds, new RoomId(target.Id)).ConfigureAwait(true);
        if (result.Succeeded)
            ShowSuccess(infoBar, $"{result.Value?.MovedCount ?? 0} rosetas movidas", $"Sala destino: {target.Label}");
        else
            ShowError(infoBar, "No se pudieron mover las rosetas", CommandFeedback.FormatErrors(result));
        return result.Succeeded;
    }

    // =================================================================================================
    // Utilidades
    // =================================================================================================

    private sealed record FloorChoice(FloorDto Floor, string Label);

    private async Task<IReadOnlyList<SiteDto>?> LoadSitesAsync(InfoBar? infoBar, CancellationToken ct)
    {
        try
        {
            return await _sites.GetSitesAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar los locales", ex.Message);
            return null;
        }
    }

    /// <summary>Todas las plantas de los locales visibles con etiqueta «Local · Planta (nivel n)».</summary>
    private async Task<IReadOnlyList<FloorChoice>?> LoadFloorsAsync(InfoBar? infoBar, CancellationToken ct)
    {
        var sites = await LoadSitesAsync(infoBar, ct).ConfigureAwait(true);
        if (sites is null)
        {
            return null;
        }

        var result = new List<FloorChoice>();
        try
        {
            // OPT-B1 (ORC-240): una consulta (plantas de la organización activa) en lugar de una por local.
            var floorsBySite = (await _sites.GetAllFloorsAsync(ct).ConfigureAwait(true)).ToLookup(f => f.SiteId);
            foreach (var site in sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                result.AddRange(floorsBySite[site.Id].OrderBy(f => f.Level).Select(f => new FloorChoice(f, $"{site.Name} · {f.Name} (nivel {f.Level})")));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowError(infoBar, "No se pudieron cargar las plantas", ex.Message);
            return null;
        }

        return result;
    }

    private static void ShowProtectedRoom(InfoBar? infoBar)
        => Show(infoBar, InfoBarSeverity.Warning, "Sala protegida",
            $"La sala {RoomEditDialog.ReservedDefaultName} recoge los racks y rosetas sin sala de la planta y no se puede mover.");

    private static void ShowSuccess(InfoBar? infoBar, string title, string message) => Show(infoBar, InfoBarSeverity.Success, title, message);

    private static void ShowInfo(InfoBar? infoBar, string title, string message) => Show(infoBar, InfoBarSeverity.Informational, title, message);

    private static void ShowError(InfoBar? infoBar, string title, string message) => Show(infoBar, InfoBarSeverity.Error, title, message);

    private static void Show(InfoBar? infoBar, InfoBarSeverity severity, string title, string message)
    {
        if (infoBar is null)
        {
            return;
        }

        infoBar.ActionButton = null;
        CommandFeedback.Show(infoBar, severity, title, message);
    }
}
