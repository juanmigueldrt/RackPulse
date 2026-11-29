using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Repositories;

/// <summary>Implementación de <see cref="IEndpointRepository"/> sobre SQLite.</summary>
public sealed class EndpointRepository : IEndpointRepository
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public EndpointRepository(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<IReadOnlyList<EndpointEntity>> ListAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<EndpointEntity>>(async (db, token) =>
        {
            var endpoints = await db.Endpoints.ToListAsync(token).ConfigureAwait(false);
            return endpoints.OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<EndpointEntity?> FindAsync(Guid endpointId, CancellationToken ct = default)
        => _factory.ReadAsync((db, token) => db.Endpoints.FirstOrDefaultAsync(e => e.Id == endpointId, token), ct);

    /// <inheritdoc />
    public Task AddAsync(EndpointEntity endpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return _factory.WriteAsync(async (db, token) =>
        {
            if (endpoint.Id == Guid.Empty) endpoint.Id = Guid.NewGuid();
            db.Endpoints.Add(endpoint);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> UpdateAsync(EndpointEntity endpoint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return _factory.WriteAsync(async (db, token) =>
            await db.Endpoints.Where(e => e.Id == endpoint.Id).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Name, endpoint.Name)
                .SetProperty(e => e.Kind, endpoint.Kind)
                .SetProperty(e => e.Ip, endpoint.Ip)
                .SetProperty(e => e.Mac, endpoint.Mac)
                .SetProperty(e => e.AssignedTo, endpoint.AssignedTo)
                .SetProperty(e => e.PoeDrawWatts, endpoint.PoeDrawWatts)
                .SetProperty(e => e.Status, endpoint.Status), token).ConfigureAwait(false) > 0, ct);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid endpointId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token)
            => await db.Endpoints.Where(e => e.Id == endpointId).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0, ct);
}
