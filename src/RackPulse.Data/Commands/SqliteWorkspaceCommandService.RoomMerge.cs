using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Security;
using RackPulse.Core.Geometry;
using RackPulse.Data.Organizations;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// ORC-267 · Fusionar salas seleccionadas en una sola (atómico; la DEFAULT nunca se fusiona).
public sealed partial class SqliteWorkspaceCommandService
{
    /// <inheritdoc />
    public Task<CommandResult<RoomMergeResultDto>> MergeRoomsAsync(FloorId floorId, RoomMergeDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            // 1) Validación pura.
            if (draft is null) return CommandGuard.Invalid<RoomMergeResultDto>("Falta la petición de fusión.");
            var ids = draft.RoomIds?.Select(r => r.Value).Distinct().ToArray() ?? Array.Empty<Guid>();
            if (ids.Length < 2) return CommandGuard.Invalid<RoomMergeResultDto>("Selecciona al menos dos salas distintas para fusionar.");
            if (!ids.Contains(draft.TargetRoomId.Value))
                return CommandGuard.Invalid<RoomMergeResultDto>("La sala base debe estar entre las salas seleccionadas.");
            var name = CommandGuard.Clean(draft.Name);
            if (name is null) return CommandGuard.Required<RoomMergeResultDto>("El nombre de la sala");
            if (IsReservedRoomName(name))
                return CommandGuard.Invalid<RoomMergeResultDto>($"El nombre '{name}' está reservado para la sala por defecto de la planta.");
            var code = draft.Code?.Trim() ?? string.Empty;
            var category = draft.Category?.Trim() ?? string.Empty;
            var notes = draft.Notes?.Trim() ?? string.Empty;
            if (code.Length > 32) return CommandGuard.Invalid<RoomMergeResultDto>("El código de la sala admite hasta 32 caracteres.");
            if (category.Length > 64) return CommandGuard.Invalid<RoomMergeResultDto>("La categoría admite hasta 64 caracteres.");
            if (notes.Length > 1000) return CommandGuard.Invalid<RoomMergeResultDto>("Las notas de la sala admiten hasta 1000 caracteres.");

            // 2) Permiso (incluye el aislamiento por organización).
            var targets = new List<ResourceScopeTarget?> { ResourceScopeTarget.Of(floorId) };
            targets.AddRange(ids.Select(id => (ResourceScopeTarget?)ResourceScopeTarget.Of(new RoomId(id))));
            if (await _gate.CheckAsync<RoomMergeResultDto>(Permission.EditRacks, "fusionar salas en esta planta", ct, targets.ToArray()).ConfigureAwait(false) is { } denied)
                return denied;

            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

                var floor = await db.Floors.ForOrganization(scope).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<RoomMergeResultDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);
                var allRooms = await db.Rooms.Where(r => r.FloorId == floor.Id).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                var byId = allRooms.ToDictionary(r => r.Id);
                foreach (var id in ids)
                {
                    if (!byId.TryGetValue(id, out var r))
                        return CommandResult<RoomMergeResultDto>.NotFound("La sala no existe en esta planta.", id);
                    if (r.IsDefault || IsReservedRoomName(r.Name))
                        return CommandResult<RoomMergeResultDto>.Fail(CommandErrorCode.InUse, "La sala DEFAULT no se puede fusionar.", id);
                }

                if (allRooms.Any(r => !ids.Contains(r.Id) && string.Equals(r.Name, name, StringComparison.Ordinal)))
                    return CommandGuard.Conflict<RoomMergeResultDto>($"La planta '{floor.Name}' ya tiene una habitación llamada '{name}'.");

                // 3) Unión geométrica determinista (sala destino primero); sin tocar la base de datos si falla.
                var target = byId[draft.TargetRoomId.Value];
                var ordered = new List<Entities.RoomEntity> { target };
                ordered.AddRange(allRooms.Where(r => ids.Contains(r.Id) && r.Id != target.Id));
                var union = RoomUnion.Union(ordered.Select(r => (IReadOnlyList<PlanPoint>)r.Outline.Select(v => new PlanPoint(v.X, v.Y)).ToArray()).ToArray(), draft.TolerancePx);
                if (union.Outcome != RoomUnionOutcome.Ok)
                {
                    var (code2, msg) = union.Outcome switch
                    {
                        RoomUnionOutcome.Disjoint => (RoomMergeDraft.RoomMergeDisjoint, "Las salas deben tocarse o solaparse formando un único espacio continuo."),
                        RoomUnionOutcome.HasHoles => (RoomMergeDraft.RoomMergeHoles, "La fusión dejaría un hueco interior; las salas no admiten huecos."),
                        _ => (RoomMergeDraft.RoomMergeInvalid, "Las salas no se pueden unir en un contorno válido."),
                    };
                    return CommandResult<RoomMergeResultDto>.Fail(code2, msg, target.Id);
                }

                // 4) Absorbidas y recuentos.
                var absorbed = ordered.Skip(1).ToList();
                var absorbedIds = absorbed.Select(r => r.Id).ToArray();
                var mergedNames = string.Join(" + ", ordered.Select(r => r.Name));
                // 5) Reasignar FK antes de borrar las absorbidas (evita el SetNull).
                var racks = await db.Racks.Where(r => r.RoomId != null && absorbedIds.Contains(r.RoomId.Value)).ToListAsync(token).ConfigureAwait(false);
                var outlets = await db.Outlets.Where(o => o.RoomId != null && absorbedIds.Contains(o.RoomId.Value)).ToListAsync(token).ConfigureAwait(false);
                var furniture = await db.Furniture.Where(x => x.RoomId != null && absorbedIds.Contains(x.RoomId.Value)).ToListAsync(token).ConfigureAwait(false);
                foreach (var x in racks) x.RoomId = target.Id;
                foreach (var x in outlets) x.RoomId = target.Id;
                foreach (var x in furniture) x.RoomId = target.Id;
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                db.Rooms.RemoveRange(absorbed);
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                target.Outline = PlanGeometry.ToVertices(union.Outline);
                target.ShapeKind = RoomGeometryHelper.ShapeOf(union.Outline);
                target.Name = name;
                target.Code = code;
                target.Category = category;
                target.Notes = notes;
                target.ResponsiblePerson = ResponsiblePersonResolver.ApplyEdit(target.ResponsiblePerson, draft.ResponsiblePerson);


                // 6) Solapes informativos con salas no fusionadas.
                var others = allRooms.Where(r => !ids.Contains(r.Id) && !r.IsDefault && r.Outline.Count >= 3).Select(r => ToDto(r)).ToList();
                var overlapping = RoomGeometryHelper.FindOverlaps(union.Outline, others).Select(o => o.Id).ToArray();

                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Salas fusionadas: {mergedNames} → {name} ({racks.Count} rack(s), {outlets.Count} roseta(s), {furniture.Count} mueble(s))",
                    floor.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);

                return CommandResult<RoomMergeResultDto>.Ok(new RoomMergeResultDto(
                    ToDto(target, floor.ResponsiblePerson), absorbedIds.Select(i => new RoomId(i)).ToArray(),
                    racks.Count, outlets.Count, furniture.Count, overlapping));
            }, ct).ConfigureAwait(false);

            if (result.Succeeded) InvalidateGraph();
            return result;
        });
}
