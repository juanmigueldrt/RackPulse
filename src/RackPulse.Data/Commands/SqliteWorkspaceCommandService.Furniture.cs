using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Geometry;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// ORC-268 · Mobiliario y elementos arquitectónicos del plano.
public sealed partial class SqliteWorkspaceCommandService
{
    private const int FurnitureLabelMax = 128;

    /// <inheritdoc />
    public async Task<CommandResult<FurnitureDto>> CreateFurnitureAsync(FloorId floorId, FurnitureDraft draft, CancellationToken ct = default)
    {
        if (draft is null) return CommandGuard.Invalid<FurnitureDto>("Falta el mueble.");
        var r = await CreateFurnitureBatchAsync(floorId, new[] { draft }, ct).ConfigureAwait(false);
        return r.Succeeded ? CommandResult<FurnitureDto>.Ok(r.Value![0]) : CommandResult<FurnitureDto>.FromFailure(r);
    }

    /// <inheritdoc />
    public Task<CommandResult<IReadOnlyList<FurnitureDto>>> CreateFurnitureBatchAsync(FloorId floorId, IReadOnlyList<FurnitureDraft> drafts, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (drafts is null || drafts.Count == 0) return CommandGuard.Invalid<IReadOnlyList<FurnitureDto>>("No hay mobiliario que colocar.");
            foreach (var d in drafts)
                if (ValidateFurniture(d) is { } error) return CommandGuard.Invalid<IReadOnlyList<FurnitureDto>>(error);

            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var inScope = await _factory.ReadAsync((db, token) => db.Floors.ForOrganization(scope).AnyAsync(f => f.Id == floorId.Value, token), ct).ConfigureAwait(false);
            if (!inScope) return CommandResult<IReadOnlyList<FurnitureDto>>.NotFound("La planta no existe en la organización activa.", floorId.Value);
            if (await _gate.CheckAsync<IReadOnlyList<FurnitureDto>>(Permission.EditRacks, "colocar mobiliario en esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var floor = await db.Floors.ForOrganization(scope).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<IReadOnlyList<FurnitureDto>>.NotFound("La planta no existe en la organización activa.", floorId.Value);
                var rooms = await db.Rooms.Where(r => r.FloorId == floor.Id).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                var z = await db.Furniture.Where(x => x.FloorId == floor.Id).Select(x => (int?)x.ZOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                var now = DateTimeOffset.UtcNow;
                var created = new List<FurnitureEntity>();
                foreach (var d in drafts)
                {
                    var entity = new FurnitureEntity { Id = Guid.NewGuid(), FloorId = floor.Id, ZOrder = ++z, CreatedAtUtc = now };
                    ApplyFurniture(entity, d, now);
                    entity.RoomId = await RoomAssignment.RoomOrDefaultAsync(db, rooms, floor.Id, entity.X, entity.Y, token).ConfigureAwait(false);
                    created.Add(entity);
                }
                db.Furniture.AddRange(created);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Mobiliario añadido: {string.Join(", ", created.Select(FurnitureText))}", floor.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<IReadOnlyList<FurnitureDto>>.Ok(created.Select(SqliteSiteQueryService.ToDto).ToArray());
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<FurnitureDto>> UpdateFurnitureAsync(FurnitureId id, FurnitureDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (ValidateFurniture(draft) is { } error) return CommandGuard.Invalid<FurnitureDto>(error);
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var floorId = await FurnitureFloorAsync(scope, id.Value, ct).ConfigureAwait(false);
            if (floorId is null) return CommandResult<FurnitureDto>.NotFound("El mueble no existe en la organización activa.", id.Value);
            if (await _gate.CheckAsync<FurnitureDto>(Permission.EditRacks, "editar mobiliario de esta planta", ct, ResourceScopeTarget.Of(new FloorId(floorId.Value))).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var entity = await db.Furniture.ForOrganization(scope).FirstOrDefaultAsync(x => x.Id == id.Value, token).ConfigureAwait(false);
                if (entity is null) return CommandResult<FurnitureDto>.NotFound("El mueble no existe en la organización activa.", id.Value);
                if (entity.IsLocked && draft.IsLocked && GeometryChanged(entity, draft))
                    return CommandGuard.Invalid<FurnitureDto>("El mueble está bloqueado: desbloquéalo para moverlo, girarlo o redimensionarlo.", id.Value);
                var floorName = await db.Floors.Where(f => f.Id == entity.FloorId).Select(f => f.Name).FirstAsync(token).ConfigureAwait(false);
                var rooms = await db.Rooms.Where(r => r.FloorId == entity.FloorId).OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                ApplyFurniture(entity, draft, DateTimeOffset.UtcNow);
                entity.RoomId = await RoomAssignment.RoomOrDefaultAsync(db, rooms, entity.FloorId, entity.X, entity.Y, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Mobiliario editado: {FurnitureText(entity)}", floorName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<FurnitureDto>.Ok(SqliteSiteQueryService.ToDto(entity));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteFurnitureAsync(IReadOnlyList<FurnitureId> ids, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (ids is null || ids.Count == 0) return CommandResult.Fail(CommandErrorCode.InvalidInput, "No hay mobiliario que borrar.");
            var wanted = ids.Select(i => i.Value).Distinct().ToList();
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var floors = await _factory.ReadAsync(
                (db, token) => db.Furniture.ForOrganization(scope).Where(x => wanted.Contains(x.Id)).Select(x => new { x.Id, x.FloorId }).ToListAsync(token), ct).ConfigureAwait(false);
            if (floors.Count != wanted.Count) return CommandResult.NotFound("El mueble no existe en la organización activa.", wanted.FirstOrDefault(w => floors.All(f => f.Id != w)));
            foreach (var floor in floors.Select(f => f.FloorId).Distinct())
            {
                if (await _gate.CheckAsync(Permission.EditRacks, "borrar mobiliario de esta planta", ct, ResourceScopeTarget.Of(new FloorId(floor))).ConfigureAwait(false) is { } denied)
                    return denied;
            }

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var items = await db.Furniture.ForOrganization(scope).Where(x => wanted.Contains(x.Id)).ToListAsync(token).ConfigureAwait(false);
                if (items.Count != wanted.Count) return CommandResult.NotFound("El mueble no existe en la organización activa.", wanted.First());
                var floorNames = await db.Floors.Where(f => items.Select(i => i.FloorId).Contains(f.Id)).Select(f => f.Name).ToListAsync(token).ConfigureAwait(false);
                db.Furniture.RemoveRange(items);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                    $"Mobiliario eliminado: {string.Join(", ", items.Select(FurnitureText))}", string.Join(", ", floorNames.Distinct()), ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<FurnitureDto>> ReorderFurnitureAsync(FurnitureId id, FurnitureZMove move, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (!Enum.IsDefined(move)) return CommandGuard.Invalid<FurnitureDto>("Movimiento de orden no válido.");
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var floorId = await FurnitureFloorAsync(scope, id.Value, ct).ConfigureAwait(false);
            if (floorId is null) return CommandResult<FurnitureDto>.NotFound("El mueble no existe en la organización activa.", id.Value);
            if (await _gate.CheckAsync<FurnitureDto>(Permission.EditRacks, "reordenar mobiliario de esta planta", ct, ResourceScopeTarget.Of(new FloorId(floorId.Value))).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var all = await db.Furniture.Where(x => x.FloorId == floorId.Value).ToListAsync(token).ConfigureAwait(false);
                var ordered = all.OrderBy(x => x.ZOrder).ThenBy(x => x.Id).ToList();
                var target = ordered.FirstOrDefault(x => x.Id == id.Value);
                if (target is null) return CommandResult<FurnitureDto>.NotFound("El mueble no existe en la organización activa.", id.Value);
                ordered.Remove(target);
                if (move == FurnitureZMove.Front) ordered.Add(target); else ordered.Insert(0, target);
                var now = DateTimeOffset.UtcNow;
                for (var i = 0; i < ordered.Count; i++)
                {
                    if (ordered[i].ZOrder == i) continue;
                    ordered[i].ZOrder = i;
                    ordered[i].UpdatedAtUtc = now;
                }
                var floorName = await db.Floors.Where(f => f.Id == floorId.Value).Select(f => f.Name).FirstAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Mobiliario reordenado: {FurnitureText(target)}", floorName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<FurnitureDto>.Ok(SqliteSiteQueryService.ToDto(target));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    private async Task<Guid?> FurnitureFloorAsync(OrganizationScope scope, Guid id, CancellationToken ct)
        => await _factory.ReadAsync(
            (db, token) => db.Furniture.ForOrganization(scope).Where(x => x.Id == id).Select(x => (Guid?)x.FloorId).FirstOrDefaultAsync(token), ct).ConfigureAwait(false);

    /// <summary>Validación pura de un borrador de mobiliario (nulo si es válido).</summary>
    internal static string? ValidateFurniture(FurnitureDraft? d)
    {
        if (d is null) return "Falta el mueble.";
        if (!Enum.IsDefined(d.Kind)) return "El tipo de mueble no es válido.";
        if ((d.Label ?? string.Empty).Trim().Length > FurnitureLabelMax) return $"La etiqueta no puede superar {FurnitureLabelMax} caracteres.";
        if (!PlanCoordinates.IsValid(d.Center)) return "El mueble queda fuera de las coordenadas válidas del plano.";
        if (!double.IsFinite(d.WidthPx) || !double.IsFinite(d.DepthPx) || d.WidthPx <= 0 || d.DepthPx <= 0
            || d.WidthPx > PlanCoordinates.MaxAbs || d.DepthPx > PlanCoordinates.MaxAbs)
            return "El ancho y el fondo del mueble deben ser positivos.";
        if (!double.IsFinite(d.RotationDeg)) return "El giro del mueble no es válido.";
        return null;
    }

    private static void ApplyFurniture(FurnitureEntity e, FurnitureDraft d, DateTimeOffset now)
    {
        e.Kind = d.Kind;
        e.Label = (d.Label ?? string.Empty).Trim();
        e.X = d.Center.X;
        e.Y = d.Center.Y;
        e.WidthPx = d.WidthPx;
        e.DepthPx = d.DepthPx;
        e.RotationDeg = FurnitureGeometry.NormalizeDegrees(d.RotationDeg);
        e.FlipX = d.FlipX;
        e.FlipY = d.FlipY;
        e.IsLocked = d.IsLocked;
        e.UpdatedAtUtc = now;
    }

    private static bool GeometryChanged(FurnitureEntity e, FurnitureDraft d)
        => Math.Abs(e.X - d.Center.X) > 1e-9 || Math.Abs(e.Y - d.Center.Y) > 1e-9
           || Math.Abs(e.WidthPx - d.WidthPx) > 1e-9 || Math.Abs(e.DepthPx - d.DepthPx) > 1e-9
           || Math.Abs(e.RotationDeg - FurnitureGeometry.NormalizeDegrees(d.RotationDeg)) > 1e-9
           || e.FlipX != d.FlipX || e.FlipY != d.FlipY;

    private static string FurnitureText(FurnitureEntity e)
        => string.IsNullOrWhiteSpace(e.Label) ? e.Kind.ToString() : $"{e.Kind} «{e.Label}»";
}
