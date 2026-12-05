using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.FloorPlan;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// Editor de planos v2 · Paredes rectas y curvas del plano.
public sealed partial class SqliteWorkspaceCommandService
{
    /// <inheritdoc />
    public Task<CommandResult<FloorPlanWallDto>> CreateWallAsync(FloorId floorId, FloorPlanWallDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (ValidateWall(draft) is { } error) return CommandGuard.Invalid<FloorPlanWallDto>(error);
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var inScope = await _factory.ReadAsync((db, token) => db.Floors.ForOrganization(scope).AnyAsync(f => f.Id == floorId.Value, token), ct).ConfigureAwait(false);
            if (!inScope) return CommandResult<FloorPlanWallDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);
            if (await _gate.CheckAsync<FloorPlanWallDto>(Permission.EditRacks, "añadir paredes en esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var floor = await db.Floors.ForOrganization(scope).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<FloorPlanWallDto>.NotFound("La planta no existe en la organización activa.", floorId.Value);
                var order = await db.FloorPlanWalls.Where(x => x.FloorId == floor.Id).Select(x => (int?)x.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                var now = DateTimeOffset.UtcNow;
                var entity = new FloorPlanWallEntity { Id = Guid.NewGuid(), FloorId = floor.Id, SortOrder = order + 1, CreatedAtUtc = now };
                ApplyWall(entity, draft, now);
                db.FloorPlanWalls.Add(entity);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Pared añadida: {WallText(entity)}", floor.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<FloorPlanWallDto>.Ok(SqliteSiteQueryService.ToDto(entity));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<FloorPlanWallDto>> UpdateWallAsync(FloorPlanWallId id, FloorPlanWallDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (ValidateWall(draft) is { } error) return CommandGuard.Invalid<FloorPlanWallDto>(error);
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var floorId = await WallFloorAsync(scope, id.Value, ct).ConfigureAwait(false);
            if (floorId is null) return CommandResult<FloorPlanWallDto>.NotFound("La pared no existe en la organización activa.", id.Value);
            if (await _gate.CheckAsync<FloorPlanWallDto>(Permission.EditRacks, "editar paredes de esta planta", ct, ResourceScopeTarget.Of(new FloorId(floorId.Value))).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var entity = await db.FloorPlanWalls.ForOrganization(scope).FirstOrDefaultAsync(x => x.Id == id.Value, token).ConfigureAwait(false);
                if (entity is null) return CommandResult<FloorPlanWallDto>.NotFound("La pared no existe en la organización activa.", id.Value);
                var floorName = await db.Floors.Where(f => f.Id == entity.FloorId).Select(f => f.Name).FirstAsync(token).ConfigureAwait(false);
                ApplyWall(entity, draft, DateTimeOffset.UtcNow);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Pared editada: {WallText(entity)}", floorName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<FloorPlanWallDto>.Ok(SqliteSiteQueryService.ToDto(entity));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<IReadOnlyList<FloorPlanWallDto>>> SplitWallAsync(FloorPlanWallId id, double t = 0.5, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (!double.IsFinite(t) || t <= 0 || t >= 1) return CommandGuard.Invalid<IReadOnlyList<FloorPlanWallDto>>("El punto de corte debe estar entre 0 y 1.");
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var floorId = await WallFloorAsync(scope, id.Value, ct).ConfigureAwait(false);
            if (floorId is null) return CommandResult<IReadOnlyList<FloorPlanWallDto>>.NotFound("La pared no existe en la organización activa.", id.Value);
            if (await _gate.CheckAsync<IReadOnlyList<FloorPlanWallDto>>(Permission.EditRacks, "dividir paredes de esta planta", ct, ResourceScopeTarget.Of(new FloorId(floorId.Value))).ConfigureAwait(false) is { } denied)
                return denied;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var entity = await db.FloorPlanWalls.ForOrganization(scope).FirstOrDefaultAsync(x => x.Id == id.Value, token).ConfigureAwait(false);
                if (entity is null) return CommandResult<IReadOnlyList<FloorPlanWallDto>>.NotFound("La pared no existe en la organización activa.", id.Value);
                var floorName = await db.Floors.Where(f => f.Id == entity.FloorId).Select(f => f.Name).FirstAsync(token).ConfigureAwait(false);
                var (a, b) = WallGeometry.SplitAt(new(entity.X1, entity.Y1), new(entity.X2, entity.Y2), entity.SweepDeg, t);
                var now = DateTimeOffset.UtcNow;

                // La segunda mitad ocupa el orden justo siguiente: las posteriores se desplazan una posición.
                var later = await db.FloorPlanWalls.Where(x => x.FloorId == entity.FloorId && x.SortOrder > entity.SortOrder && x.Id != entity.Id).ToListAsync(token).ConfigureAwait(false);
                foreach (var w in later) { w.SortOrder++; w.UpdatedAtUtc = now; }

                var second = new FloorPlanWallEntity
                {
                    Id = Guid.NewGuid(), FloorId = entity.FloorId, SortOrder = entity.SortOrder + 1, CreatedAtUtc = now, UpdatedAtUtc = now,
                    ThicknessCm = entity.ThicknessCm, HeightM = entity.HeightM, Kind = entity.Kind, Label = entity.Label,
                    X1 = b.P1.X, Y1 = b.P1.Y, X2 = b.P2.X, Y2 = b.P2.Y, SweepDeg = b.SweepDeg,
                };
                entity.X2 = a.P2.X;
                entity.Y2 = a.P2.Y;
                entity.SweepDeg = a.SweepDeg;
                entity.UpdatedAtUtc = now;
                db.FloorPlanWalls.Add(second);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Pared dividida: {WallText(entity)}", floorName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<IReadOnlyList<FloorPlanWallDto>>.Ok(new[] { SqliteSiteQueryService.ToDto(entity), SqliteSiteQueryService.ToDto(second) });
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteWallsAsync(IReadOnlyList<FloorPlanWallId> ids, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (ids is null || ids.Count == 0) return CommandResult.Fail(CommandErrorCode.InvalidInput, "No hay paredes que borrar.");
            var wanted = ids.Select(i => i.Value).Distinct().ToList();
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var floors = await _factory.ReadAsync(
                (db, token) => db.FloorPlanWalls.ForOrganization(scope).Where(x => wanted.Contains(x.Id)).Select(x => new { x.Id, x.FloorId }).ToListAsync(token), ct).ConfigureAwait(false);
            if (floors.Count != wanted.Count) return CommandResult.NotFound("La pared no existe en la organización activa.", wanted.FirstOrDefault(w => floors.All(f => f.Id != w)));
            foreach (var floor in floors.Select(f => f.FloorId).Distinct())
            {
                if (await _gate.CheckAsync(Permission.EditRacks, "borrar paredes de esta planta", ct, ResourceScopeTarget.Of(new FloorId(floor))).ConfigureAwait(false) is { } denied)
                    return denied;
            }

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var items = await db.FloorPlanWalls.ForOrganization(scope).Where(x => wanted.Contains(x.Id)).ToListAsync(token).ConfigureAwait(false);
                if (items.Count != wanted.Count) return CommandResult.NotFound("La pared no existe en la organización activa.", wanted.First());
                var floorIds = items.Select(i => i.FloorId).Distinct().ToList();
                var floorNames = await db.Floors.Where(f => floorIds.Contains(f.Id)).Select(f => f.Name).ToListAsync(token).ConfigureAwait(false);
                db.FloorPlanWalls.RemoveRange(items);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                    $"Pared eliminada: {string.Join(", ", items.Select(WallText))}", string.Join(", ", floorNames.Distinct()), ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    private async Task<Guid?> WallFloorAsync(OrganizationScope scope, Guid id, CancellationToken ct)
        => await _factory.ReadAsync(
            (db, token) => db.FloorPlanWalls.ForOrganization(scope).Where(x => x.Id == id).Select(x => (Guid?)x.FloorId).FirstOrDefaultAsync(token), ct).ConfigureAwait(false);

    /// <summary>Validación pura de un borrador de pared (nulo si es válido).</summary>
    internal static string? ValidateWall(FloorPlanWallDraft? d) => WallGeometry.Validate(d);

    private static void ApplyWall(FloorPlanWallEntity e, FloorPlanWallDraft d, DateTimeOffset now)
    {
        e.X1 = d.P1.X;
        e.Y1 = d.P1.Y;
        e.X2 = d.P2.X;
        e.Y2 = d.P2.Y;
        e.SweepDeg = d.SweepDeg;
        e.ThicknessCm = d.ThicknessCm;
        e.HeightM = d.HeightM;
        e.Kind = d.Kind;
        e.Label = (d.Label ?? string.Empty).Trim();
        e.UpdatedAtUtc = now;
    }

    private static string WallText(FloorPlanWallEntity e)
        => string.IsNullOrWhiteSpace(e.Label) ? $"{e.Kind} {e.ThicknessCm:0.#} cm" : $"{e.Kind} «{e.Label}» {e.ThicknessCm:0.#} cm";
}
