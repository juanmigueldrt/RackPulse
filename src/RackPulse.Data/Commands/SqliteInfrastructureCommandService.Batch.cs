using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>Operaciones en lote (ORC-270): eliminación y movimiento atómicos.</summary>
public sealed partial class SqliteInfrastructureCommandService
{
    // =============================================================================================
    // Eliminar en lote
    // =============================================================================================

    /// <inheritdoc />
    public Task<CommandResult<BatchDeleteResult>> DeleteDevicesBatchAsync(
        IReadOnlyCollection<DeviceId> deviceIds, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (deviceIds.Count == 0) return CommandResult<BatchDeleteResult>.Ok(new BatchDeleteResult(0, 0));
            if (await _gate.CheckAsync<BatchDeleteResult>(Permission.EditRacks, "desmontar equipos en lote", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;

            var ids = deviceIds.Select(d => d.Value).ToList();
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var scope = await OrganizationScope.ResolveAsync(_activeOrg, token).ConfigureAwait(false);
                var devices = await db.Devices
                    .AsNoTracking()
                    .Where(d => ids.Contains(d.Id))
                    .Select(d => new { d.Id, d.Name, d.PositionU, RackName = d.Rack!.Name,
                        OrgId = (Guid?)d.Rack.Floor!.Site!.OrganizationId })
                    .ToListAsync(token).ConfigureAwait(false);

                if (devices.Count != ids.Count)
                    return CommandResult<BatchDeleteResult>.Fail(CommandErrorCode.NotFound, "Uno o más equipos no existen.");

                if (devices.Any(d => d.OrgId.HasValue && d.OrgId.Value != scope.Id))
                    return CommandResult<BatchDeleteResult>.Fail(CommandErrorCode.NotFound, "Uno o más equipos no pertenecen a la organización activa.");

                var portIds = await db.Ports.Where(p => ids.Contains(p.DeviceId))
                    .Select(p => p.Id).ToListAsync(token).ConfigureAwait(false);
                var remote = await RemotePartnersAsync(db, portIds, token).ConfigureAwait(false);
                var connections = await CountConnectionsAsync(db, portIds, token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await db.Devices.Where(d => ids.Contains(d.Id)).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Rack,
                    $"{devices.Count} equipo(s) desmontados en lote" + (connections > 0 ? $" · {connections} conexión(es) eliminada(s)" : string.Empty),
                    string.Join(", ", devices.Select(d => d.Name).Take(5)), ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, remote, Array.Empty<Guid>(), token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<BatchDeleteResult>.Ok(new BatchDeleteResult(devices.Count, connections));
            }, ct).ConfigureAwait(false);

            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<BatchDeleteResult>> DeleteOutletsBatchAsync(
        IReadOnlyCollection<OutletId> outletIds, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (outletIds.Count == 0) return CommandResult<BatchDeleteResult>.Ok(new BatchDeleteResult(0, 0));
            if (await _gate.CheckAsync<BatchDeleteResult>(Permission.EditCabling, "eliminar rosetas en lote", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;

            var ids = outletIds.Select(o => o.Value).ToList();
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var scope = await OrganizationScope.ResolveAsync(_activeOrg, token).ConfigureAwait(false);
                var outlets = await db.Outlets.AsNoTracking()
                    .Where(o => ids.Contains(o.Id))
                    .Select(o => new { o.Id, o.Code,
                        OrgId = o.Room != null ? o.Room.Floor!.Site!.OrganizationId
                              : o.Floor != null ? (Guid?)o.Floor.Site!.OrganizationId
                              : (Guid?)null })
                    .ToListAsync(token).ConfigureAwait(false);

                if (outlets.Count != ids.Count)
                    return CommandResult<BatchDeleteResult>.Fail(CommandErrorCode.NotFound, "Una o más rosetas no existen.");

                if (outlets.Any(o => o.OrgId != null && o.OrgId != scope.Id))
                    return CommandResult<BatchDeleteResult>.Fail(CommandErrorCode.NotFound, "Una o más rosetas no pertenecen a la organización activa.");

                var panelPorts = await db.Connections
                    .Where(c => ids.Contains(c.ToOutletId!.Value) && c.FromPortId != null)
                    .Select(c => c.FromPortId!.Value).ToListAsync(token).ConfigureAwait(false);
                var connections = await db.Connections
                    .CountAsync(c => ids.Contains(c.ToOutletId!.Value) || ids.Contains(c.FromOutletId!.Value), token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await db.Outlets.Where(o => ids.Contains(o.Id)).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable,
                    $"{outlets.Count} roseta(s) eliminada(s) en lote" + (connections > 0 ? $" · {connections} conexión(es)" : string.Empty),
                    string.Join(", ", outlets.Select(o => o.Code).Take(5)), ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, panelPorts, Array.Empty<Guid>(), token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<BatchDeleteResult>.Ok(new BatchDeleteResult(outlets.Count, connections));
            }, ct).ConfigureAwait(false);

            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<BatchDeleteResult>> DeleteEndpointsBatchAsync(
        IReadOnlyCollection<EndpointId> endpointIds, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (endpointIds.Count == 0) return CommandResult<BatchDeleteResult>.Ok(new BatchDeleteResult(0, 0));
            if (await _gate.CheckAsync<BatchDeleteResult>(Permission.EditCabling, "eliminar equipos finales en lote", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;

            var ids = endpointIds.Select(e => e.Value).ToList();
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var endpoints = await db.Endpoints.AsNoTracking()
                    .Where(e => ids.Contains(e.Id))
                    .Select(e => new { e.Id, e.Name }).ToListAsync(token).ConfigureAwait(false);

                if (endpoints.Count != ids.Count)
                    return CommandResult<BatchDeleteResult>.Fail(CommandErrorCode.NotFound, "Uno o más equipos finales no existen.");

                var touchedOutlets = await db.Connections
                    .Where(c => c.Kind == ConnectionKind.UserDrop && ids.Contains(c.ToEndpointId!.Value) && c.FromOutletId != null)
                    .Select(c => c.FromOutletId!.Value).ToListAsync(token).ConfigureAwait(false);
                var connections = await db.Connections
                    .CountAsync(c => ids.Contains(c.ToEndpointId!.Value), token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await db.Endpoints.Where(e => ids.Contains(e.Id)).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable,
                    $"{endpoints.Count} equipo(s) final(es) eliminado(s) en lote",
                    string.Join(", ", endpoints.Select(e => e.Name).Take(5)), ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, Array.Empty<Guid>(), touchedOutlets, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<BatchDeleteResult>.Ok(new BatchDeleteResult(endpoints.Count, connections));
            }, ct).ConfigureAwait(false);

            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =============================================================================================
    // Mover en lote
    // =============================================================================================

    /// <inheritdoc />
    public Task<CommandResult<BatchMoveResult>> MoveDevicesToRackBatchAsync(
        IReadOnlyCollection<DeviceId> deviceIds, RackId targetRackId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (deviceIds.Count == 0) return CommandResult<BatchMoveResult>.Ok(new BatchMoveResult(0));
            if (await _gate.CheckAsync<BatchMoveResult>(Permission.EditRacks, "mover equipos en lote", ct,
                    ResourceScopeTarget.Of(targetRackId)).ConfigureAwait(false) is { } denied)
                return denied;

            var ids = deviceIds.Select(d => d.Value).ToList();
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == targetRackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult<BatchMoveResult>.NotFound("El rack destino no existe.", targetRackId.Value);

                var devices = await db.Devices.Where(d => ids.Contains(d.Id))
                    .OrderBy(d => d.HeightU) // colocar primero los pequeños
                    .ToListAsync(token).ConfigureAwait(false);

                if (devices.Count != ids.Count)
                    return CommandResult<BatchMoveResult>.Fail(CommandErrorCode.NotFound, "Uno o más equipos no existen.");

                // Ocupación actual del rack destino (excluyendo los equipos que vamos a mover).
                var occupied = await db.Devices
                    .Where(d => d.RackId == rack.Id && !ids.Contains(d.Id))
                    .Select(d => new { d.PositionU, d.HeightU }).ToListAsync(token).ConfigureAwait(false);

                var busySlots = new HashSet<int>();
                foreach (var od in occupied)
                    for (int u = od.PositionU; u < od.PositionU + od.HeightU; u++)
                        busySlots.Add(u);

                // Asignar posiciones U libres consecutivas.
                var assignments = new Dictionary<Guid, int>();
                int freeFrom = 1;
                foreach (var dev in devices)
                {
                    int pos = FindFreeU(busySlots, rack.HeightU, dev.HeightU, freeFrom);
                    if (pos < 0)
                        return CommandResult<BatchMoveResult>.Fail(CommandErrorCode.InvalidInput,
                            $"No hay espacio libre en el rack '{rack.Name}' para todos los equipos seleccionados.");
                    assignments[dev.Id] = pos;
                    for (int u = pos; u < pos + dev.HeightU; u++)
                        busySlots.Add(u);
                    freeFrom = pos; // siguiente búsqueda desde aquí para mantener agrupación
                }

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                foreach (var dev in devices)
                {
                    dev.RackId = rack.Id;
                    dev.PositionU = assignments[dev.Id];
                }
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"{devices.Count} equipo(s) movido(s) en lote al rack '{rack.Name}'",
                    rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<BatchMoveResult>.Ok(new BatchMoveResult(devices.Count));
            }, ct).ConfigureAwait(false);

            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<BatchMoveResult>> MoveOutletsBatchAsync(
        IReadOnlyCollection<OutletId> outletIds, RoomId targetRoomId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (outletIds.Count == 0) return CommandResult<BatchMoveResult>.Ok(new BatchMoveResult(0));
            if (await _gate.CheckAsync<BatchMoveResult>(Permission.EditCabling, "mover rosetas en lote", ct,
                    ResourceScopeTarget.Of(targetRoomId)).ConfigureAwait(false) is { } denied)
                return denied;

            var ids = outletIds.Select(o => o.Value).ToList();
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var room = await db.Rooms.Include(r => r.Floor).FirstOrDefaultAsync(r => r.Id == targetRoomId.Value, token).ConfigureAwait(false);
                if (room is null) return CommandResult<BatchMoveResult>.NotFound("La sala destino no existe.", targetRoomId.Value);

                var outlets = await db.Outlets.Where(o => ids.Contains(o.Id)).ToListAsync(token).ConfigureAwait(false);
                if (outlets.Count != ids.Count)
                    return CommandResult<BatchMoveResult>.Fail(CommandErrorCode.NotFound, "Una o más rosetas no existen.");

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                foreach (var outlet in outlets)
                {
                    outlet.RoomId = room.Id;
                    outlet.FloorId = room.FloorId;
                    // Retirar del plano anterior (coordenadas no son válidas en la nueva sala).
                    outlet.PlanX = null;
                    outlet.PlanY = null;
                }
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable,
                    $"{outlets.Count} roseta(s) movida(s) en lote a sala '{room.Name}'",
                    room.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<BatchMoveResult>.Ok(new BatchMoveResult(outlets.Count));
            }, ct).ConfigureAwait(false);

            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =============================================================================================
    // Helpers
    // =============================================================================================

    private static int FindFreeU(HashSet<int> busySlots, int rackHeight, int deviceHeight, int startHint)
    {
        for (int start = startHint; start <= rackHeight - deviceHeight + 1; start++)
        {
            bool fits = true;
            for (int u = start; u < start + deviceHeight; u++)
            {
                if (busySlots.Contains(u)) { fits = false; break; }
            }
            if (fits) return start;
        }
        // Retry from U=1 if startHint > 1.
        if (startHint > 1)
        {
            for (int start = 1; start < startHint; start++)
            {
                bool fits = true;
                for (int u = start; u < start + deviceHeight; u++)
                {
                    if (busySlots.Contains(u)) { fits = false; break; }
                }
                if (fits) return start;
            }
        }
        return -1;
    }
}
