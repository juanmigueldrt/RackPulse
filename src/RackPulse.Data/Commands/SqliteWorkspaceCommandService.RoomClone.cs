using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Geometry;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// ORC-237 · Copiar / duplicar salas (solo geometría y metadatos; nunca racks, rosetas, equipos ni cables).
public sealed partial class SqliteWorkspaceCommandService
{
    /// <inheritdoc />
    public Task<CommandResult<RoomCloneResultDto>> CloneRoomsAsync(FloorId floorId, RoomCloneDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            // 1) Validación de la petición (pura, antes de tocar la base de datos).
            if (draft is null) return CommandGuard.Invalid<RoomCloneResultDto>("Falta la petición de duplicado.");
            if (draft.Items is null || draft.Items.Count == 0)
                return CommandGuard.Invalid<RoomCloneResultDto>("Selecciona al menos una sala para duplicar.");
            for (var i = 0; i < draft.Items.Count; i++)
            {
                var item = draft.Items[i];
                var label = $"La copia {i + 1}";
                if (item is null) return CommandGuard.Invalid<RoomCloneResultDto>($"{label} está vacía.");
                if (RoomCloneNaming.IsReserved(item.BaseName))
                    return CommandGuard.Invalid<RoomCloneResultDto>("La sala DEFAULT no se puede duplicar.");
                if (item.Outline is null || item.Outline.Count < 3)
                    return CommandGuard.Invalid<RoomCloneResultDto>($"{label} necesita un contorno de al menos 3 vértices.");
                if (!PlanCoordinates.AreValid(item.Outline))
                    return CommandGuard.Invalid<RoomCloneResultDto>($"{label} queda fuera de las coordenadas válidas del plano.");
                if (!RoomGeometryHelper.IsSimplePolygon(item.Outline))
                    return CommandGuard.Invalid<RoomCloneResultDto>($"El contorno de {label.ToLowerInvariant()} no es un polígono simple.");
            }

            // 2) Permiso de edición sobre la planta y las salas de origen (incluye el aislamiento por organización).
            var sourceIds = draft.Items.Where(i => i.SourceRoomId is not null).Select(i => i.SourceRoomId!.Value.Value).Distinct().ToArray();
            var targets = new List<ResourceScopeTarget?> { ResourceScopeTarget.Of(floorId) };
            targets.AddRange(sourceIds.Select(id => (ResourceScopeTarget?)ResourceScopeTarget.Of(new RoomId(id))));
            if (await _gate.CheckAsync<RoomCloneResultDto>(Permission.EditRacks, "duplicar salas en esta planta", ct, targets.ToArray()).ConfigureAwait(false) is { } denied)
                return denied;

            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                // 3) Transacción atómica: cualquier retorno sin Commit deshace todo.
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                // Una planta de otra organización se trata como inexistente (no se revela ni se modifica).
                var floor = await db.Floors.ForOrganization(scope).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<RoomCloneResultDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);
                var allRooms = await db.Rooms.Where(r => r.FloorId == floor.Id).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                var byId = allRooms.ToDictionary(r => r.Id);

                // 4) Salas de origen: deben estar en la planta y no ser la DEFAULT.
                foreach (var id in sourceIds)
                {
                    if (!byId.TryGetValue(id, out var source))
                        return CommandResult<RoomCloneResultDto>.NotFound("La sala de origen no existe en esta planta.", id);
                    if (source.IsDefault || RoomCloneNaming.IsReserved(source.Name))
                        return CommandGuard.Invalid<RoomCloneResultDto>("La sala DEFAULT no se puede duplicar.", id);
                }

                // 5) Solapes contra las salas existentes y entre las propias copias.
                var existingDtos = allRooms.Where(r => !r.IsDefault && r.Outline.Count >= 3).Select(r => ToDto(r)).ToList();
                var usedNames = allRooms.Select(r => r.Name).ToList();
                var order = allRooms.Count == 0 ? -1 : allRooms.Max(r => r.SortOrder);
                var issues = new List<TopologyIssue>();
                var overlapping = new List<RoomId>();
                var created = new List<RoomEntity>();
                foreach (var item in draft.Items)
                {
                    var name = RoomCloneNaming.NextName(item.BaseName, usedNames);
                    usedNames.Add(name);
                    var id = Guid.NewGuid();
                    foreach (var o in RoomGeometryHelper.FindOverlaps(item.Outline, existingDtos))
                    {
                        var message = $"La copia «{name}» se solapa con «{o.Name}».";
                        issues.Add(draft.RejectOverlaps
                            ? TopologyIssue.Error(RoomOverlapCode, message, id, o.Id.Value)
                            : TopologyIssue.Warning(RoomOverlapCode, message, id, o.Id.Value));
                        if (!overlapping.Contains(o.Id)) overlapping.Add(o.Id);
                    }

                    var room = new RoomEntity
                    {
                        Id = id,
                        FloorId = floor.Id,
                        Name = name,
                        Category = item.Category?.Trim() ?? string.Empty,
                        Outline = PlanGeometry.ToVertices(item.Outline),
                        ShapeKind = RoomGeometryHelper.ShapeOf(item.Outline),
                        IsDefault = false,
                        SortOrder = ++order,
                        ResponsiblePerson = ResponsiblePersonResolver.Normalize(item.ResponsiblePerson),
                    };
                    created.Add(room);
                    existingDtos.Add(ToDto(room)); // las copias siguientes no pueden solapar con esta
                }
                if (draft.RejectOverlaps && issues.Count > 0)
                    return CommandResult<RoomCloneResultDto>.Fail(new TopologyValidationResult(issues));

                // 6) Aplicar.
                db.Rooms.AddRange(created);
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                if (draft.ReassignElements)
                    await RoomAssignment.ReassignAsync(db, floor.Id, RoomReassignMode.StaleOnly, token).ConfigureAwait(false);

                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Salas duplicadas: {string.Join(", ", created.Select(r => r.Name))}",
                    floor.Name, ct: token).ConfigureAwait(false);

                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);

                var dto = new RoomCloneResultDto(floorId, created.Select(r => ToDto(r, floor.ResponsiblePerson)).ToArray(), overlapping.ToArray());
                return CommandResult<RoomCloneResultDto>.Ok(dto, issues.Count > 0 ? new TopologyValidationResult(issues) : null);
            }, ct).ConfigureAwait(false);

            // 7) El grafo de trazabilidad se reconstruye en el siguiente acceso. OPT-B2 · B6: se mantiene la invalidación
            //    incondicional (contrato cubierto por UxRoomCloneCommandTests: 1 invalidación por duplicado); el coste es
            //    bajo porque duplicar salas es una acción puntual, no un arrastre continuo.
            if (result.Succeeded) InvalidateGraph();
            return result;
        });
}
