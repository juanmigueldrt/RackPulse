using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// ORC-238 · Instantáneas del plano y restauración transaccional para Deshacer/Rehacer del editor.
public sealed partial class SqliteWorkspaceCommandService
{
    /// <summary>Código de error cuando el plano cambió fuera del historial Deshacer/Rehacer.</summary>
    public const string PlanUndoConflictCode = "PlanUndoConflict";

    /// <inheritdoc />
    public Task<CommandResult<FloorPlanSnapshotDto>> CaptureFloorPlanSnapshotAsync(FloorId floorId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            return await _factory.ReadAsync(async (db, token) =>
            {
                // Una planta de otra organización se trata como inexistente.
                var exists = await db.Floors.ForOrganization(scope).AnyAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (!exists) return CommandResult<FloorPlanSnapshotDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);
                var snapshot = await ReadPlanSnapshotAsync(db, floorId, token).ConfigureAwait(false);
                return CommandResult<FloorPlanSnapshotDto>.Ok(snapshot);
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<FloorPlanSnapshotDto>> RestoreFloorPlanSnapshotAsync(
        FloorId floorId, FloorPlanSnapshotDto target, string expectedCurrentHash, string descriptionForActivity, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            // 1) Validación.
            if (target is null) return CommandGuard.Invalid<FloorPlanSnapshotDto>("Falta el estado del plano a restaurar.");
            if (target.FloorId != floorId) return CommandGuard.Invalid<FloorPlanSnapshotDto>("El estado a restaurar pertenece a otra planta.");
            if (string.IsNullOrWhiteSpace(expectedCurrentHash)) return CommandGuard.Invalid<FloorPlanSnapshotDto>("Falta la huella del estado actual.");

            // 2) Aislamiento por organización (explícito) antes de cualquier otra comprobación.
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var inScope = await _factory.ReadAsync(
                (db, token) => db.Floors.ForOrganization(scope).AnyAsync(f => f.Id == floorId.Value, token), ct).ConfigureAwait(false);
            if (!inScope) return CommandResult<FloorPlanSnapshotDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);

            // 3) Permiso de edición del plano.
            if (await _gate.CheckAsync<FloorPlanSnapshotDto>(Permission.EditRacks, "deshacer o rehacer cambios en esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;

            // B6: se compara la «huella de grafo» (ver GraphTopologyKey) antes y después de restaurar.
            var graphRelevant = false;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                // 4) Transacción atómica: cualquier retorno sin Commit (o excepción) deshace todo.
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                var floor = await db.Floors.ForOrganization(scope).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<FloorPlanSnapshotDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);

                // 5) El estado actual debe ser exactamente el esperado por el historial.
                var current = await ReadPlanSnapshotAsync(db, floorId, token).ConfigureAwait(false);
                var currentHash = FloorPlanSnapshotHasher.Compute(current);
                if (!string.Equals(currentHash, expectedCurrentHash, StringComparison.OrdinalIgnoreCase))
                    return CommandResult<FloorPlanSnapshotDto>.Fail(PlanUndoConflictCode, "El plano cambió fuera del historial; no se puede deshacer ni rehacer.", floorId.Value);

                // 6) Cambiar rosetas, asignaciones o cables exige además permiso de cableado.
                if (!string.Equals(CablingHash(current), CablingHash(target), StringComparison.Ordinal))
                {
                    if (await _gate.CheckAsync<FloorPlanSnapshotDto>(Permission.EditCabling, "deshacer o rehacer cambios de rosetas y cables", token, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } cablingDenied)
                        return cablingDenied;
                }

                // 7) Salas: actualizar, recrear con el mismo Id y quitar sobrantes. La DEFAULT nunca se toca.
                var rooms = await db.Rooms.Where(r => r.FloorId == floor.Id).ToListAsync(token).ConfigureAwait(false);
                var roomById = rooms.ToDictionary(r => r.Id);
                var targetRooms = (target.Rooms ?? Array.Empty<RoomSnapshotDto>()).Where(r => !r.IsDefault).ToList();
                var targetRoomIds = targetRooms.Select(r => r.Id.Value).ToHashSet();
                foreach (var tr in targetRooms)
                {
                    if (roomById.TryGetValue(tr.Id.Value, out var room))
                    {
                        if (room.IsDefault) continue;
                        ApplyRoom(room, tr);
                    }
                    else
                    {
                        // Un Id que exista en otra planta no se puede reutilizar.
                        if (await db.Rooms.AnyAsync(r => r.Id == tr.Id.Value, token).ConfigureAwait(false))
                            return CommandResult<FloorPlanSnapshotDto>.Fail(PlanUndoConflictCode, "La sala a recrear existe en otra planta.", tr.Id.Value);
                        var created = new RoomEntity { Id = tr.Id.Value, FloorId = floor.Id, IsDefault = false };
                        ApplyRoom(created, tr);
                        db.Rooms.Add(created);
                        roomById[created.Id] = created;
                    }
                }
                var roomsToRemove = rooms.Where(r => !r.IsDefault && !targetRoomIds.Contains(r.Id)).ToList();
                var removedRoomIds = roomsToRemove.Select(r => r.Id).ToHashSet();
                var validRoomIds = roomById.Keys.Where(id => !removedRoomIds.Contains(id)).ToHashSet();

                // 8) Racks: los del objetivo se colocan como estaban; los que sobran se retiran del plano.
                var targetRacks = (target.Racks ?? Array.Empty<RackPlanSnapshotDto>()).ToDictionary(r => r.RackId.Value);
                var rackIds = targetRacks.Keys.ToList();
                var racks = await db.Racks.Where(r => r.FloorId == floor.Id || rackIds.Contains(r.Id)).ToListAsync(token).ConfigureAwait(false);
                foreach (var rack in racks)
                {
                    if (targetRacks.TryGetValue(rack.Id, out var tr))
                    {
                        rack.FloorId = tr.FloorId?.Value;
                        rack.PlanX = tr.PlanX;
                        rack.PlanY = tr.PlanY;
                        rack.RotationDeg = tr.RotationDeg;
                        rack.RoomId = tr.RoomId is { } rid && validRoomIds.Contains(rid.Value) ? rid.Value : null;
                    }
                    else
                    {
                        rack.FloorId = null;
                        rack.PlanX = null;
                        rack.PlanY = null;
                        rack.RoomId = null;
                    }
                }

                // 9) Rosetas.
                var targetOutlets = (target.Outlets ?? Array.Empty<OutletPlanSnapshotDto>()).ToDictionary(o => o.OutletId.Value);
                var outletIds = targetOutlets.Keys.ToList();
                var outlets = await db.Outlets.Where(o => o.FloorId == floor.Id || outletIds.Contains(o.Id)).ToListAsync(token).ConfigureAwait(false);
                foreach (var outlet in outlets)
                {
                    if (targetOutlets.TryGetValue(outlet.Id, out var to))
                    {
                        outlet.FloorId = to.FloorId?.Value;
                        outlet.PlanX = to.PlanX;
                        outlet.PlanY = to.PlanY;
                        outlet.PinAngleDeg = to.PinAngleDeg;
                        outlet.RoomId = to.RoomId is { } rid && validRoomIds.Contains(rid.Value) ? rid.Value : null;
                    }
                    else
                    {
                        outlet.FloorId = null;
                        outlet.PlanX = null;
                        outlet.PlanY = null;
                        outlet.PinAngleDeg = null;
                        outlet.RoomId = null;
                    }
                }

                // 10) Asignaciones (solo posición).
                var targetAssignments = (target.Assignments ?? Array.Empty<AssignmentPlanSnapshotDto>()).ToDictionary(a => a.Id);
                var assignments = await db.PortAssignments.Where(a => a.FloorId == floor.Id).ToListAsync(token).ConfigureAwait(false);
                foreach (var assignment in assignments)
                {
                    if (!targetAssignments.TryGetValue(assignment.Id, out var ta)) continue;
                    assignment.PlanX = ta.PlanX;
                    assignment.PlanY = ta.PlanY;
                }

                // 10b) Mobiliario (ORC-268): actualizar/recrear por Id y quitar sobrantes, siempre antes de quitar salas.
                var furniture = await db.Furniture.Where(x => x.FloorId == floor.Id).ToListAsync(token).ConfigureAwait(false);
                var furnitureById = furniture.ToDictionary(x => x.Id);
                var targetFurniture = (target.Furniture ?? Array.Empty<FurniturePlanSnapshotDto>()).ToList();
                var targetFurnitureIds = targetFurniture.Select(x => x.Id.Value).ToHashSet();
                foreach (var tf in targetFurniture)
                {
                    if (!furnitureById.TryGetValue(tf.Id.Value, out var item))
                    {
                        if (await db.Furniture.AnyAsync(x => x.Id == tf.Id.Value, token).ConfigureAwait(false))
                            return CommandResult<FloorPlanSnapshotDto>.Fail(PlanUndoConflictCode, "El mueble a recrear existe en otra planta.", tf.Id.Value);
                        item = new FurnitureEntity { Id = tf.Id.Value, FloorId = floor.Id, CreatedAtUtc = DateTimeOffset.UtcNow };
                        db.Furniture.Add(item);
                    }
                    item.Kind = tf.Kind;
                    item.Label = tf.Label ?? string.Empty;
                    item.X = tf.X;
                    item.Y = tf.Y;
                    item.WidthPx = tf.WidthPx;
                    item.DepthPx = tf.DepthPx;
                    item.RotationDeg = tf.RotationDeg;
                    item.FlipX = tf.FlipX;
                    item.FlipY = tf.FlipY;
                    item.ZOrder = tf.ZOrder;
                    item.IsLocked = tf.IsLocked;
                    item.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    item.RoomId = tf.RoomId is { } frid && validRoomIds.Contains(frid.Value) ? frid.Value : null;
                }
                var furnitureToRemove = furniture.Where(x => !targetFurnitureIds.Contains(x.Id)).ToList();
                if (furnitureToRemove.Count > 0) db.Furniture.RemoveRange(furnitureToRemove);

                // 10c) Paredes: actualizar/recrear por Id y quitar sobrantes (no dependen de las salas).
                var walls = await db.FloorPlanWalls.Where(x => x.FloorId == floor.Id).ToListAsync(token).ConfigureAwait(false);
                var wallsById = walls.ToDictionary(x => x.Id);
                var targetWalls = (target.Walls ?? Array.Empty<WallPlanSnapshotDto>()).ToList();
                var targetWallIds = targetWalls.Select(x => x.Id.Value).ToHashSet();
                foreach (var tw in targetWalls)
                {
                    if (!wallsById.TryGetValue(tw.Id.Value, out var wall))
                    {
                        if (await db.FloorPlanWalls.AnyAsync(x => x.Id == tw.Id.Value, token).ConfigureAwait(false))
                            return CommandResult<FloorPlanSnapshotDto>.Fail(PlanUndoConflictCode, "La pared a recrear existe en otra planta.", tw.Id.Value);
                        wall = new FloorPlanWallEntity { Id = tw.Id.Value, FloorId = floor.Id, CreatedAtUtc = DateTimeOffset.UtcNow };
                        db.FloorPlanWalls.Add(wall);
                    }
                    wall.X1 = tw.X1;
                    wall.Y1 = tw.Y1;
                    wall.X2 = tw.X2;
                    wall.Y2 = tw.Y2;
                    wall.SweepDeg = tw.SweepDeg;
                    wall.ThicknessCm = tw.ThicknessCm;
                    wall.HeightM = tw.HeightM;
                    wall.Kind = tw.Kind;
                    wall.SortOrder = tw.SortOrder;
                    wall.Label = tw.Label ?? string.Empty;
                    wall.UpdatedAtUtc = DateTimeOffset.UtcNow;
                }
                var wallsToRemove = walls.Where(x => !targetWallIds.Contains(x.Id)).ToList();
                if (wallsToRemove.Count > 0) db.FloorPlanWalls.RemoveRange(wallsToRemove);

                // 11) Quitar las salas sobrantes después de recolocar racks y rosetas (evita que el SetNull de la FK pise valores).
                if (roomsToRemove.Count > 0) db.Rooms.RemoveRange(roomsToRemove);

                // 12) Tendidos de cable de esta planta (los de otras plantas nunca se tocan).
                var runs = await db.CableRuns.Where(c => c.FloorId == floor.Id).ToListAsync(token).ConfigureAwait(false);
                var runById = runs.ToDictionary(c => c.Id);
                var targetRuns = (target.CableRuns ?? Array.Empty<CableRunSnapshotDto>()).ToList();
                var targetRunIds = targetRuns.Select(c => c.Id.Value).ToHashSet();
                var refPortIds = targetRuns.Where(c => c.FromPortId is not null).Select(c => c.FromPortId!.Value.Value).Distinct().ToList();
                var existingPorts = refPortIds.Count == 0
                    ? new HashSet<Guid>()
                    : (await db.Ports.Where(p => refPortIds.Contains(p.Id)).Select(p => p.Id).ToListAsync(token).ConfigureAwait(false)).ToHashSet();
                var refOutletIds = targetRuns.Where(c => c.ToOutletId is not null).Select(c => c.ToOutletId!.Value.Value).Distinct().ToList();
                var existingOutlets = refOutletIds.Count == 0
                    ? new HashSet<Guid>()
                    : (await db.Outlets.Where(o => refOutletIds.Contains(o.Id)).Select(o => o.Id).ToListAsync(token).ConfigureAwait(false)).ToHashSet();
                foreach (var tc in targetRuns)
                {
                    if (!runById.TryGetValue(tc.Id.Value, out var run))
                    {
                        if (await db.CableRuns.AnyAsync(c => c.Id == tc.Id.Value, token).ConfigureAwait(false))
                            return CommandResult<FloorPlanSnapshotDto>.Fail(PlanUndoConflictCode, "El cable a recrear existe en otra planta.", tc.Id.Value);
                        run = new CableRunEntity { Id = tc.Id.Value, FloorId = floor.Id };
                        db.CableRuns.Add(run);
                    }
                    run.FromPortId = tc.FromPortId is { } fp && existingPorts.Contains(fp.Value) ? fp.Value : null;
                    run.ToOutletId = tc.ToOutletId is { } oid && existingOutlets.Contains(oid.Value) ? oid.Value : null;
                    run.Vertices = PlanGeometry.ToVertices(tc.Vertices ?? Array.Empty<PlanPoint>());
                    run.FirstBend = tc.FirstBend;
                    run.Label = tc.Label ?? string.Empty;
                    run.Category = string.IsNullOrWhiteSpace(tc.Category) ? "Cat6A" : tc.Category;
                    run.ColorTokenKey = tc.ColorTokenKey;
                    run.SortOrder = tc.SortOrder;
                }
                var runsToRemove = runs.Where(c => !targetRunIds.Contains(c.Id)).ToList();
                if (runsToRemove.Count > 0) db.CableRuns.RemoveRange(runsToRemove);

                await db.SaveChangesAsync(token).ConfigureAwait(false);

                // 13) Actividad.
                var description = string.IsNullOrWhiteSpace(descriptionForActivity) ? "Deshacer/Rehacer en el plano" : descriptionForActivity.Trim();
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings, description, floor.Name, ct: token).ConfigureAwait(false);

                // 14) Guardar, confirmar y devolver el estado verificado.
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                var restored = await ReadPlanSnapshotAsync(db, floorId, token).ConfigureAwait(false);
                graphRelevant = !string.Equals(GraphTopologyKey(current), GraphTopologyKey(restored), StringComparison.Ordinal);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<FloorPlanSnapshotDto>.Ok(restored);
            }, ct).ConfigureAwait(false);

            // 15) B6: el grafo se invalida solo si cambió algo que lee (nombres de sala, RoomId/planta de racks y rosetas,
            //     extremos de los CableRuns o su existencia); deshacer un movimiento puramente geométrico no lo recarga.
            if (result.Succeeded && graphRelevant) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <summary>Lee el estado del plano de una planta (sin seguimiento).</summary>
    private static async Task<FloorPlanSnapshotDto> ReadPlanSnapshotAsync(RackPulseDbContext db, FloorId floorId, CancellationToken ct)
    {
        var id = floorId.Value;
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var racks = await db.Racks.AsNoTracking().Where(r => r.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets.AsNoTracking().Where(o => o.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var assignments = await db.PortAssignments.AsNoTracking().Where(a => a.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var runs = await db.CableRuns.AsNoTracking().Where(c => c.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var furniture = await db.Furniture.AsNoTracking().Where(x => x.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var walls = await db.FloorPlanWalls.AsNoTracking().Where(x => x.FloorId == id).ToListAsync(ct).ConfigureAwait(false);

        return new FloorPlanSnapshotDto(
            floorId,
            rooms.OrderBy(r => r.Id).Select(r => new RoomSnapshotDto(
                new RoomId(r.Id), r.Name, r.Category, r.ShapeKind, PlanGeometry.ToPoints(r.Outline).ToArray(),
                r.SortOrder, r.IsDefault, r.ResponsiblePerson, r.Code ?? string.Empty, r.Notes ?? string.Empty)).ToArray(),
            racks.OrderBy(r => r.Id).Select(r => new RackPlanSnapshotDto(
                new RackId(r.Id), r.FloorId is { } f ? new FloorId(f) : null, r.PlanX, r.PlanY, r.RotationDeg,
                r.RoomId is { } rr ? new RoomId(rr) : null)).ToArray(),
            outlets.OrderBy(o => o.Id).Select(o => new OutletPlanSnapshotDto(
                new OutletId(o.Id), o.FloorId is { } f ? new FloorId(f) : null, o.PlanX, o.PlanY,
                o.RoomId is { } rr ? new RoomId(rr) : null, o.PinAngleDeg)).ToArray(),
            assignments.OrderBy(a => a.Id).Select(a => new AssignmentPlanSnapshotDto(a.Id, a.PlanX, a.PlanY)).ToArray(),
            runs.OrderBy(c => c.Id).Select(c => new CableRunSnapshotDto(
                new CableRunId(c.Id), c.FromPortId is { } p ? new PortId(p) : null, c.ToOutletId is { } o ? new OutletId(o) : null,
                PlanGeometry.ToPoints(c.Vertices).ToArray(), c.FirstBend, c.Label, c.Category, c.ColorTokenKey, c.SortOrder)).ToArray(),
            furniture.OrderBy(x => x.Id).Select(x => new FurniturePlanSnapshotDto(
                new FurnitureId(x.Id), x.RoomId is { } fr ? new RoomId(fr) : null, x.Kind, x.Label, x.X, x.Y, x.WidthPx, x.DepthPx,
                x.RotationDeg, x.FlipX, x.FlipY, x.ZOrder, x.IsLocked)).ToArray(),
            walls.OrderBy(x => x.Id).Select(x => new WallPlanSnapshotDto(
                new FloorPlanWallId(x.Id), x.X1, x.Y1, x.X2, x.Y2, x.SweepDeg, x.ThicknessCm, x.HeightM, x.Kind, x.SortOrder, x.Label)).ToArray());
    }

    private static void ApplyRoom(RoomEntity room, RoomSnapshotDto source)
    {
        room.Name = source.Name ?? string.Empty;
        room.Category = source.Category ?? string.Empty;
        room.ShapeKind = source.ShapeKind;
        room.Outline = PlanGeometry.ToVertices(source.Outline ?? Array.Empty<PlanPoint>());
        room.SortOrder = source.SortOrder;
        room.ResponsiblePerson = source.ResponsiblePerson;
        room.Code = source.Code ?? string.Empty;
        room.Notes = source.Notes ?? string.Empty;
    }

    /// <summary>
    /// OPT-B2 · B6: huella de lo que <c>SqliteTraceabilityGraphSource</c> (o una traza mostrada) puede ver de un plano:
    /// nombre de cada sala, planta y <c>RoomId</c> de racks y rosetas y, de cada tendido, su Id y sus extremos
    /// (<c>FromPortId</c>/<c>ToOutletId</c>). Excluye a propósito vértices, posiciones, giros y contornos (solo geometría).
    /// </summary>
    internal static string GraphTopologyKey(FloorPlanSnapshotDto s)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var r in (s.Rooms ?? Array.Empty<RoomSnapshotDto>()).OrderBy(r => r.Id.Value))
            sb.Append("R|").Append(r.Id.Value).Append('|').Append(r.Name).Append(';');
        foreach (var r in (s.Racks ?? Array.Empty<RackPlanSnapshotDto>()).OrderBy(r => r.RackId.Value))
            sb.Append("K|").Append(r.RackId.Value).Append('|').Append(r.FloorId?.Value).Append('|').Append(r.RoomId?.Value).Append(';');
        foreach (var o in (s.Outlets ?? Array.Empty<OutletPlanSnapshotDto>()).OrderBy(o => o.OutletId.Value))
            sb.Append("O|").Append(o.OutletId.Value).Append('|').Append(o.FloorId?.Value).Append('|').Append(o.RoomId?.Value).Append(';');
        foreach (var c in (s.CableRuns ?? Array.Empty<CableRunSnapshotDto>()).OrderBy(c => c.Id.Value))
            sb.Append("C|").Append(c.Id.Value).Append('|').Append(c.FromPortId?.Value).Append('|').Append(c.ToOutletId?.Value).Append(';');
        return sb.ToString();
    }

    /// <summary>Huella solo de rosetas, asignaciones y cables (decide si hace falta permiso de cableado).</summary>
    private static string CablingHash(FloorPlanSnapshotDto s)
        => FloorPlanSnapshotHasher.Compute(s with
        {
            Rooms = Array.Empty<RoomSnapshotDto>(),
            Racks = Array.Empty<RackPlanSnapshotDto>(),
            Furniture = Array.Empty<FurniturePlanSnapshotDto>(),
            Walls = Array.Empty<WallPlanSnapshotDto>(),
        });
}
