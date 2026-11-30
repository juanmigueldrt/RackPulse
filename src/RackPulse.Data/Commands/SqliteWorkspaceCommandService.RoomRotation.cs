using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Geometry;
using RackPulse.Data.Entities;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// ORC-234 · Giro libre de salas (una o varias) con sus racks, rosetas, asignaciones y cables.
public sealed partial class SqliteWorkspaceCommandService
{
    /// <inheritdoc />
    public Task<CommandResult<RoomRotationResultDto>> RotateRoomsAsync(FloorId floorId, RoomRotationDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            // 1) Validación de la petición.
            if (draft is null) return CommandGuard.Invalid<RoomRotationResultDto>("Falta la petición de giro.");
            if (draft.RoomIds is null || draft.RoomIds.Count == 0)
                return CommandGuard.Invalid<RoomRotationResultDto>("Selecciona al menos una sala para girar.");
            if (!double.IsFinite(draft.AngleDeg))
                return CommandGuard.Invalid<RoomRotationResultDto>("El ángulo de giro debe ser un número finito.");
            if (draft.Pivot is { } requestedPivot && !PlanCoordinates.IsValid(requestedPivot))
                return CommandGuard.Invalid<RoomRotationResultDto>("El pivote del giro no es una coordenada válida.");

            // 2) Ángulo normalizado a (-180, 180].
            var deg = RoomRotationMath.NormalizeSigned(draft.AngleDeg);
            var requested = draft.RoomIds.Select(r => r.Value).Distinct().ToArray();

            // 3) Permiso de edición sobre la planta y cada sala.
            var targets = new List<ResourceScopeTarget?> { ResourceScopeTarget.Of(floorId) };
            targets.AddRange(requested.Select(id => (ResourceScopeTarget?)ResourceScopeTarget.Of(new RoomId(id))));
            if (await _gate.CheckAsync<RoomRotationResultDto>(Permission.EditRacks, "girar las salas de esta planta", ct, targets.ToArray()).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                // 4) Transacción atómica: cualquier retorno sin Commit deshace todo.
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                // 5) Planta y salas.
                var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<RoomRotationResultDto>.NotFound("La planta no existe.", floorId.Value);
                var allRooms = await db.Rooms.Where(r => r.FloorId == floor.Id).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                var byId = allRooms.ToDictionary(r => r.Id);
                foreach (var id in requested)
                {
                    if (!byId.ContainsKey(id)) return CommandResult<RoomRotationResultDto>.NotFound("La sala no existe en esta planta.", id);
                }

                // 6) Solo salas con contorno (la DEFAULT no se gira).
                var requestedSet = requested.ToHashSet();
                var selected = allRooms.Where(r => requestedSet.Contains(r.Id) && !r.IsDefault && r.Outline.Count >= 3).ToList();
                if (selected.Count == 0)
                    return CommandGuard.Invalid<RoomRotationResultDto>("La sala DEFAULT no tiene contorno y no se puede girar.");
                var selectedDtos = selected.Select(r => ToDto(r, floor.ResponsiblePerson)).ToArray();

                // 7) Giro nulo: nada que hacer.
                var pivot = draft.Pivot ?? RoomRotationMath.GroupPivot(selectedDtos);
                if (Math.Abs(deg) < RoomRotationMath.AngleEpsilon)
                {
                    return CommandResult<RoomRotationResultDto>.Ok(new RoomRotationResultDto(
                        floorId, 0, pivot, selectedDtos, 0, 0, 0, 0, Array.Empty<RoomId>(), null));
                }

                // 8–9) Contornos girados y validados.
                var selectedIds = selected.Select(r => r.Id).ToHashSet();
                var rotatedOutlines = new Dictionary<Guid, IReadOnlyList<PlanPoint>>();
                foreach (var room in selected)
                {
                    var rotated = RoomRotationMath.RotatePolygon(PlanGeometry.ToPoints(room.Outline), pivot, deg);
                    if (!PlanCoordinates.AreValid(rotated))
                        return CommandGuard.Invalid<RoomRotationResultDto>($"Al girar «{room.Name}» quedaría fuera de las coordenadas válidas del plano.", room.Id);
                    if (!RoomGeometryHelper.IsSimplePolygon(rotated))
                        return CommandGuard.Invalid<RoomRotationResultDto>($"El contorno girado de «{room.Name}» no es un polígono simple.", room.Id);
                    rotatedOutlines[room.Id] = rotated;
                }

                // 10) Solapes con salas no seleccionadas.
                var unselectedRooms = allRooms.Where(r => !selectedIds.Contains(r.Id) && !r.IsDefault && r.Outline.Count >= 3).ToList();
                var unselectedDtos = unselectedRooms.Select(r => ToDto(r)).ToArray();
                var issues = new List<TopologyIssue>();
                var overlapping = new List<RoomId>();
                foreach (var room in selected)
                {
                    foreach (var o in RoomGeometryHelper.FindOverlaps(rotatedOutlines[room.Id], unselectedDtos))
                    {
                        var message = $"«{room.Name}» girada se solapa con «{o.Name}».";
                        issues.Add(draft.RejectOverlaps
                            ? TopologyIssue.Error(RoomOverlapCode, message, room.Id, o.Id.Value)
                            : TopologyIssue.Warning(RoomOverlapCode, message, room.Id, o.Id.Value));
                        if (!overlapping.Contains(o.Id)) overlapping.Add(o.Id);
                    }
                }
                if (draft.RejectOverlaps && issues.Count > 0)
                    return CommandResult<RoomRotationResultDto>.Fail(new TopologyValidationResult(issues));

                // 11) Elementos contenidos (pertenencia con los contornos ORIGINALES).
                var selOutlines = selected.Select(r => new RotationOutline(r.Id, PlanGeometry.ToPoints(r.Outline))).ToArray();
                var unselOutlines = unselectedRooms.Select(r => new RotationOutline(r.Id, PlanGeometry.ToPoints(r.Outline))).ToArray();
                bool Member(double x, double y, Guid? roomId) => RoomRotationPlanner.IsMember(new PlanPoint(x, y), roomId, selOutlines, unselOutlines);

                var racks = await db.Racks.Where(r => r.FloorId == floor.Id && r.PlanX != null && r.PlanY != null).ToListAsync(token).ConfigureAwait(false);
                var rackUpdates = new List<(RackEntity Rack, PlanPoint Position, double Rotation)>();
                foreach (var rack in racks)
                {
                    if (!Member(rack.PlanX!.Value, rack.PlanY!.Value, rack.RoomId)) continue;
                    var p = RoomRotationMath.RotatePoint(new PlanPoint(rack.PlanX.Value, rack.PlanY.Value), pivot, deg);
                    if (!PlanCoordinates.IsValid(p))
                        return CommandGuard.Invalid<RoomRotationResultDto>($"Al girar, el rack «{rack.Name}» quedaría fuera de las coordenadas válidas.", rack.Id);
                    rackUpdates.Add((rack, p, RoomRotationMath.RackOrientationAfter(rack.RotationDeg, deg)));
                }
                var movedRackIds = rackUpdates.Select(u => u.Rack.Id).ToHashSet();

                var outlets = await db.Outlets.Where(o => o.FloorId == floor.Id && o.PlanX != null && o.PlanY != null).ToListAsync(token).ConfigureAwait(false);
                var outletUpdates = new List<(OutletEntity Outlet, PlanPoint Position)>();
                foreach (var outlet in outlets)
                {
                    if (!Member(outlet.PlanX!.Value, outlet.PlanY!.Value, outlet.RoomId)) continue;
                    var p = RoomRotationMath.RotatePoint(new PlanPoint(outlet.PlanX.Value, outlet.PlanY.Value), pivot, deg);
                    if (!PlanCoordinates.IsValid(p))
                        return CommandGuard.Invalid<RoomRotationResultDto>($"Al girar, la roseta «{outlet.Code}» quedaría fuera de las coordenadas válidas.", outlet.Id);
                    outletUpdates.Add((outlet, p));
                }
                var placedOutletIds = outlets.Select(o => o.Id).ToHashSet();
                var movedOutletIds = outletUpdates.Select(u => u.Outlet.Id).ToHashSet();

                var assignments = await db.PortAssignments.Where(a => a.FloorId == floor.Id && a.PlanX != null && a.PlanY != null).ToListAsync(token).ConfigureAwait(false);
                var assignmentUpdates = new List<(PortAssignmentEntity Assignment, PlanPoint Position)>();
                foreach (var assignment in assignments)
                {
                    if (!Member(assignment.PlanX!.Value, assignment.PlanY!.Value, null)) continue;
                    var p = RoomRotationMath.RotatePoint(new PlanPoint(assignment.PlanX.Value, assignment.PlanY.Value), pivot, deg);
                    if (!PlanCoordinates.IsValid(p))
                        return CommandGuard.Invalid<RoomRotationResultDto>($"Al girar, la asignación «{assignment.Label}» quedaría fuera de las coordenadas válidas.", assignment.Id);
                    assignmentUpdates.Add((assignment, p));
                }

                var runs = await db.CableRuns.Where(c => c.FloorId == floor.Id).ToListAsync(token).ConfigureAwait(false);
                var portIds = runs.Where(c => c.FromPortId != null).Select(c => c.FromPortId!.Value).Distinct().ToList();
                var portRack = portIds.Count == 0
                    ? new Dictionary<Guid, Guid>()
                    : await db.Ports.AsNoTracking().Where(p => portIds.Contains(p.Id))
                        .Select(p => new { p.Id, p.Device!.RackId }).ToDictionaryAsync(p => p.Id, p => p.RackId, token).ConfigureAwait(false);
                var placedRackIds = racks.Select(r => r.Id).ToHashSet();
                var runUpdates = new List<(CableRunEntity Run, IReadOnlyList<PlanPoint> Vertices, CableBendOrder Bend)>();
                foreach (var run in runs)
                {
                    if (run.Vertices.Count == 0) continue;
                    var vertices = PlanGeometry.ToPoints(run.Vertices);
                    // Origen: el rack del puerto si está colocado en esta planta; si no, la geometría del primer vértice.
                    var startMoved = run.FromPortId is { } port && portRack.TryGetValue(port, out var rackId) && placedRackIds.Contains(rackId)
                        ? movedRackIds.Contains(rackId)
                        : Member(vertices[0].X, vertices[0].Y, null);
                    // Destino: la roseta si está colocada en esta planta; si no, la geometría del último vértice.
                    var endMoved = run.ToOutletId is { } outletId && placedOutletIds.Contains(outletId)
                        ? movedOutletIds.Contains(outletId)
                        : Member(vertices[^1].X, vertices[^1].Y, null);
                    if (!startMoved && !endMoved) continue;
                    var rerouted = RoomRotationPlanner.RerouteCable(vertices, run.FirstBend, startMoved, endMoved, pivot, deg, out var bend);
                    if (!CableRouteBuilder.IsOrthogonal(rerouted, out _) || !PlanCoordinates.AreValid(rerouted))
                        return CommandGuard.Invalid<RoomRotationResultDto>($"No se pudo recalcular el cable «{run.Label}» de forma ortogonal.", run.Id);
                    runUpdates.Add((run, rerouted, bend));
                }

                // 12) Mover rosetas, asignaciones o cables exige además permiso de cableado (si no, rollback completo).
                if (outletUpdates.Count > 0 || assignmentUpdates.Count > 0 || runUpdates.Count > 0)
                {
                    if (await _gate.CheckAsync<RoomRotationResultDto>(Permission.EditCabling, "mover rosetas y cables al girar salas", token, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } cablingDenied)
                        return cablingDenied;
                }

                // 13) Aplicar.
                foreach (var room in selected)
                {
                    var rotated = rotatedOutlines[room.Id];
                    room.Outline = PlanGeometry.ToVertices(rotated);
                    room.ShapeKind = RoomGeometryHelper.ShapeOf(rotated);
                }
                foreach (var (rack, p, rotation) in rackUpdates)
                {
                    rack.PlanX = p.X;
                    rack.PlanY = p.Y;
                    rack.RotationDeg = rotation;
                }
                foreach (var (outlet, p) in outletUpdates)
                {
                    outlet.PlanX = p.X;
                    outlet.PlanY = p.Y;
                }
                foreach (var (assignment, p) in assignmentUpdates)
                {
                    assignment.PlanX = p.X;
                    assignment.PlanY = p.Y;
                }
                foreach (var (run, vertices, bend) in runUpdates)
                {
                    run.Vertices = PlanGeometry.ToVertices(vertices);
                    run.FirstBend = bend;
                }
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                // 14) Reasignación opcional.
                RoomReassignmentDto? reassignment = null;
                if (draft.ReassignElements)
                    reassignment = await RoomAssignment.ReassignAsync(db, floor.Id, RoomReassignMode.All, token).ConfigureAwait(false);

                // 15) Actividad.
                var names = string.Join(", ", selected.Select(r => r.Name));
                var degText = deg.ToString("+0.#;-0.#", CultureInfo.InvariantCulture);
                var pivotText = string.Create(CultureInfo.InvariantCulture, $"({pivot.X:0}, {pivot.Y:0})");
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Salas giradas {degText}° sobre {pivotText}: {names} · {rackUpdates.Count} rack(s), {outletUpdates.Count} roseta(s), {runUpdates.Count} cable(s) recalculado(s)",
                    floor.Name, ct: token).ConfigureAwait(false);

                // 16) Guardar y confirmar.
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);

                var dto = new RoomRotationResultDto(
                    floorId, deg, pivot, selected.Select(r => ToDto(r, floor.ResponsiblePerson)).ToArray(),
                    rackUpdates.Count, outletUpdates.Count, assignmentUpdates.Count, runUpdates.Count,
                    overlapping.ToArray(), reassignment);
                return CommandResult<RoomRotationResultDto>.Ok(dto, issues.Count > 0 ? new TopologyValidationResult(issues) : null);
            }, ct).ConfigureAwait(false);

            // 17) El grafo de trazabilidad se reconstruye en el siguiente acceso.
            // B6: girar solo el contorno de salas vacías (sin racks, rosetas, asignaciones ni cables movidos y sin
            // reasignación de RoomId) no cambia nada leído por el grafo → solo WorkspaceDataVersion. Si se movió algún
            // elemento, se recalculó algún cable o la reasignación cambió algún RoomId, se invalida (criterio conservador).
            if (result.Succeeded && result.Value is { AngleDeg: not 0 } rotationResult)
            {
                var rotationReassigned = rotationResult.Reassignment is { } rotationReassign ? rotationReassign.RacksReassigned + rotationReassign.OutletsReassigned : 0;
                if (rotationResult.RacksMoved + rotationResult.OutletsMoved + rotationResult.AssignmentsMoved + rotationResult.CableRunsRerouted + rotationReassigned > 0) InvalidateGraph();
                else NotifyDataChanged();
            }
            return result;
        });
}
