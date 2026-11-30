using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Repositories;

/// <summary>Implementación de <see cref="IConnectionRepository"/> sobre SQLite.</summary>
public sealed class ConnectionRepository : IConnectionRepository
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public ConnectionRepository(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<IReadOnlyList<ConnectionEntity>> ListAsync(ConnectionKind? kind = null, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<ConnectionEntity>>(async (db, token) =>
        {
            var q = db.Connections.AsQueryable();
            if (kind is { } k) q = q.Where(c => c.Kind == k);
            return await q.ToListAsync(token).ConfigureAwait(false);
        }, ct);

    /// <inheritdoc />
    public Task<ConnectionEntity?> FindByPortAsync(Guid portId, CancellationToken ct = default)
        => _factory.ReadAsync((db, token) =>
            db.Connections.FirstOrDefaultAsync(c => c.FromPortId == portId || c.ToPortId == portId, token), ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Guid, OutletLink>> GetOutletLinksAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyDictionary<Guid, OutletLink>>(async (db, token) =>
        {
            var structured = await db.Connections
                .Where(c => c.Kind == ConnectionKind.StructuredCabling && c.ToOutletId != null && c.FromPortId != null)
                .Select(c => new { OutletId = c.ToOutletId!.Value, PortId = c.FromPortId!.Value, c.FromPort!.Number, PanelName = c.FromPort.Device!.Name })
                .ToListAsync(token).ConfigureAwait(false);
            var drops = await db.Connections
                .Where(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId != null && c.ToEndpointId != null)
                .Select(c => new { OutletId = c.FromOutletId!.Value, EndpointId = c.ToEndpointId!.Value, EndpointName = c.ToEndpoint!.Name })
                .ToListAsync(token).ConfigureAwait(false);

            var result = new Dictionary<Guid, OutletLink>();
            foreach (var s in structured)
            {
                result[s.OutletId] = new OutletLink(s.OutletId, s.PortId, s.PanelName, s.Number, null, null);
            }
            foreach (var d in drops)
            {
                result[d.OutletId] = result.TryGetValue(d.OutletId, out var link)
                    ? link with { EndpointId = d.EndpointId, EndpointName = d.EndpointName }
                    : new OutletLink(d.OutletId, null, null, null, d.EndpointId, d.EndpointName);
            }
            return result;
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<PortCableLink>> GetRackPortCablesAsync(Guid rackId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<PortCableLink>>(async (db, token) =>
        {
            var from = await db.Connections
                .Where(c => c.FromPortId != null && c.FromPort!.Device!.RackId == rackId)
                .OrderBy(c => c.Id)
                .Select(c => new PortCableLink(c.FromPortId!.Value, c.FromPort!.DeviceId, c.FromPort.Number, c.FromPort.Face, c.Kind, c.Color, c.Status))
                .ToListAsync(token).ConfigureAwait(false);
            var to = await db.Connections
                .Where(c => c.ToPortId != null && c.ToPort!.Device!.RackId == rackId)
                .OrderBy(c => c.Id)
                .Select(c => new PortCableLink(c.ToPortId!.Value, c.ToPort!.DeviceId, c.ToPort.Number, c.ToPort.Face, c.Kind, c.Color, c.Status))
                .ToListAsync(token).ConfigureAwait(false);
            from.AddRange(to);
            return from;
        }, ct);

    /// <inheritdoc />
    public Task AddAsync(ConnectionEntity connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return _factory.WriteAsync(async (db, token) =>
        {
            if (connection.Id == Guid.Empty) connection.Id = Guid.NewGuid();
            db.Connections.Add(connection);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid connectionId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token)
            => await db.Connections.Where(c => c.Id == connectionId).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0, ct);
}
