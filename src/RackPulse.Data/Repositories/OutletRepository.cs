using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Repositories;

/// <summary>Implementación de <see cref="IOutletRepository"/> sobre SQLite.</summary>
public sealed class OutletRepository : IOutletRepository
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public OutletRepository(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<IReadOnlyList<OutletEntity>> ListAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<OutletEntity>>(async (db, token) =>
        {
            var outlets = await db.Outlets.ToListAsync(token).ConfigureAwait(false);
            return outlets.OrderBy(o => o.Code, StringComparer.Ordinal).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<OutletEntity?> FindAsync(Guid outletId, CancellationToken ct = default)
        => _factory.ReadAsync((db, token) => db.Outlets.FirstOrDefaultAsync(o => o.Id == outletId, token), ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<OutletEntity>> ListPlacedOnFloorAsync(Guid floorId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<OutletEntity>>(async (db, token) =>
        {
            var outlets = await db.Outlets
                .Where(o => o.FloorId == floorId && o.PlanX != null && o.PlanY != null)
                .ToListAsync(token).ConfigureAwait(false);
            return outlets.OrderBy(o => o.Code, StringComparer.Ordinal).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task AddAsync(OutletEntity outlet, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outlet);
        return _factory.WriteAsync(async (db, token) =>
        {
            if (outlet.Id == Guid.Empty) outlet.Id = Guid.NewGuid();
            db.Outlets.Add(outlet);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> UpdateAsync(OutletEntity outlet, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(outlet);
        return _factory.WriteAsync(async (db, token) =>
            await db.Outlets.Where(o => o.Id == outlet.Id).ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Code, outlet.Code)
                .SetProperty(o => o.Location, outlet.Location)
                .SetProperty(o => o.Label, outlet.Label)
                .SetProperty(o => o.Workstation, outlet.Workstation)
                .SetProperty(o => o.FloorId, outlet.FloorId)
                .SetProperty(o => o.RoomId, outlet.RoomId)
                .SetProperty(o => o.PlanX, outlet.PlanX)
                .SetProperty(o => o.PlanY, outlet.PlanY), token).ConfigureAwait(false) > 0, ct);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid outletId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token)
            => await db.Outlets.Where(o => o.Id == outletId).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0, ct);
}
