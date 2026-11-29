using System.Data;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Validation;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Validation;

/// <summary>
/// Fuente SQLite del snapshot de validación topológica: seis consultas planas <c>AsNoTracking</c> con proyección
/// dentro de una transacción de lectura (foto coherente), ejecutadas en el pool de hilos.
/// </summary>
/// <remarks>
/// Incluye las conexiones <see cref="ConnectionStatus.Planned"/>: reservan el puerto/roseta igual que en los índices
/// únicos de la tabla <c>Connections</c>. Las caras de cada extremo no se fijan aquí: el validador deriva la cara por
/// defecto (la del puerto en latiguillos, <c>Back</c> en cableado estructurado). <see cref="DeviceEntity"/> no persiste
/// IP/MAC, así que los equipos de rack entran sin ellas. Un equipo final requiere PoE si <c>PoeDrawWatts</c> &gt; 0.
/// </remarks>
public sealed class SqliteTopologyValidationSource : ITopologyValidationSource
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea la fuente.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public SqliteTopologyValidationSource(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<TopologyValidationSnapshot> LoadSnapshotAsync(CancellationToken ct = default)
        => Task.Run(() => LoadCoreAsync(ct), ct);

    private async Task<TopologyValidationSnapshot> LoadCoreAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);

        var racks = await db.Racks.AsNoTracking()
            .Select(r => new TopologyRack(r.Id, r.Name, r.HeightU))
            .ToListAsync(ct).ConfigureAwait(false);

        var devices = await db.Devices.AsNoTracking()
            .Select(d => new TopologyDevice(d.Id, d.RackId, d.Name, d.Kind, d.PositionU, d.HeightU, d.PoeBudgetWatts, null, null))
            .ToListAsync(ct).ConfigureAwait(false);

        var ports = await db.Ports.AsNoTracking()
            .Select(p => new TopologyPort(p.Id, p.DeviceId, p.Face, p.Number, p.Medium, p.PoE, p.State, p.Label))
            .ToListAsync(ct).ConfigureAwait(false);

        var outlets = await db.Outlets.AsNoTracking()
            .Select(o => new TopologyOutlet(o.Id, o.Code))
            .ToListAsync(ct).ConfigureAwait(false);

        var endpointRows = await db.Endpoints.AsNoTracking()
            .Select(e => new { e.Id, e.Name, e.Ip, e.Mac, e.PoeDrawWatts })
            .ToListAsync(ct).ConfigureAwait(false);

        var connectionRows = await db.Connections.AsNoTracking()
            .Select(c => new { c.Id, c.Kind, c.FromPortId, c.ToPortId, c.FromOutletId, c.ToOutletId, c.ToEndpointId })
            .ToListAsync(ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);

        var endpoints = endpointRows
            .Select(e => new TopologyEndpoint(e.Id, e.Name, e.Ip, e.Mac, e.PoeDrawWatts, e.PoeDrawWatts is > 0))
            .ToList();

        var connections = connectionRows
            .Select(c => new TopologyConnection(c.Id, Map(c.Kind), c.FromPortId, c.ToPortId, c.FromOutletId, c.ToOutletId, c.ToEndpointId))
            .ToList();

        return new TopologyValidationSnapshot(racks, devices, ports, outlets, endpoints, connections);
    }

    private static TopologyConnectionKind Map(ConnectionKind kind) => kind switch
    {
        ConnectionKind.PatchCable => TopologyConnectionKind.PatchCable,
        ConnectionKind.StructuredCabling => TopologyConnectionKind.StructuredCabling,
        ConnectionKind.UserDrop => TopologyConnectionKind.UserDrop,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Tipo de conexión desconocido."),
    };
}
