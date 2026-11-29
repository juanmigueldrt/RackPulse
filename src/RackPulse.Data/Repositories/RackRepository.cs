using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Repositories;

/// <summary>Implementación de <see cref="IRackRepository"/> sobre SQLite.</summary>
public sealed class RackRepository : IRackRepository
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el repositorio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public RackRepository(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<IReadOnlyList<RackEntity>> ListAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<RackEntity>>(async (db, token) =>
        {
            var racks = await db.Racks.ToListAsync(token).ConfigureAwait(false);
            return racks.OrderBy(r => r.Name, StringComparer.Ordinal).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<RackEntity?> FindAsync(Guid rackId, CancellationToken ct = default)
        => _factory.ReadAsync((db, token) => db.Racks.FirstOrDefaultAsync(r => r.Id == rackId, token), ct);

    /// <inheritdoc />
    public Task<RackEntity?> GetWithDevicesAsync(Guid rackId, RackFace? face = null, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId, token).ConfigureAwait(false);
            if (rack is null) return null;

            // Dos consultas planas (equipos + puertos del rack) en lugar de Include: sin producto cartesiano ni
            // fix-up de navegaciones inversas; RACK-PERF-42U (1.616 puertos) se materializa en milisegundos.
            var devices = await db.Devices.Where(d => d.RackId == rackId).ToListAsync(token).ConfigureAwait(false);
            var portsQuery = db.Ports.Where(p => p.Device!.RackId == rackId);
            if (face is { } f) portsQuery = portsQuery.Where(p => p.Face == f);
            var ports = await portsQuery.ToListAsync(token).ConfigureAwait(false);

            var byDevice = ports.ToLookup(p => p.DeviceId);
            foreach (var device in devices)
            {
                device.Ports = byDevice[device.Id].OrderBy(p => p.Face).ThenBy(p => p.Number).ToList();
            }
            rack.Devices = devices.OrderByDescending(d => d.PositionU).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
            return rack;
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<Guid, RackUsage>> GetUsageAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyDictionary<Guid, RackUsage>>(async (db, token) =>
        {
            var devices = await db.Devices
                .GroupBy(d => d.RackId)
                .Select(g => new { RackId = g.Key, Count = g.Count() })
                .ToListAsync(token).ConfigureAwait(false);
            var ports = await db.Ports
                .Where(p => p.Face == RackFace.Front)
                .GroupBy(p => p.Device!.RackId)
                .Select(g => new { RackId = g.Key, Total = g.Count(), Used = g.Count(p => p.State != PortLinkState.Free) })
                .ToListAsync(token).ConfigureAwait(false);

            var portsByRack = ports.ToDictionary(p => p.RackId);
            var result = new Dictionary<Guid, RackUsage>();
            foreach (var d in devices)
            {
                var p = portsByRack.GetValueOrDefault(d.RackId);
                result[d.RackId] = new RackUsage(d.RackId, d.Count, p?.Used ?? 0, p?.Total ?? 0);
            }
            return result;
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<RackEntity>> ListPlacedOnFloorAsync(Guid floorId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<RackEntity>>(async (db, token) =>
        {
            var racks = await db.Racks
                .Where(r => r.FloorId == floorId && r.PlanX != null && r.PlanY != null)
                .ToListAsync(token).ConfigureAwait(false);
            return racks.OrderBy(r => r.Name, StringComparer.Ordinal).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task AddAsync(RackEntity rack, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rack);
        return _factory.WriteAsync(async (db, token) =>
        {
            if (rack.Id == Guid.Empty) rack.Id = Guid.NewGuid();
            db.Racks.Add(rack);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> UpdateAsync(RackEntity rack, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rack);
        return _factory.WriteAsync(async (db, token) =>
        {
            var rows = await db.Racks.Where(r => r.Id == rack.Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Name, rack.Name)
                .SetProperty(r => r.Location, rack.Location)
                .SetProperty(r => r.HeightU, rack.HeightU)
                .SetProperty(r => r.FloorId, rack.FloorId)
                .SetProperty(r => r.PlanX, rack.PlanX)
                .SetProperty(r => r.PlanY, rack.PlanY)
                .SetProperty(r => r.RotationDeg, rack.RotationDeg)
                .SetProperty(r => r.FootprintWidthPx, rack.FootprintWidthPx)
                .SetProperty(r => r.FootprintDepthPx, rack.FootprintDepthPx), token).ConfigureAwait(false);
            return rows > 0;
        }, ct);
    }

    /// <inheritdoc />
    public Task<bool> SetPlacementAsync(Guid rackId, Guid? floorId, double? planX, double? planY, double rotationDeg, double? widthPx = null, double? depthPx = null, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId, token).ConfigureAwait(false);
            if (rack is null) return false;
            rack.FloorId = floorId;
            rack.PlanX = floorId is null ? null : planX;
            rack.PlanY = floorId is null ? null : planY;
            rack.RotationDeg = rotationDeg;
            if (widthPx is { } w) rack.FootprintWidthPx = w;
            if (depthPx is { } d) rack.FootprintDepthPx = d;
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return true;
        }, ct);

    /// <inheritdoc />
    public Task<bool> DeleteAsync(Guid rackId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token)
            => await db.Racks.Where(r => r.Id == rackId).ExecuteDeleteAsync(token).ConfigureAwait(false) > 0, ct);
}
