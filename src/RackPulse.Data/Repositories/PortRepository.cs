using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Repositories;

/// <summary>Implementación de <see cref="IPortRepository"/> sobre SQLite.</summary>
public sealed class PortRepository : IPortRepository
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public PortRepository(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<IReadOnlyList<PortEntity>> ListByDeviceAsync(Guid deviceId, RackFace? face = null, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<PortEntity>>(async (db, token) =>
        {
            var q = db.Ports.Where(p => p.DeviceId == deviceId);
            if (face is { } f) q = q.Where(p => p.Face == f);
            var ports = await q.ToListAsync(token).ConfigureAwait(false);
            return ports.OrderBy(p => p.Face).ThenBy(p => p.Number).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<PortDetail>> ListDetailedAsync(RackFace? face = null, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<PortDetail>>(async (db, token) =>
        {
            var q = db.Ports.AsQueryable();
            if (face is { } f) q = q.Where(p => p.Face == f);
            var rows = await q
                .Select(p => new
                {
                    Port = p,
                    p.Device!.RackId,
                    RackName = p.Device.Rack!.Name,
                    DeviceName = p.Device.Name,
                    DeviceKind = p.Device.Kind,
                    p.Device.PositionU,
                })
                .ToListAsync(token).ConfigureAwait(false);
            return rows.Select(r => new PortDetail(r.Port, r.RackId, r.RackName, r.DeviceName, r.DeviceKind, r.PositionU)).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Guid, string>> GetLabelsAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyDictionary<Guid, string>>(async (db, token) =>
        {
            var rows = await db.Ports
                .Select(p => new { p.Id, p.Number, DeviceName = p.Device!.Name })
                .ToListAsync(token).ConfigureAwait(false);
            return rows.ToDictionary(r => r.Id, r => $"{r.DeviceName} · Puerto {r.Number}");
        }, ct);

    /// <inheritdoc />
    public Task<bool> UpdateAsync(PortEntity port, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(port);
        return _factory.WriteAsync(async (db, token) =>
            await db.Ports.Where(p => p.Id == port.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.State, port.State)
                .SetProperty(p => p.SpeedLabel, port.SpeedLabel)
                .SetProperty(p => p.VlanLabel, port.VlanLabel)
                .SetProperty(p => p.PoE, port.PoE)
                .SetProperty(p => p.Label, port.Label)
                .SetProperty(p => p.Medium, port.Medium), token).ConfigureAwait(false) > 0, ct);
    }
}
