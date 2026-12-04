using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Geometry;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>
/// <see cref="IWorkspaceCommandService"/> sobre SQLite. Locales/plantas/habitaciones, plano y tendidos UTP se implementan aquí;
/// redes, librería, proyectos, usuarios, configuración y clientes reutilizan los servicios <c>Sqlite*</c> existentes (que ya
/// persisten y registran Actividad) convirtiendo sus excepciones en <see cref="CommandResult"/>, y añaden las bajas y altas
/// que faltaban. Los cambios que tocan el plano o el cableado invalidan el grafo de trazabilidad.
/// Repartida en tres archivos parciales: locales/plano, módulos y clientes/pagos.
/// </summary>
public sealed partial class SqliteWorkspaceCommandService : IWorkspaceCommandService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly IRackCommandService _racks;
    private readonly INetworkService _networks;
    private readonly IDeviceLibraryService _library;
    private readonly IProjectService _projects;
    private readonly IUserDirectoryService _users;
    private readonly IAppSettingsService _settings;
    private readonly IBillingService _billing;
    private readonly PermissionGate _gate;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Motor de trazabilidad.</param>
    /// <param name="racks">Comandos de racks (para aplicar plantillas con validación de U).</param>
    /// <param name="networks">Servicio de redes existente.</param>
    /// <param name="library">Servicio de librería existente.</param>
    /// <param name="projects">Servicio de proyectos existente.</param>
    /// <param name="users">Servicio de usuarios existente.</param>
    /// <param name="settings">Servicio de configuración existente.</param>
    /// <param name="billing">Servicio de pagos existente.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual (arranque de la sesión por defecto y protección del propio usuario).</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229): organización de los locales nuevos; nulo = por defecto.</param>
    public SqliteWorkspaceCommandService(
        IDbContextFactory<RackPulseDbContext> factory,
        ITraceabilityGraphService graph,
        IRackCommandService racks,
        INetworkService networks,
        IDeviceLibraryService library,
        IProjectService projects,
        IUserDirectoryService users,
        IAppSettingsService settings,
        IBillingService billing,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _gate = new PermissionGate(permissions, session);
        _activeOrg = activeOrg;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
        _networks = networks ?? throw new ArgumentNullException(nameof(networks));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _billing = billing ?? throw new ArgumentNullException(nameof(billing));
    }

    // =================================================================================================
    // OPT-B2 · B4/B6: notificación de cambios tras una escritura confirmada
    // =================================================================================================

    /// <summary>
    /// Escritura confirmada que cambia datos leídos por <c>SqliteTraceabilityGraphSource</c> (puertos y su equipo/rack,
    /// rosetas —código, ubicación, <c>RoomId</c>—, equipos finales, conexiones o <c>CableRuns</c>): sube
    /// <see cref="WorkspaceDataVersion"/> e invalida el grafo de trazabilidad.
    /// </summary>
    private void InvalidateGraph()
    {
        WorkspaceDataVersion.Bump();
        _graph.Invalidate();
    }

    /// <summary>
    /// Escritura confirmada que NO cambia nada de lo que lee el grafo (p. ej. solo geometría de salas o posición de un
    /// rack dentro de la misma sala): solo sube <see cref="WorkspaceDataVersion"/> (invalida la caché de búsqueda) y
    /// conserva el grafo cargado (B6).
    /// </summary>
    private static void NotifyDataChanged() => WorkspaceDataVersion.Bump();

    // =================================================================================================
    // Locales
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<SiteDto>> CreateSiteAsync(SiteDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveSiteAsync(null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<SiteDto>> UpdateSiteAsync(SiteId siteId, SiteDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveSiteAsync(siteId, draft, ct);
    }

    private Task<CommandResult<SiteDto>> SaveSiteAsync(SiteId? siteId, SiteDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<SiteDto>(Permission.EditRacks, siteId is null ? "crear locales" : "editar este local", ct, siteId is { } gateSite ? ResourceScopeTarget.Of(gateSite) : ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(draft.Name);
            if (name is null) return CommandGuard.Required<SiteDto>("El nombre del local");
            if (draft.Location.Lat is < -90 or > 90 || draft.Location.Lon is < -180 or > 180)
                return CommandGuard.Invalid<SiteDto>("Las coordenadas del local no son válidas.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                SiteEntity? site = null;
                if (siteId is { } id)
                {
                    site = await db.Sites.FirstOrDefaultAsync(s => s.Id == id.Value, token).ConfigureAwait(false);
                    if (site is null) return CommandResult<SiteDto>.NotFound("El local no existe.", id.Value);
                }
                var selfId = site?.Id ?? Guid.Empty;
                if (await db.Sites.AnyAsync(s => s.Id != selfId && s.Name == name, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<SiteDto>($"Ya existe un local llamado '{name}'.");

                var isNew = site is null;
                if (site is null)
                {
                    var order = await db.Sites.Select(s => (int?)s.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                    site = new SiteEntity
                    {
                        Id = Guid.NewGuid(),
                        SortOrder = order + 1,
                        // P3 · ORC-229: la indicada en el borrador o, si no, la organización activa.
                        OrganizationId = draft.OrganizationId?.Value ?? OrganizationScope.From(_activeOrg).Id,
                    };
                    db.Sites.Add(site);
                }
                site.Name = name;
                site.Address = draft.Address?.Trim() ?? string.Empty;
                site.City = draft.City?.Trim() ?? string.Empty;
                site.Status = draft.Status?.Trim() ?? string.Empty;
                site.Latitude = draft.Location.Lat;
                site.Longitude = draft.Location.Lon;
                site.Notes = CommandGuard.Clean(draft.Notes);
                // P3 · ORC-228: nulo = conservar; vacío = quitar; otro valor = recortado (máx. 128).
                var previousResponsible = site.ResponsiblePerson;
                site.ResponsiblePerson = ResponsiblePersonResolver.ApplyEdit(site.ResponsiblePerson, draft.ResponsiblePerson);
                // ORC-236: nulo = conservar; vacío = quitar; clave/etiqueta conocida → clave canónica (máx. 32).
                if (draft.Category is not null) site.Category = RackPulse.Contracts.Catalogs.SiteCategoryCatalog.Normalize(draft.Category);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    WithResponsibleNote(isNew ? $"Local creado en {site.City}" : "Local editado", isNew ? null : previousResponsible, site.ResponsiblePerson),
                    site.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<SiteDto>.Ok(await SiteDtoAsync(db, site, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
            // B6: el grafo no lee locales (nombre, ciudad, categoría); la búsqueda Ctrl+K sí.
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteSiteAsync(SiteId siteId, bool force = false, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "eliminar este local", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId.Value, token).ConfigureAwait(false);
                if (site is null) return CommandResult.NotFound("El local no existe.", siteId.Value);
                var floors = await db.Floors.Where(f => f.SiteId == site.Id).Select(f => f.Id).ToListAsync(token).ConfigureAwait(false);
                var blocked = await PlacedCountAsync(db, floors, token).ConfigureAwait(false);
                if (blocked > 0 && !force)
                    return CommandResult.Fail(CommandErrorCode.InUse,
                        $"El local '{site.Name}' tiene {blocked} rack(s)/roseta(s) colocados en sus planos. Confirma para retirarlos del plano y borrarlo.", site.Id);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                // Cascada: plantas → habitaciones, tendidos y asignaciones; vínculos de proyecto. Racks y rosetas quedan sin planta (SET NULL).
                var siteFloors = floors.Select(f => (Guid?)f).ToList();
                await db.Racks.Where(r => siteFloors.Contains(r.FloorId)).ExecuteUpdateAsync(s => s.SetProperty(r => r.RoomId, (Guid?)null), token).ConfigureAwait(false);
                await db.Sites.Where(s => s.Id == site.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                    floors.Count == 0 ? "Local eliminado" : $"Local eliminado con {floors.Count} planta(s)", site.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Plantas
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<FloorDto>> CreateFloorAsync(FloorDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveFloorAsync(null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<FloorDto>> UpdateFloorAsync(FloorId floorId, FloorDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveFloorAsync(floorId, draft, ct);
    }

    private Task<CommandResult<FloorDto>> SaveFloorAsync(FloorId? floorId, FloorDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<FloorDto>(Permission.EditRacks, floorId is null ? "crear plantas en este local" : "editar esta planta", ct, floorId is { } gateFloor ? ResourceScopeTarget.Of(gateFloor) : ResourceScopeTarget.Of(draft.SiteId)).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(draft.Name);
            if (name is null) return CommandGuard.Required<FloorDto>("El nombre de la planta");
            if (draft.PlanWidthPx <= 0 || draft.PlanHeightPx <= 0 || draft.PxPerMeter <= 0)
                return CommandGuard.Invalid<FloorDto>("El tamaño del plano y la escala deben ser positivos.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                FloorEntity? floor = null;
                if (floorId is { } id)
                {
                    floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == id.Value, token).ConfigureAwait(false);
                    if (floor is null) return CommandResult<FloorDto>.NotFound("La planta no existe.", id.Value);
                    if (floor.SiteId != draft.SiteId.Value) return CommandGuard.Invalid<FloorDto>("Una planta no puede cambiar de local.", id.Value);
                }
                var siteName = await db.Sites.Where(s => s.Id == draft.SiteId.Value).Select(s => s.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (siteName is null) return CommandResult<FloorDto>.NotFound("El local no existe.", draft.SiteId.Value);
                var selfId = floor?.Id ?? Guid.Empty;
                if (await db.Floors.AnyAsync(f => f.Id != selfId && f.SiteId == draft.SiteId.Value && f.Level == draft.Level, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<FloorDto>($"El local '{siteName}' ya tiene una planta en el nivel {draft.Level}.");

                var isNew = floor is null;
                if (floor is null)
                {
                    floor = new FloorEntity { Id = Guid.NewGuid(), SiteId = draft.SiteId.Value };
                    db.Floors.Add(floor);
                }
                floor.Name = name;
                floor.Level = draft.Level;
                floor.PlanWidthPx = draft.PlanWidthPx;
                floor.PlanHeightPx = draft.PlanHeightPx;
                floor.PxPerMeter = draft.PxPerMeter;
                // P3 · ORC-228: la planta es la raíz de la herencia del responsable (salas y equipos de sus racks).
                var previousResponsible = floor.ResponsiblePerson;
                floor.ResponsiblePerson = ResponsiblePersonResolver.ApplyEdit(floor.ResponsiblePerson, draft.ResponsiblePerson);
                // P1 · ORC-212: toda planta nueva nace con su sala DEFAULT.
                if (isNew) await RoomAssignment.EnsureDefaultRoomAsync(db, floor.Id, token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    WithResponsibleNote(isNew ? $"Planta creada: {name} (nivel {draft.Level})" : $"Planta editada: {name}", isNew ? null : previousResponsible, floor.ResponsiblePerson),
                    siteName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<FloorDto>.Ok(ToDto(floor));
            }, ct).ConfigureAwait(false);
            // Planta nueva: sin racks ni rosetas → el grafo no cambia (solo búsqueda: nombre de planta en racks/salas).
            if (result.Succeeded && floorId is not null) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteFloorAsync(FloorId floorId, bool force = false, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "eliminar esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.AsNoTracking().Where(f => f.Id == floorId.Value)
                    .Select(f => new { f.Id, f.Name, SiteName = f.Site!.Name }).FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (floor is null) return CommandResult.NotFound("La planta no existe.", floorId.Value);
                var blocked = await PlacedCountAsync(db, new[] { floor.Id }, token).ConfigureAwait(false);
                if (blocked > 0 && !force)
                    return CommandResult.Fail(CommandErrorCode.InUse,
                        $"La planta '{floor.Name}' tiene {blocked} rack(s)/roseta(s) colocados. Confirma para retirarlos del plano y borrarla.", floor.Id);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await db.Racks.Where(r => r.FloorId == floor.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.RoomId, (Guid?)null), token).ConfigureAwait(false);
                await db.Floors.Where(f => f.Id == floor.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings, $"Planta eliminada: {floor.Name}", floor.SiteName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Habitaciones
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<RoomDto>> CreateRoomAsync(RoomDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveRoomAsync(null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<RoomDto>> UpdateRoomAsync(RoomId roomId, RoomDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveRoomAsync(roomId, draft, ct);
    }

    /// <summary>Indica si <paramref name="name"/> es el nombre reservado de la sala por defecto (sin distinguir mayúsculas ni espacios).</summary>
    internal static bool IsReservedRoomName(string? name)
        => string.Equals(name?.Trim(), RoomAssignment.DefaultRoomName, StringComparison.OrdinalIgnoreCase);

    private Task<CommandResult<RoomDto>> SaveRoomAsync(RoomId? roomId, RoomDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<RoomDto>(Permission.EditRacks, roomId is null ? "crear habitaciones en esta planta" : "editar esta habitación", ct, roomId is { } gateRoom ? ResourceScopeTarget.Of(gateRoom) : ResourceScopeTarget.Of(draft.FloorId)).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(draft.Name);
            if (name is null) return CommandGuard.Required<RoomDto>("El nombre de la habitación");
            if (IsReservedRoomName(name))
                return CommandGuard.Invalid<RoomDto>($"El nombre '{name}' está reservado para la sala por defecto de la planta. Elige otro nombre para la habitación.");
            if (draft.Outline is null || draft.Outline.Count < 3) return CommandGuard.Invalid<RoomDto>("El contorno de la habitación necesita al menos 3 vértices.");
            if (draft.Code is { Length: > 32 }) return CommandGuard.Invalid<RoomDto>("El código de la sala admite hasta 32 caracteres.");
            if (draft.Notes is { Length: > 1000 }) return CommandGuard.Invalid<RoomDto>("Las notas de la sala admiten hasta 1000 caracteres.");

            // B6: este comando no reasigna racks ni rosetas (RoomId) ni toca cables; solo un cambio de nombre de una sala
            // existente (o de planta) se considera relevante para el grafo y lo invalida (criterio conservador).
            var graphRelevant = false;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                RoomEntity? room = null;
                if (roomId is { } id)
                {
                    room = await db.Rooms.FirstOrDefaultAsync(r => r.Id == id.Value, token).ConfigureAwait(false);
                    if (room is null) return CommandResult<RoomDto>.NotFound("La habitación no existe.", id.Value);
                    if (room.IsDefault) return CommandGuard.Invalid<RoomDto>("La sala DEFAULT no tiene contorno y no se puede editar.", id.Value);
                }
                var floorInfo = await db.Floors.Where(f => f.Id == draft.FloorId.Value)
                    .Select(f => new { f.Name, f.ResponsiblePerson }).FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (floorInfo is null) return CommandResult<RoomDto>.NotFound("La planta no existe.", draft.FloorId.Value);
                var floorName = floorInfo.Name;
                var selfId = room?.Id ?? Guid.Empty;
                if (await db.Rooms.AnyAsync(r => r.Id != selfId && r.FloorId == draft.FloorId.Value && r.Name == name, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<RoomDto>($"La planta '{floorName}' ya tiene una habitación llamada '{name}'.");

                var isNew = room is null;
                if (room is null)
                {
                    var order = await db.Rooms.Where(r => r.FloorId == draft.FloorId.Value).Select(r => (int?)r.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                    room = new RoomEntity { Id = Guid.NewGuid(), SortOrder = order + 1 };
                    db.Rooms.Add(room);
                }
                graphRelevant = !isNew && (!string.Equals(room.Name, name, StringComparison.Ordinal) || room.FloorId != draft.FloorId.Value);
                room.FloorId = draft.FloorId.Value;
                room.Name = name;
                room.Category = draft.Category?.Trim() ?? string.Empty;
                if (draft.Code is not null) room.Code = draft.Code.Trim();
                if (draft.Notes is not null) room.Notes = draft.Notes.Trim();
                room.Outline = PlanGeometry.ToVertices(draft.Outline);
                room.ShapeKind = Core.Geometry.RoomGeometryHelper.ShapeOf(draft.Outline);
                // P3 · ORC-228: vacío = hereda el responsable de la planta.
                var previousResponsible = room.ResponsiblePerson;
                room.ResponsiblePerson = ResponsiblePersonResolver.ApplyEdit(room.ResponsiblePerson, draft.ResponsiblePerson);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    WithResponsibleNote(isNew ? $"Habitación creada: {name}" : $"Habitación editada: {name}", isNew ? null : previousResponsible, room.ResponsiblePerson, inheritsFromFloor: true),
                    floorName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<RoomDto>.Ok(ToDto(room, floorInfo.ResponsiblePerson));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && graphRelevant) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteRoomAsync(RoomId roomId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "eliminar esta habitación", ct, ResourceScopeTarget.Of(roomId)).ConfigureAwait(false) is { } denied)
                return denied;
            // B6: solo si la sala tenía racks o rosetas (su RoomId pasa a la DEFAULT) cambia algo leído por el grafo.
            var graphRelevant = false;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var room = await db.Rooms.FirstOrDefaultAsync(r => r.Id == roomId.Value, token).ConfigureAwait(false);
                if (room is null) return CommandResult.NotFound("La habitación no existe.", roomId.Value);
                if (room.IsDefault)
                    return CommandResult.Fail(CommandErrorCode.InUse, "La sala DEFAULT de la planta no se puede borrar.", room.Id);
                var floorName = await db.Floors.Where(f => f.Id == room.FloorId).Select(f => f.Name).FirstAsync(token).ConfigureAwait(false);
                // P1 · ORC-212 / ORC-231: los racks Y las rosetas de la habitación pasan a la sala DEFAULT de la planta
                // (nunca quedan con RoomId nulo), tal como anuncia la confirmación de la UI.
                var racksInRoom = await db.Racks.Where(r => r.RoomId == room.Id).ToListAsync(token).ConfigureAwait(false);
                var outletsInRoom = await db.Outlets.Where(o => o.RoomId == room.Id).ToListAsync(token).ConfigureAwait(false);
                var furnitureInRoom = await db.Furniture.Where(x => x.RoomId == room.Id).ToListAsync(token).ConfigureAwait(false);
                if (racksInRoom.Count > 0 || outletsInRoom.Count > 0 || furnitureInRoom.Count > 0)
                {
                    var (fallback, _) = await RoomAssignment.EnsureDefaultRoomAsync(db, room.FloorId, token).ConfigureAwait(false);
                    foreach (var rack in racksInRoom) rack.RoomId = fallback.Id;
                    foreach (var outlet in outletsInRoom) outlet.RoomId = fallback.Id;
                    foreach (var item in furnitureInRoom) item.RoomId = fallback.Id; // ORC-268
                }
                db.Rooms.Remove(room);
                graphRelevant = racksInRoom.Count + outletsInRoom.Count > 0;
                var moved = racksInRoom.Count + outletsInRoom.Count + furnitureInRoom.Count > 0
                    ? $" ({racksInRoom.Count} rack(s), {outletsInRoom.Count} roseta(s) y {furnitureInRoom.Count} mueble(s) pasan a DEFAULT)"
                    : string.Empty;
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings, $"Habitación eliminada: {room.Name}{moved}", floorName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && graphRelevant) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    // =================================================================================================
    // Colocación en plano
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<RackPlacementDto>> PlaceRackAsync(FloorId floorId, RackPlacementDto placement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<RackPlacementDto>(Permission.EditRacks, "colocar este rack en el plano", ct, ResourceScopeTarget.Of(floorId), ResourceScopeTarget.Of(placement.RackId)).ConfigureAwait(false) is { } denied)
                return denied;
            if (placement.WidthPx <= 0 || placement.DepthPx <= 0) return CommandGuard.Invalid<RackPlacementDto>("La huella del rack debe ser positiva.");
            if (Math.Abs(placement.RotationDeg % 90) > 0.001) return CommandGuard.Invalid<RackPlacementDto>("El giro del rack debe ser múltiplo de 90°.");

            // B6: el grafo no lee la posición/giro/huella del rack; solo se invalida si cambia su planta o su RoomId
            // (criterio conservador). Arrastrar un rack dentro de la misma sala no recarga el grafo.
            var graphRelevant = false;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<RackPlacementDto>.NotFound("La planta no existe.", floorId.Value);
                var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == placement.RackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult<RackPlacementDto>.NotFound("El rack no existe.", placement.RackId.Value);
                if (!IsValidPlanPoint(placement.Position))
                    return CommandGuard.Invalid<RackPlacementDto>($"La posición ({placement.Position.X:0}, {placement.Position.Y:0}) no es una coordenada válida.", rack.Id);

                var moved = rack.FloorId == floor.Id;
                var previousFloorId = rack.FloorId;
                var previousRoomId = rack.RoomId;
                rack.FloorId = floor.Id;
                rack.PlanX = placement.Position.X;
                rack.PlanY = placement.Position.Y;
                rack.RotationDeg = placement.RotationDeg;
                rack.FootprintWidthPx = placement.WidthPx;
                rack.FootprintDepthPx = placement.DepthPx;
                // P1 · ORC-212: habitación por geometría o la sala DEFAULT.
                var floorRooms = await db.Rooms.AsNoTracking().Where(r => r.FloorId == floor.Id).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                rack.RoomId = await RoomAssignment.RoomOrDefaultAsync(db, floorRooms, floor.Id, placement.Position.X, placement.Position.Y, token).ConfigureAwait(false);
                graphRelevant = previousFloorId != rack.FloorId || previousRoomId != rack.RoomId;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"Rack {(moved ? "movido" : "colocado")} en {floor.Name} ({placement.Position.X:0}, {placement.Position.Y:0}) · giro {placement.RotationDeg:0}°",
                    rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<RackPlacementDto>.Ok(placement with { RackName = rack.Name, RoomId = rack.RoomId is { } placedRoom ? new RoomId(placedRoom) : null });
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && graphRelevant) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> RemoveRackFromPlanAsync(RackId rackId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "retirar este rack del plano", ct, ResourceScopeTarget.Of(rackId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult.NotFound("El rack no existe.", rackId.Value);
                if (rack.FloorId is null) return CommandResult.Ok();
                // P3 · ORC-229: suelto, el rack conserva la organización del sitio en el que estaba (si no, caería en la por defecto).
                var floorOrganization = await db.Floors.Where(f => f.Id == rack.FloorId).Select(f => (Guid?)f.Site!.OrganizationId)
                    .FirstOrDefaultAsync(token).ConfigureAwait(false);
                rack.OrganizationId = floorOrganization ?? rack.OrganizationId;
                rack.FloorId = null;
                rack.RoomId = null;
                rack.PlanX = rack.PlanY = null;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack, "Rack retirado del plano", rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<OutletPlacementDto>> PlaceOutletAsync(FloorId floorId, OutletId outletId, PlanPoint position, RoomId? roomId = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<OutletPlacementDto>(Permission.EditCabling, "colocar esta roseta en el plano", ct, ResourceScopeTarget.Of(floorId), ResourceScopeTarget.Of(outletId), PermissionTargets.Of(roomId)).ConfigureAwait(false) is { } denied)
                return denied;
            // B6: el grafo lee de la roseta su código, ubicación y RoomId (no PlanX/PlanY): solo se invalida si cambia su
            // planta o su RoomId. Mover una roseta dentro de la misma sala no recarga el grafo.
            var graphRelevant = false;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<OutletPlacementDto>.NotFound("La planta no existe.", floorId.Value);
                var outlet = await db.Outlets.FirstOrDefaultAsync(o => o.Id == outletId.Value, token).ConfigureAwait(false);
                if (outlet is null) return CommandResult<OutletPlacementDto>.NotFound("La roseta no existe.", outletId.Value);
                if (!IsValidPlanPoint(position))
                    return CommandGuard.Invalid<OutletPlacementDto>($"La posición ({position.X:0}, {position.Y:0}) no es una coordenada válida.", outlet.Id);

                var rooms = await db.Rooms.AsNoTracking().Where(r => r.FloorId == floor.Id).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                Guid? room = roomId?.Value;
                if (room is { } r && rooms.All(x => x.Id != r))
                    return CommandResult<OutletPlacementDto>.NotFound("La habitación no existe en esa planta.", r);
                // P1 · ORC-212: fuera de toda sala dibujada → sala DEFAULT de la planta.
                room ??= await RoomAssignment.RoomOrDefaultAsync(db, rooms, floor.Id, position.X, position.Y, token).ConfigureAwait(false);

                graphRelevant = outlet.FloorId != floor.Id || outlet.RoomId != room;
                outlet.FloorId = floor.Id;
                outlet.PlanX = position.X;
                outlet.PlanY = position.Y;
                outlet.RoomId = room;
                var roomName = rooms.FirstOrDefault(x => x.Id == room)?.Name;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable,
                    $"Roseta colocada en {floor.Name}{(roomName is null ? string.Empty : $" · {roomName}")} ({position.X:0}, {position.Y:0})", outlet.Code, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                var endpoint = await db.Connections.Where(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId == outlet.Id)
                    .Select(c => new { c.ToEndpoint!.Name, Kind = (EndpointKind?)c.ToEndpoint!.Kind }).FirstOrDefaultAsync(token).ConfigureAwait(false);
                return CommandResult<OutletPlacementDto>.Ok(new OutletPlacementDto(new OutletId(outlet.Id), outlet.Code, position,
                    room is { } rid ? new RoomId(rid) : null, endpoint?.Name, endpoint?.Kind, outlet.PinAngleDeg));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && graphRelevant) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> SetOutletPinAngleAsync(OutletId outletId, double? angleDeg, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditCabling, "girar la chincheta de esta roseta", ct, ResourceScopeTarget.Of(outletId)).ConfigureAwait(false) is { } denied)
                return denied;
            if (angleDeg is { } raw && !double.IsFinite(raw))
                return CommandResult.Fail(CommandErrorCode.InvalidInput, "El giro de la chincheta no es un ángulo válido.", outletId.Value);
            // Se guarda normalizado a [0, 360).
            double? angle = angleDeg is { } a ? ((a % 360) + 360) % 360 : null;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var outlet = await db.Outlets.FirstOrDefaultAsync(o => o.Id == outletId.Value, token).ConfigureAwait(false);
                if (outlet is null) return CommandResult.NotFound("La roseta no existe.", outletId.Value);
                if (outlet.PinAngleDeg == angle) return CommandResult.Ok();
                outlet.PinAngleDeg = angle;
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            // El giro es solo presentación: no afecta al grafo de trazabilidad.
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> RemoveOutletFromPlanAsync(OutletId outletId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditCabling, "retirar esta roseta del plano", ct, ResourceScopeTarget.Of(outletId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var outlet = await db.Outlets.FirstOrDefaultAsync(o => o.Id == outletId.Value, token).ConfigureAwait(false);
                if (outlet is null) return CommandResult.NotFound("La roseta no existe.", outletId.Value);
                if (outlet.FloorId is null) return CommandResult.Ok();
                outlet.FloorId = null;
                outlet.RoomId = null;
                outlet.PlanX = outlet.PlanY = null;
                outlet.PinAngleDeg = null;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable, "Roseta retirada del plano", outlet.Code, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Tendidos UTP ortogonales
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<CableRunDto>> CreateCableRunAsync(FloorId floorId, CableRunDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveCableRunAsync(floorId, null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<CableRunDto>> UpdateCableRunAsync(FloorId floorId, CableRunId runId, CableRunDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveCableRunAsync(floorId, runId, draft, ct);
    }

    private Task<CommandResult<CableRunDto>> SaveCableRunAsync(FloorId floorId, CableRunId? runId, CableRunDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<CableRunDto>(Permission.EditCabling, "trazar cables en esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            var vertices = draft.Vertices is { Count: > 0 } explicitVertices
                ? CableRouteBuilder.Simplify(explicitVertices)
                : CableRouteBuilder.BuildL(draft.Start, draft.End, draft.FirstBend, draft.SeparationPx);
            if (vertices.Count < 2) return CommandGuard.Invalid<CableRunDto>("Un tendido necesita al menos dos vértices distintos.");
            if (!CableRouteBuilder.IsOrthogonal(vertices, out var bad))
                return CommandGuard.Invalid<CableRunDto>($"El tramo {bad} del cable no es horizontal ni vertical: los cables UTP se trazan en L con esquinas de 90°.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<CableRunDto>.NotFound("La planta no existe.", floorId.Value);
                if (draft.FromPort is { } port && !await db.Ports.AnyAsync(p => p.Id == port.Value, token).ConfigureAwait(false))
                    return CommandResult<CableRunDto>.NotFound("El puerto de origen no existe.", port.Value);
                if (draft.ToOutlet is { } outlet && !await db.Outlets.AnyAsync(o => o.Id == outlet.Value, token).ConfigureAwait(false))
                    return CommandResult<CableRunDto>.NotFound("La roseta de destino no existe.", outlet.Value);
                if (!PlanCoordinates.AreValid(vertices))
                    return CommandGuard.Invalid<CableRunDto>("El trazado contiene coordenadas no válidas.");

                CableRunEntity? run = null;
                if (runId is { } id)
                {
                    run = await db.CableRuns.FirstOrDefaultAsync(r => r.Id == id.Value && r.FloorId == floor.Id, token).ConfigureAwait(false);
                    if (run is null) return CommandResult<CableRunDto>.NotFound("El tendido no existe en esta planta.", id.Value);
                }
                var isNew = run is null;
                if (run is null)
                {
                    var order = await db.CableRuns.Where(r => r.FloorId == floor.Id).Select(r => (int?)r.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                    run = new CableRunEntity { Id = Guid.NewGuid(), FloorId = floor.Id, SortOrder = order + 1 };
                    db.CableRuns.Add(run);
                }
                run.FromPortId = draft.FromPort?.Value;
                run.ToOutletId = draft.ToOutlet?.Value;
                run.Vertices = PlanGeometry.ToVertices(vertices);
                run.FirstBend = draft.FirstBend;
                run.Label = draft.Label?.Trim() ?? string.Empty;
                run.Category = CommandGuard.Clean(draft.Category) ?? "Cat6A";
                run.ColorTokenKey = CommandGuard.Clean(draft.ColorTokenKey);

                var meters = floor.PxPerMeter > 0 ? CableRouteBuilder.LengthPx(vertices) / floor.PxPerMeter : 0;
                var bend = draft.FirstBend == CableBendOrder.HorizontalFirst ? "H→V" : "V→H";
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable,
                    $"Cable {run.Category} {(isNew ? "trazado" : "modificado")} en {floor.Name} · {bend} · {vertices.Count} vértices · {meters:0.#} m",
                    run.Label, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<CableRunDto>.Ok(new CableRunDto(new CableRunId(run.Id), draft.FromPort, draft.ToOutlet, vertices,
                    run.FirstBend, run.Label, run.Category, run.ColorTokenKey));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteCableRunAsync(FloorId floorId, CableRunId runId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditCabling, "eliminar cables de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var run = await db.CableRuns.FirstOrDefaultAsync(r => r.Id == runId.Value && r.FloorId == floorId.Value, token).ConfigureAwait(false);
                if (run is null) return CommandResult.NotFound("El tendido no existe en esta planta.", runId.Value);
                db.CableRuns.Remove(run);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable, "Cable eliminado del plano", run.Label, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Utilidades
    // =================================================================================================

    /// <summary>
    /// ORC-233 · lienzo infinito: cualquier coordenada finita (negativa o positiva) dentro de
    /// <c>±PlanCoordinates.MaxAbs</c> es válida; el tamaño del plano de fondo ya no limita la colocación.
    /// </summary>
    private static bool IsValidPlanPoint(PlanPoint p) => PlanCoordinates.IsValid(p);

    private static async Task<int> PlacedCountAsync(RackPulseDbContext db, IReadOnlyCollection<Guid> floorIds, CancellationToken ct)
    {
        if (floorIds.Count == 0) return 0;
        var ids = floorIds.Select(f => (Guid?)f).ToList();
        var racks = await db.Racks.CountAsync(r => ids.Contains(r.FloorId), ct).ConfigureAwait(false);
        var outlets = await db.Outlets.CountAsync(o => ids.Contains(o.FloorId), ct).ConfigureAwait(false);
        return racks + outlets;
    }

    private static async Task<SiteDto> SiteDtoAsync(RackPulseDbContext db, SiteEntity site, CancellationToken ct)
    {
        var floors = await db.Floors.Where(f => f.SiteId == site.Id).Select(f => (Guid?)f.Id).ToListAsync(ct).ConfigureAwait(false);
        var racks = floors.Count == 0 ? 0 : await db.Racks.CountAsync(r => floors.Contains(r.FloorId), ct).ConfigureAwait(false);
        var outlets = floors.Count == 0 ? 0 : await db.Outlets.CountAsync(o => floors.Contains(o.FloorId), ct).ConfigureAwait(false);
        return new SiteDto(new SiteId(site.Id), site.Name, site.Address, site.City, site.Status,
            new GeoPoint(site.Latitude, site.Longitude), floors.Count, racks, outlets, site.Notes,
            new OrganizationId(site.OrganizationId), ResponsiblePersonResolver.Normalize(site.ResponsiblePerson), site.Category, site.HasLocation);
    }

    private static FloorDto ToDto(FloorEntity f) => SqliteSiteQueryService.ToDto(f);

    // Usado también por SqliteWorkspaceCommandService.P1Sites.cs (geometría): sin el responsable de la planta, el DTO solo
    // lleva el valor propio; las vistas recargan el plano (GetFloorPlanAsync) para el efectivo heredado.
    private static RoomDto ToDto(RoomEntity r) => SqliteSiteQueryService.ToDto(r, null);

    private static RoomDto ToDto(RoomEntity r, string? floorResponsible) => SqliteSiteQueryService.ToDto(r, floorResponsible);

    /// <summary>
    /// Añade al texto de Actividad el cambio de persona responsable (P3 · ORC-228), si lo hubo.
    /// </summary>
    /// <param name="text">Texto base.</param>
    /// <param name="before">Responsable anterior (nulo en altas).</param>
    /// <param name="after">Responsable guardado.</param>
    /// <param name="inheritsFromFloor">Si al quitarlo el elemento pasa a heredar el de su planta (sala o equipo).</param>
    /// <returns>El texto, con « · responsable: …» cuando cambia.</returns>
    internal static string WithResponsibleNote(string text, string? before, string? after, bool inheritsFromFloor = false)
    {
        var b = ResponsiblePersonResolver.Normalize(before);
        var a = ResponsiblePersonResolver.Normalize(after);
        if (string.Equals(b, a, StringComparison.Ordinal)) return text;
        if (a is not null) return $"{text} · responsable: {a}";
        return inheritsFromFloor ? $"{text} · responsable quitado (hereda de la planta)" : $"{text} · responsable quitado";
    }
}
