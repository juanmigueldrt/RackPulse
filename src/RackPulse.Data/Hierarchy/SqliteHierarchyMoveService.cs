using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Core.Traceability;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Hierarchy;

/// <summary>
/// Movimientos de jerarquía sobre SQLite (P3 · ORC-223): sala → otra planta, planta → otro sitio y sitio → otra
/// organización. Sigue las reglas documentadas en <see cref="IHierarchyMoveService"/>:
/// <list type="bullet">
/// <item><see cref="PermissionGate"/> con <see cref="Permission.EditRacks"/> sobre el origen y el destino; mover un sitio de
/// organización exige además <see cref="Permission.ManageUsers"/>.</item>
/// <item>La sala reservada DEFAULT nunca se mueve (<see cref="HierarchyMoveErrorCode.ReservedDefaultRoom"/>).</item>
/// <item>Mover al padre actual → <see cref="HierarchyMoveErrorCode.SameParent"/>; colisiones de nombre/nivel →
/// <see cref="CommandErrorCode.Conflict"/> salvo que <see cref="HierarchyMoveOptions.Rename"/>/<see cref="HierarchyMoveOptions.NewLevel"/>
/// las resuelvan.</item>
/// <item>Una sola unidad de trabajo con transacción explícita; Actividad con <see cref="ActivityRecorder"/> en el mismo
/// <c>SaveChanges</c>; <see cref="ITraceabilityGraphService.Invalidate"/> tras confirmar.</item>
/// <item><see cref="HierarchyMoveOptions.DryRun"/>: valida y calcula el impacto sin persistir (la transacción se descarta).</item>
/// </list>
/// Nunca lanza por errores de negocio: los fallos se devuelven como <see cref="CommandResult{T}"/>.
/// </summary>
public sealed partial class SqliteHierarchyMoveService : IHierarchyMoveService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Grafo de trazabilidad (se invalida tras mover).</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    /// <param name="activeOrg">Organización activa (ORC-255: el origen de rack/roseta/proyecto debe pertenecerle), o nula.</param>
    public SqliteHierarchyMoveService(
        IDbContextFactory<RackPulseDbContext> factory,
        ITraceabilityGraphService graph,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _activeOrg = activeOrg;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _gate = new PermissionGate(permissions, session);
    }

    /// <summary>
    /// OPT-B2 · B4: tras una escritura confirmada sube <see cref="WorkspaceDataVersion"/> (caché de búsqueda Ctrl+K) e
    /// invalida el grafo de trazabilidad.
    /// </summary>
    private void InvalidateGraph()
    {
        WorkspaceDataVersion.Bump();
        _graph.Invalidate();
    }

    /// <summary>Indica si una sala es la reservada DEFAULT (flag o nombre reservado).</summary>
    /// <param name="isDefault">Flag <c>IsDefault</c>.</param>
    /// <param name="name">Nombre.</param>
    /// <returns>Verdadero si no se puede mover.</returns>
    public static bool IsReservedDefaultRoom(bool isDefault, string? name)
        => isDefault || string.Equals(name?.Trim(), RoomAssignment.DefaultRoomName, StringComparison.OrdinalIgnoreCase);

    // =================================================================================================
    // Sala → planta
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveRoomToFloorAsync(RoomId roomId, FloorId targetFloorId, HierarchyMoveOptions? options = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var opts = options ?? HierarchyMoveOptions.Default;
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover esta sala", ct, ResourceScopeTarget.Of(roomId)).ConfigureAwait(false) is { } deniedSource)
                return deniedSource;
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover salas a la planta destino", ct, ResourceScopeTarget.Of(targetFloorId)).ConfigureAwait(false) is { } deniedTarget)
                return deniedTarget;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var room = await db.Rooms.FirstOrDefaultAsync(r => r.Id == roomId.Value, token).ConfigureAwait(false);
                if (room is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La sala no existe.", roomId.Value);
                if (IsReservedDefaultRoom(room.IsDefault, room.Name))
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.ReservedDefaultRoom,
                        "La sala DEFAULT de la planta está reservada y no se puede mover. Mueve sus racks o rosetas a otra sala.", room.Id);

                var source = await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == room.FloorId, token).ConfigureAwait(false);
                if (source is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La planta de origen no existe.", room.FloorId);
                if (source.Id == targetFloorId.Value)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent,
                        $"La sala '{room.Name}' ya está en la planta '{source.Name}'. Elige otra planta destino.", room.Id);
                var target = await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == targetFloorId.Value, token).ConfigureAwait(false);
                if (target is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La planta destino no existe.", targetFloorId.Value);

                // Nombre en la planta destino (único por (FloorId, Name)).
                var name = room.Name;
                if (CommandGuard.Clean(opts.Rename) is { } rename)
                {
                    if (IsReservedDefaultRoom(false, rename))
                        return CommandGuard.Invalid<HierarchyMoveResultDto>($"El nombre '{rename}' está reservado para la sala por defecto de la planta.", room.Id);
                    name = rename;
                }
                if (await db.Rooms.AnyAsync(r => r.FloorId == target.Id && r.Name == name, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<HierarchyMoveResultDto>(
                        $"La planta '{target.Name}' ya tiene una sala llamada '{name}'. Indica un nombre nuevo para moverla.", room.Id);

                var targetOrganization = await db.Sites.AsNoTracking().Where(s => s.Id == target.SiteId)
                    .Select(s => s.OrganizationId).FirstOrDefaultAsync(token).ConfigureAwait(false);
                var map = new PlanMapper(source, target, opts.Policy);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                // Elementos de la sala en la planta de origen.
                var racks = await db.Racks.Where(r => r.RoomId == room.Id).ToListAsync(token).ConfigureAwait(false);
                var outlets = await db.Outlets.Where(o => o.RoomId == room.Id).ToListAsync(token).ConfigureAwait(false);
                var rackIds = racks.Select(r => r.Id).ToList();
                var outletIds = outlets.Select(o => o.Id).ToList();
                var portIds = rackIds.Count == 0 ? new List<Guid>() : await db.Ports
                    .Where(p => rackIds.Contains(p.Device!.RackId)).Select(p => p.Id).ToListAsync(token).ConfigureAwait(false);
                var portSet = portIds.ToHashSet();
                var outletSet = outletIds.ToHashSet();

                var endpoints = outletIds.Count == 0 ? 0 : await db.Connections
                    .CountAsync(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId != null && outletIds.Contains(c.FromOutletId.Value), token)
                    .ConfigureAwait(false);

                // Tendidos de la planta de origen que tocan la sala: se re-parentan si ambos extremos (o el único) se mueven;
                // se borran si cruzan plantas o si la política retira los elementos del plano.
                var runs = await db.CableRuns.Where(c => c.FloorId == source.Id
                        && ((c.FromPortId != null && portIds.Contains(c.FromPortId.Value)) || (c.ToOutletId != null && outletIds.Contains(c.ToOutletId.Value))))
                    .ToListAsync(token).ConfigureAwait(false);
                var runsRemoved = 0;
                foreach (var run in runs)
                {
                    var fromMoves = run.FromPortId is not { } fp || portSet.Contains(fp);
                    var toMoves = run.ToOutletId is not { } to || outletSet.Contains(to);
                    if (opts.Policy == PlanElementPolicy.Unplace || !fromMoves || !toMoves)
                    {
                        db.CableRuns.Remove(run);
                        runsRemoved++;
                        continue;
                    }
                    run.FloorId = target.Id;
                    run.Vertices = run.Vertices.Select(v => map.Map(v)).ToList();
                }

                // Asignaciones de red ligadas a puertos/rosetas de la sala → planta destino.
                var assignments = await db.PortAssignments.Where(a => a.FloorId == source.Id
                        && ((a.PortId != null && portIds.Contains(a.PortId.Value)) || (a.OutletId != null && outletIds.Contains(a.OutletId.Value))))
                    .ToListAsync(token).ConfigureAwait(false);
                foreach (var a in assignments)
                {
                    a.FloorId = target.Id;
                    if (a.PlanX is { } ax && a.PlanY is { } ay)
                    {
                        var p = map.MapOrNull(ax, ay);
                        a.PlanX = p?.X;
                        a.PlanY = p?.Y;
                    }
                }

                // Racks y rosetas.
                var unplaced = 0;
                foreach (var rack in racks)
                {
                    if (opts.Policy == PlanElementPolicy.Unplace)
                    {
                        rack.FloorId = null;
                        rack.RoomId = null;
                        rack.PlanX = rack.PlanY = null;
                        rack.OrganizationId = targetOrganization == Guid.Empty ? rack.OrganizationId : targetOrganization; // suelto: manda su organización
                        unplaced++;
                        continue;
                    }
                    rack.FloorId = target.Id;
                    if (rack.PlanX is { } x && rack.PlanY is { } y)
                    {
                        var p = map.Map(x, y);
                        rack.PlanX = p.X;
                        rack.PlanY = p.Y;
                    }
                }
                foreach (var outlet in outlets)
                {
                    if (opts.Policy == PlanElementPolicy.Unplace)
                    {
                        outlet.FloorId = null;
                        outlet.RoomId = null;
                        outlet.PlanX = outlet.PlanY = null;
                        unplaced++;
                        continue;
                    }
                    outlet.FloorId = target.Id;
                    if (outlet.PlanX is { } x && outlet.PlanY is { } y)
                    {
                        var p = map.Map(x, y);
                        outlet.PlanX = p.X;
                        outlet.PlanY = p.Y;
                    }
                }

                // ORC-268: el mobiliario de la sala viaja con ella (siempre, también con la política «Unplace»).
                var furniture = await db.Furniture.Where(x => x.RoomId == room.Id).ToListAsync(token).ConfigureAwait(false);
                foreach (var item in furniture)
                {
                    item.FloorId = target.Id;
                    var p = map.Map(item.X, item.Y);
                    item.X = p.X;
                    item.Y = p.Y;
                }

                // La sala: planta, nombre, orden y geometría.
                var order = await db.Rooms.Where(r => r.FloorId == target.Id && !r.IsDefault)
                    .Select(r => (int?)r.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                var fromName = room.Name;
                room.FloorId = target.Id;
                room.Name = name;
                room.SortOrder = order + 1;
                room.Outline = room.Outline.Select(v => map.Map(v)).ToList();

                // Ambas plantas conservan su DEFAULT; los elementos colocados se recolocan por geometría si quedaron fuera.
                await RoomAssignment.EnsureDefaultRoomAsync(db, source.Id, token).ConfigureAwait(false);
                await RoomAssignment.EnsureDefaultRoomAsync(db, target.Id, token).ConfigureAwait(false);
                if (!opts.DryRun)
                {
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                    await RoomAssignment.ReassignAsync(db, target.Id, RoomReassignMode.StaleOnly, token).ConfigureAwait(false);
                }

                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.RoomToFloor, room.Id, source.Id, target.Id,
                    racks.Count, outlets.Count, endpoints, runsRemoved, assignments.Count, unplaced, Applied: !opts.DryRun);
                if (opts.DryRun)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return CommandResult<HierarchyMoveResultDto>.Ok(dto);
                }

                var renamed = string.Equals(fromName, name, StringComparison.Ordinal) ? string.Empty : $" (renombrada a '{name}')";
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Sala movida: {fromName} · {source.Name} → {target.Name}{renamed}. {Impact(dto)}", name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && result.Value?.Applied == true) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Planta → sitio
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveFloorToSiteAsync(FloorId floorId, SiteId targetSiteId, HierarchyMoveOptions? options = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var opts = options ?? HierarchyMoveOptions.Default;
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } deniedSource)
                return deniedSource;
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover plantas al sitio destino", ct, ResourceScopeTarget.Of(targetSiteId)).ConfigureAwait(false) is { } deniedTarget)
                return deniedTarget;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La planta no existe.", floorId.Value);
                var source = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == floor.SiteId, token).ConfigureAwait(false);
                if (source is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El sitio de origen no existe.", floor.SiteId);
                if (source.Id == targetSiteId.Value)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent,
                        $"La planta '{floor.Name}' ya está en el sitio '{source.Name}'. Elige otro sitio destino.", floor.Id);
                var target = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == targetSiteId.Value, token).ConfigureAwait(false);
                if (target is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El sitio destino no existe.", targetSiteId.Value);

                // Nivel único por (SiteId, Level).
                var level = opts.NewLevel ?? floor.Level;
                if (await db.Floors.AnyAsync(f => f.SiteId == target.Id && f.Level == level, token).ConfigureAwait(false))
                {
                    var used = await db.Floors.Where(f => f.SiteId == target.Id).Select(f => f.Level).ToListAsync(token).ConfigureAwait(false);
                    var suggestion = level;
                    while (used.Contains(suggestion)) suggestion++;
                    return CommandGuard.Conflict<HierarchyMoveResultDto>(
                        $"El sitio '{target.Name}' ya tiene una planta en el nivel {level}. Indica otro nivel (p. ej. {suggestion}) para moverla.", floor.Id);
                }
                var name = floor.Name;
                if (CommandGuard.Clean(opts.Rename) is { } rename) name = rename;
                if (await db.Floors.AnyAsync(f => f.SiteId == target.Id && f.Name == name, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<HierarchyMoveResultDto>(
                        $"El sitio '{target.Name}' ya tiene una planta llamada '{name}'. Indica un nombre nuevo para moverla.", floor.Id);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                // OPT-B2 · B9: los racks solo se cuentan en SQL; únicamente se cargan (con seguimiento) los que hay que
                // modificar (organización propia distinta de la del sitio destino).
                var rackCount = await db.Racks.CountAsync(r => r.FloorId == floor.Id, token).ConfigureAwait(false);
                var outlets = await db.Outlets.CountAsync(o => o.FloorId == floor.Id, token).ConfigureAwait(false);
                var assignments = await db.PortAssignments.CountAsync(a => a.FloorId == floor.Id, token).ConfigureAwait(false);
                var endpoints = await db.Connections.CountAsync(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId != null
                    && db.Outlets.Any(o => o.Id == c.FromOutletId && o.FloorId == floor.Id), token).ConfigureAwait(false);

                // Multi-organización: los racks colocados siguen a su sitio; si alguno guardaba organización propia se alinea.
                if (source.OrganizationId != target.OrganizationId)
                {
                    var floorKey = floor.Id;
                    var targetOrg = target.OrganizationId;
                    var misaligned = await db.Racks.Where(r => r.FloorId == floorKey && r.OrganizationId != null && r.OrganizationId != targetOrg)
                        .ToListAsync(token).ConfigureAwait(false);
                    foreach (var rack in misaligned)
                        rack.OrganizationId = targetOrg;
                }

                var fromName = floor.Name;
                floor.SiteId = target.Id;
                floor.Level = level;
                floor.Name = name;
                await RoomAssignment.EnsureDefaultRoomAsync(db, floor.Id, token).ConfigureAwait(false);

                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.FloorToSite, floor.Id, source.Id, target.Id,
                    rackCount, outlets, endpoints, 0, assignments, 0, Applied: !opts.DryRun);
                if (opts.DryRun)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return CommandResult<HierarchyMoveResultDto>.Ok(dto);
                }

                var changes = string.Equals(fromName, name, StringComparison.Ordinal) ? string.Empty : $" (renombrada a '{name}')";
                if (opts.NewLevel is { } nl) changes += $" (nivel {nl})";
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Planta movida: {fromName} · {source.Name} → {target.Name}{changes}. {Impact(dto)}", name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && result.Value?.Applied == true) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Sitio → organización
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveSiteToOrganizationAsync(SiteId siteId, OrganizationId targetOrganizationId, HierarchyMoveOptions? options = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var opts = options ?? HierarchyMoveOptions.Default;
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover este sitio", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false) is { } deniedSite)
                return deniedSite;
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.ManageUsers, "mover sitios entre organizaciones", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } deniedOrg)
                return deniedOrg;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId.Value, token).ConfigureAwait(false);
                if (site is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El sitio no existe.", siteId.Value);
                var sourceId = site.OrganizationId;
                if (sourceId == targetOrganizationId.Value)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent,
                        $"El sitio '{site.Name}' ya pertenece a esa organización. Elige otra organización destino.", site.Id);
                var target = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == targetOrganizationId.Value, token).ConfigureAwait(false);
                if (target is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La organización destino no existe.", targetOrganizationId.Value);
                var sourceName = await db.Organizations.AsNoTracking().Where(o => o.Id == sourceId)
                    .Select(o => o.Name).FirstOrDefaultAsync(token).ConfigureAwait(false) ?? "(sin organización)";

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                var floorIds = await db.Floors.Where(f => f.SiteId == site.Id).Select(f => f.Id).ToListAsync(token).ConfigureAwait(false);
                var floorRefs = floorIds.Select(f => (Guid?)f).ToList();
                // OPT-B2 · B9: recuento en SQL; solo se cargan (con seguimiento) los racks cuya organización hay que alinear.
                var rackCount = await db.Racks.CountAsync(r => floorRefs.Contains(r.FloorId), token).ConfigureAwait(false);
                var outlets = await db.Outlets.CountAsync(o => floorRefs.Contains(o.FloorId), token).ConfigureAwait(false);
                var assignments = await db.PortAssignments.CountAsync(a => floorIds.Contains(a.FloorId), token).ConfigureAwait(false);

                // Racks colocados: siguen al sitio; si guardaban organización propia se alinea con la nueva.
                var targetOrgId = target.Id;
                var misalignedRacks = await db.Racks.Where(r => floorRefs.Contains(r.FloorId) && r.OrganizationId != null && r.OrganizationId != targetOrgId)
                    .ToListAsync(token).ConfigureAwait(false);
                foreach (var rack in misalignedRacks)
                    rack.OrganizationId = targetOrgId;

                // Proyectos vinculados SOLO a este sitio y de la organización de origen (o sin organización) pasan con él;
                // los compartidos con otros sitios se conservan en su organización.
                var projects = await db.Projects
                    .Where(p => p.Sites.Any(s => s.SiteId == site.Id) && p.Sites.All(s => s.SiteId == site.Id)
                        && (p.OrganizationId == null || p.OrganizationId == sourceId))
                    .ToListAsync(token).ConfigureAwait(false);
                foreach (var project in projects) project.OrganizationId = target.Id;

                site.OrganizationId = target.Id;

                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.SiteToOrganization, site.Id, sourceId, target.Id,
                    rackCount, outlets, 0, 0, assignments, 0, Applied: !opts.DryRun);
                if (opts.DryRun)
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return CommandResult<HierarchyMoveResultDto>.Ok(dto);
                }

                var projectNote = projects.Count == 0 ? string.Empty : $", {projects.Count} proyecto(s) movido(s)";
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Sitio movido de organización: {site.Name} · {sourceName} → {target.Name} ({floorIds.Count} planta(s), {rackCount} rack(s){projectNote}).",
                    site.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && result.Value?.Applied == true) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Utilidades
    // =================================================================================================

    private static string Impact(HierarchyMoveResultDto r)
    {
        var parts = new List<string>();
        if (r.RacksAffected > 0) parts.Add($"{r.RacksAffected} rack(s)");
        if (r.OutletsAffected > 0) parts.Add($"{r.OutletsAffected} roseta(s)");
        if (r.EndpointsAffected > 0) parts.Add($"{r.EndpointsAffected} equipo(s) final(es)");
        if (r.AssignmentsMoved > 0) parts.Add($"{r.AssignmentsMoved} asignación(es)");
        if (r.CableRunsRemoved > 0) parts.Add($"{r.CableRunsRemoved} tendido(s) borrado(s)");
        if (r.ElementsUnplaced > 0) parts.Add($"{r.ElementsUnplaced} elemento(s) retirado(s) del plano");
        return parts.Count == 0 ? "Sin elementos asociados." : "Afecta a " + string.Join(", ", parts) + ".";
    }

    /// <summary>Traduce coordenadas del plano de origen al de destino según <see cref="PlanElementPolicy"/>.</summary>
    private readonly struct PlanMapper
    {
        private readonly double _sw, _sh, _tw, _th;
        private readonly PlanElementPolicy _policy;

        public PlanMapper(FloorEntity source, FloorEntity target, PlanElementPolicy policy)
        {
            _sw = source.PlanWidthPx;
            _sh = source.PlanHeightPx;
            _tw = target.PlanWidthPx;
            _th = target.PlanHeightPx;
            _policy = policy;
        }

        public (double X, double Y) Map(double x, double y)
        {
            if (_policy == PlanElementPolicy.ScaleToTargetPlan && _sw > 0 && _sh > 0 && _tw > 0 && _th > 0)
            {
                x = x * _tw / _sw;
                y = y * _th / _sh;
            }
            // KeepCoordinates (y la geometría de la sala en Unplace): recortar al plano destino.
            x = Math.Max(0, _tw > 0 ? Math.Min(x, _tw) : x);
            y = Math.Max(0, _th > 0 ? Math.Min(y, _th) : y);
            return (x, y);
        }

        public PlanVertex Map(PlanVertex v)
        {
            var (x, y) = Map(v.X, v.Y);
            return new PlanVertex(x, y);
        }

        public (double X, double Y)? MapOrNull(double x, double y)
            => _policy == PlanElementPolicy.Unplace ? null : Map(x, y);
    }
}
