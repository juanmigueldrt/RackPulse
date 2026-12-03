using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Security;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Hierarchy;

// ORC-255 — rack → sala, roseta → sala, equipo → rack/U y proyecto → organización.
public sealed partial class SqliteHierarchyMoveService
{
    private static readonly Guid DefaultOrg = RackPulse.Contracts.Organizations.OrganizationDefaults.DefaultOrganizationGuid;

    private static CommandResult<HierarchyMoveResultDto> CrossOrg(string what, Guid id)
        => CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.CrossOrganization,
            $"{what}: origen y destino pertenecen a organizaciones distintas. Mueve el local entero o elige un destino de la misma organización.", id);

    private static async Task<Guid> OrgOfFloorAsync(RackPulseDbContext db, Guid floorId, CancellationToken ct)
        => await db.Floors.AsNoTracking().Where(f => f.Id == floorId).Select(f => f.Site!.OrganizationId).FirstOrDefaultAsync(ct).ConfigureAwait(false);

    private static async Task<Guid> OrgOfRackAsync(RackPulseDbContext db, RackEntity rack, CancellationToken ct)
        => rack.FloorId is { } f ? await OrgOfFloorAsync(db, f, ct).ConfigureAwait(false) : rack.OrganizationId ?? DefaultOrg;

    private async Task<bool> InActiveOrgAsync(Guid organizationId, CancellationToken ct)
        => (await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false)).Id == organizationId;

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveRackToRoomAsync(RackId rackId, RoomId targetRoomId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover este rack", ct, ResourceScopeTarget.Of(rackId), ResourceScopeTarget.Of(targetRoomId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El rack no existe.", rackId.Value);
                var room = await db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == targetRoomId.Value, token).ConfigureAwait(false);
                if (room is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La sala destino no existe.", targetRoomId.Value);

                var sourceOrg = await OrgOfRackAsync(db, rack, token).ConfigureAwait(false);
                if (!await InActiveOrgAsync(sourceOrg, token).ConfigureAwait(false))
                    return CommandResult<HierarchyMoveResultDto>.NotFound("El rack no existe en la organización activa.", rackId.Value);
                var targetOrg = await OrgOfFloorAsync(db, room.FloorId, token).ConfigureAwait(false);
                if (targetOrg != sourceOrg) return CrossOrg($"Rack '{rack.Name}'", rack.Id);
                if (rack.RoomId == room.Id && rack.FloorId == room.FloorId)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent, $"El rack '{rack.Name}' ya está en esa sala.", rack.Id);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var fromFloor = rack.FloorId;
                var floorChanged = fromFloor != room.FloorId;
                var runsRemoved = 0;
                var assignments = 0;
                var unplaced = 0;
                if (floorChanged)
                {
                    if (rack.PlanX is not null) unplaced = 1;
                    rack.PlanX = rack.PlanY = null;
                    if (fromFloor is { } oldFloor)
                    {
                        var portIds = await db.Ports.Where(p => p.Device!.RackId == rack.Id).Select(p => p.Id).ToListAsync(token).ConfigureAwait(false);
                        var runs = await db.CableRuns.Where(c => c.FloorId == oldFloor && c.FromPortId != null && portIds.Contains(c.FromPortId.Value)).ToListAsync(token).ConfigureAwait(false);
                        db.CableRuns.RemoveRange(runs);
                        runsRemoved = runs.Count;
                        var moved = await db.PortAssignments.Where(a => a.FloorId == oldFloor && a.PortId != null && portIds.Contains(a.PortId.Value)).ToListAsync(token).ConfigureAwait(false);
                        foreach (var a in moved) { a.FloorId = room.FloorId; a.PlanX = a.PlanY = null; }
                        assignments = moved.Count;
                    }
                }
                rack.FloorId = room.FloorId;
                rack.RoomId = room.Id;
                if (rack.OrganizationId is not null) rack.OrganizationId = targetOrg;

                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.RackToRoom, rack.Id, fromFloor ?? Guid.Empty, room.Id, 1, 0, 0, runsRemoved, assignments, unplaced, true);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"Rack movido: {rack.Name} → sala '{room.Name}'{(floorChanged ? " (otra planta; posición en plano limpiada)" : string.Empty)}. {Impact(dto)}", rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveOutletToRoomAsync(OutletId outletId, RoomId targetRoomId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover esta roseta", ct, ResourceScopeTarget.Of(outletId), ResourceScopeTarget.Of(targetRoomId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var outlet = await db.Outlets.FirstOrDefaultAsync(o => o.Id == outletId.Value, token).ConfigureAwait(false);
                if (outlet is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La roseta no existe.", outletId.Value);
                var room = await db.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == targetRoomId.Value, token).ConfigureAwait(false);
                if (room is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La sala destino no existe.", targetRoomId.Value);

                var sourceOrg = outlet.FloorId is { } f ? await OrgOfFloorAsync(db, f, token).ConfigureAwait(false) : DefaultOrg;
                if (!await InActiveOrgAsync(sourceOrg, token).ConfigureAwait(false))
                    return CommandResult<HierarchyMoveResultDto>.NotFound("La roseta no existe en la organización activa.", outletId.Value);
                if (await OrgOfFloorAsync(db, room.FloorId, token).ConfigureAwait(false) != sourceOrg) return CrossOrg($"Roseta '{outlet.Code}'", outlet.Id);
                if (outlet.RoomId == room.Id && outlet.FloorId == room.FloorId)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent, $"La roseta '{outlet.Code}' ya está en esa sala.", outlet.Id);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var fromFloor = outlet.FloorId;
                var floorChanged = fromFloor != room.FloorId;
                var runsRemoved = 0;
                var assignments = 0;
                var unplaced = 0;
                if (floorChanged)
                {
                    if (outlet.PlanX is not null) unplaced = 1;
                    outlet.PlanX = outlet.PlanY = null;
                    outlet.PinAngleDeg = null;
                    if (fromFloor is { } oldFloor)
                    {
                        var runs = await db.CableRuns.Where(c => c.FloorId == oldFloor && c.ToOutletId == outlet.Id).ToListAsync(token).ConfigureAwait(false);
                        db.CableRuns.RemoveRange(runs);
                        runsRemoved = runs.Count;
                        var moved = await db.PortAssignments.Where(a => a.FloorId == oldFloor && a.OutletId == outlet.Id).ToListAsync(token).ConfigureAwait(false);
                        foreach (var a in moved) { a.FloorId = room.FloorId; a.PlanX = a.PlanY = null; }
                        assignments = moved.Count;
                    }
                }
                outlet.FloorId = room.FloorId;
                outlet.RoomId = room.Id;

                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.OutletToRoom, outlet.Id, fromFloor ?? Guid.Empty, room.Id, 0, 1, 0, runsRemoved, assignments, unplaced, true);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"Roseta movida: {outlet.Code} → sala '{room.Name}'{(floorChanged ? " (otra planta; posición en plano limpiada)" : string.Empty)}. {Impact(dto)}", outlet.Code, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveDeviceToRackAsync(DeviceId deviceId, RackId targetRackId, int targetStartU, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.EditRacks, "mover este equipo", ct, ResourceScopeTarget.Of(deviceId), ResourceScopeTarget.Of(targetRackId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId.Value, token).ConfigureAwait(false);
                if (device is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El equipo no existe.", deviceId.Value);
                var source = await db.Racks.AsNoTracking().FirstAsync(r => r.Id == device.RackId, token).ConfigureAwait(false);
                var target = await db.Racks.AsNoTracking().FirstOrDefaultAsync(r => r.Id == targetRackId.Value, token).ConfigureAwait(false);
                if (target is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El rack destino no existe.", targetRackId.Value);

                var sourceOrg = await OrgOfRackAsync(db, source, token).ConfigureAwait(false);
                if (!await InActiveOrgAsync(sourceOrg, token).ConfigureAwait(false))
                    return CommandResult<HierarchyMoveResultDto>.NotFound("El equipo no existe en la organización activa.", deviceId.Value);
                if (await OrgOfRackAsync(db, target, token).ConfigureAwait(false) != sourceOrg) return CrossOrg($"Equipo '{device.Name}'", device.Id);
                if (source.Id == target.Id && device.PositionU == targetStartU)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent, $"El equipo '{device.Name}' ya está en U{targetStartU} de ese rack.", device.Id);

                var top = targetStartU + Math.Max(1, device.HeightU) - 1;
                if (targetStartU < 1 || top > target.HeightU)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.OutOfRackRange,
                        $"'{device.Name}' ocupa {device.HeightU}U desde U{targetStartU} (hasta U{top}) y el rack '{target.Name}' tiene {target.HeightU}U.", device.Id);

                var neighbours = await db.Devices.AsNoTracking().Where(d => d.RackId == target.Id && d.Id != device.Id)
                    .Select(d => new { d.Name, d.PositionU, d.HeightU }).ToListAsync(token).ConfigureAwait(false);
                if (neighbours.FirstOrDefault(n => targetStartU <= n.PositionU + Math.Max(1, n.HeightU) - 1 && n.PositionU <= top) is { } clash)
                    return CommandGuard.Conflict<HierarchyMoveResultDto>(
                        $"U{targetStartU}–U{top} del rack '{target.Name}' colisiona con '{clash.Name}' (U{clash.PositionU}–U{clash.PositionU + Math.Max(1, clash.HeightU) - 1}).", device.Id);
                if (source.Id != target.Id && neighbours.Any(n => string.Equals(n.Name, device.Name, StringComparison.OrdinalIgnoreCase)))
                    return CommandGuard.Conflict<HierarchyMoveResultDto>($"El rack '{target.Name}' ya tiene un equipo llamado '{device.Name}'.", device.Id);

                var fromU = device.PositionU;
                device.RackId = target.Id;
                device.PositionU = targetStartU;
                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.DeviceToRack, device.Id, source.Id, target.Id, 1, 0, 0, 0, 0, 0, true);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"{device.Name} movido: {source.Name} U{fromU} → {target.Name} U{targetStartU}", target.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveProjectToOrganizationAsync(ProjectId projectId, OrganizationId targetOrganizationId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<HierarchyMoveResultDto>(Permission.ManageUsers, "mover proyectos entre organizaciones", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var project = await db.Projects.ForOrganization(scope).Include(p => p.Sites).Include(p => p.Racks)
                    .FirstOrDefaultAsync(p => p.Id == projectId.Value, token).ConfigureAwait(false);
                if (project is null) return CommandResult<HierarchyMoveResultDto>.NotFound("El proyecto no existe en la organización activa.", projectId.Value);
                var from = project.OrganizationId ?? DefaultOrg;
                if (from == targetOrganizationId.Value)
                    return CommandResult<HierarchyMoveResultDto>.Fail(HierarchyMoveErrorCode.SameParent, $"El proyecto '{project.Name}' ya pertenece a esa organización.", project.Id);
                var target = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == targetOrganizationId.Value, token).ConfigureAwait(false);
                if (target is null) return CommandResult<HierarchyMoveResultDto>.NotFound("La organización destino no existe.", targetOrganizationId.Value);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var siteOrgs = await db.Sites.AsNoTracking().Select(s => new { s.Id, s.OrganizationId }).ToDictionaryAsync(s => s.Id, s => s.OrganizationId, token).ConfigureAwait(false);
                var foreignSites = project.Sites.Where(l => siteOrgs.GetValueOrDefault(l.SiteId) != target.Id).ToList();
                var rackIds = project.Racks.Select(l => l.RackId).ToList();
                var racks = await db.Racks.AsNoTracking().Where(r => rackIds.Contains(r.Id)).ToListAsync(token).ConfigureAwait(false);
                var foreignRacks = new List<ProjectRackEntity>();
                foreach (var link in project.Racks)
                {
                    var rack = racks.FirstOrDefault(r => r.Id == link.RackId);
                    if (rack is null || await OrgOfRackAsync(db, rack, token).ConfigureAwait(false) != target.Id) foreignRacks.Add(link);
                }
                foreach (var l in foreignSites) project.Sites.Remove(l);
                foreach (var l in foreignRacks) project.Racks.Remove(l);
                db.ProjectSites.RemoveRange(foreignSites);
                db.ProjectRacks.RemoveRange(foreignRacks);
                project.OrganizationId = target.Id;

                var removed = foreignSites.Count + foreignRacks.Count;
                var dto = new HierarchyMoveResultDto(HierarchyMoveKind.ProjectToOrganization, project.Id, from, target.Id, foreignRacks.Count, 0, 0, 0, 0, removed, true);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Proyecto movido de organización: {project.Name} → {target.Name}" + (removed == 0 ? "." : $" ({foreignSites.Count} local(es) y {foreignRacks.Count} rack(s) desvinculados)."),
                    project.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<HierarchyMoveResultDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) WorkspaceDataVersion.Bump();
            return result;
        });
}
