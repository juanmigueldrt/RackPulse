using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Repositories;

/// <summary>Implementación de <see cref="IDeviceRepository"/> sobre SQLite.</summary>
public sealed class DeviceRepository : IDeviceRepository
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public DeviceRepository(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<DeviceEntity?> FindAsync(Guid deviceId, bool includePorts = false, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, token).ConfigureAwait(false);
            if (device is null || !includePorts) return device;
            var ports = await db.Ports.Where(p => p.DeviceId == deviceId).ToListAsync(token).ConfigureAwait(false);
            device.Ports = ports.OrderBy(p => p.Face).ThenBy(p => p.Number).ToList();
            return device;
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<DeviceEntity>> ListByRackAsync(Guid rackId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<DeviceEntity>>(async (db, token) =>
        {
            var devices = await db.Devices.Where(d => d.RackId == rackId).ToListAsync(token).ConfigureAwait(false);
            return devices.OrderByDescending(d => d.PositionU).ThenBy(d => d.Name, StringComparer.Ordinal).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task AddAsync(DeviceEntity device, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        return _factory.WriteAsync(async (db, token) =>
        {
            if (device.Id == Guid.Empty) device.Id = Guid.NewGuid();
            foreach (var port in device.Ports)
            {
                if (port.Id == Guid.Empty) port.Id = Guid.NewGuid();
                port.DeviceId = device.Id;
            }
            db.Devices.Add(device);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> MoveAsync(Guid deviceId, int positionU, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
            await db.Devices.Where(d => d.Id == deviceId)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.PositionU, positionU), token).ConfigureAwait(false) > 0, ct);

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid deviceId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token)
            => await db.Devices.Where(d => d.Id == deviceId).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0, ct);
}
