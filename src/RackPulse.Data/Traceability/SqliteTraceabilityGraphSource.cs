using System.Data;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Traceability;

/// <summary>
/// Fuente del grafo de trazabilidad sobre SQLite. Carga en una sola transacción de lectura (foto coherente) y con
/// cinco consultas planas <c>AsNoTracking</c> con proyección (puertos+equipo+rack, rosetas, equipos finales,
/// conexiones y tendidos): coste O(N + E) sin N+1, apto para hilo de fondo.
/// </summary>
/// <remarks>
/// <para><b>Paneles.</b> En SQLite un patch panel tiene un puerto frontal y uno trasero por número (ids distintos),
/// unidos internamente. El grafo modela el puerto de panel como un único nodo (el frontal, que es el que pinta y
/// consulta la UI): el cableado estructurado que sale del trasero se proyecta sobre el nodo frontal con
/// <see cref="TraceFace.Back"/>. Si un panel solo tiene el puerto trasero, ese puerto es el nodo.</para>
/// <para><b>Estado de cable.</b> <see cref="ConnectionStatus.Active"/> → <see cref="TraceEdgeState.Unknown"/> (no hay
/// telemetría, no penaliza); <see cref="ConnectionStatus.Faulty"/> → <see cref="TraceEdgeState.LinkDown"/>;
/// <see cref="ConnectionStatus.Planned"/> no existe físicamente y no entra en el grafo.</para>
/// </remarks>
public sealed class SqliteTraceabilityGraphSource : ITraceabilityGraphSource
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea la fuente.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public SqliteTraceabilityGraphSource(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public async ValueTask<TraceabilityGraphSnapshot> LoadSnapshotAsync(CancellationToken ct = default)
        => await Task.Run(() => LoadCoreAsync(ct), ct).ConfigureAwait(false);

    private async Task<TraceabilityGraphSnapshot> LoadCoreAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        // Transacción de lectura: todas las consultas ven la misma versión de la base (contrato de la fuente).
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);

        var ports = await db.Ports
            .Select(p => new PortRow(
                p.Id,
                p.DeviceId,
                p.Face,
                p.Number,
                p.Label,
                p.Medium,
                p.State,
                p.SpeedLabel,
                p.VlanLabel,
                p.PoE,
                p.Device!.Name,
                p.Device.Kind,
                p.Device.PositionU,
                p.Device.RackId,
                p.Device.Rack!.Name))
            .ToListAsync(ct).ConfigureAwait(false);

        var outlets = await db.Outlets
            .Select(o => new { o.Id, o.Code, o.Location, o.RoomId })
            .ToListAsync(ct).ConfigureAwait(false);

        var endpoints = await db.Endpoints
            .Select(e => new { e.Id, e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo })
            .ToListAsync(ct).ConfigureAwait(false);

        var connections = await db.Connections
            .Where(c => c.Status != ConnectionStatus.Planned)
            .Select(c => new
            {
                c.Id,
                c.Kind,
                c.FromPortId,
                c.ToPortId,
                c.FromOutletId,
                c.ToOutletId,
                c.ToEndpointId,
                c.Status,
                c.Category,
                c.Label,
                c.Color,
            })
            .ToListAsync(ct).ConfigureAwait(false);

        var cableRuns = await db.CableRuns
            .Where(r => r.ToOutletId != null)
            .Select(r => new { r.Id, r.FromPortId, ToOutletId = r.ToOutletId!.Value })
            .ToListAsync(ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);

        // ------------------------------------------------------------ nodos
        var nodes = new List<GraphNode>(ports.Count + outlets.Count + endpoints.Count);

        // Puerto físico → (nodo del grafo, cara por la que entra un cable conectado a ese puerto).
        var portAlias = new Dictionary<Guid, (Guid NodeId, TraceFace Face)>(ports.Count);
        var panelFront = new Dictionary<(Guid DeviceId, int Number), Guid>();
        foreach (var p in ports)
        {
            if (p.DeviceKind == DeviceKind.PatchPanel && p.Face == RackFace.Front) panelFront[(p.DeviceId, p.Number)] = p.Id;
        }

        foreach (var p in ports.OrderBy(p => p.RackName, StringComparer.Ordinal).ThenByDescending(p => p.PositionU).ThenBy(p => p.Face).ThenBy(p => p.Number))
        {
            var face = p.Face == RackFace.Back ? TraceFace.Back : TraceFace.Front;
            if (p.DeviceKind == DeviceKind.PatchPanel && p.Face == RackFace.Back
                && panelFront.TryGetValue((p.DeviceId, p.Number), out var frontId))
            {
                portAlias[p.Id] = (frontId, TraceFace.Back); // regleta trasera = mismo nodo que el frontal
                continue;
            }

            portAlias[p.Id] = (p.Id, face);
            nodes.Add(new PortGraphNode(
                new PortId(p.Id),
                new RackId(p.RackId),
                p.RackName,
                new DeviceId(p.DeviceId),
                p.DeviceName,
                p.DeviceKind,
                p.PositionU,
                p.Number,
                p.Medium,
                p.State,
                p.SpeedLabel,
                p.VlanLabel,
                p.PoE,
                p.Label));
        }

        foreach (var o in outlets.OrderBy(o => o.Code, StringComparer.Ordinal))
        {
            nodes.Add(new OutletGraphNode(new OutletId(o.Id), o.Code, o.Location, o.RoomId is { } room ? new RoomId(room) : null));
        }

        foreach (var e in endpoints.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            nodes.Add(new EndpointGraphNode(new EndpointId(e.Id), e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo));
        }

        // ------------------------------------------------------------ aristas
        var runByOutlet = new Dictionary<Guid, Guid>();
        foreach (var run in cableRuns) runByOutlet.TryAdd(run.ToOutletId, run.Id);

        var edges = new List<GraphEdge>(connections.Count);
        foreach (var c in connections.OrderBy(c => c.Id))
        {
            var kind = c.Kind switch
            {
                ConnectionKind.StructuredCabling => TraceEdgeKind.StructuredCabling,
                ConnectionKind.UserDrop => TraceEdgeKind.UserDrop,
                _ => TraceEdgeKind.PatchCable,
            };

            if (!TryEnd(c.FromPortId, c.FromOutletId, null, portAlias, out var a, out var faceA)) continue;
            if (!TryEnd(c.ToPortId, c.ToOutletId, c.ToEndpointId, portAlias, out var b, out var faceB)) continue;

            CableRunId? runId = null;
            var outletEnd = c.ToOutletId ?? c.FromOutletId;
            if (kind == TraceEdgeKind.StructuredCabling && outletEnd is { } outletId && runByOutlet.TryGetValue(outletId, out var run))
            {
                runId = new CableRunId(run);
            }

            edges.Add(new GraphEdge(
                new TraceEdgeId(c.Id),
                kind,
                a,
                b,
                faceA,
                faceB,
                c.Status == ConnectionStatus.Faulty ? TraceEdgeState.LinkDown : TraceEdgeState.Unknown,
                c.Category,
                c.Label,
                runId,
                c.Color,
                c.Status == ConnectionStatus.Faulty ? CableStatus.Faulty : CableStatus.Active));
        }

        return new TraceabilityGraphSnapshot(nodes, edges, SourceRevision: nodes.Count + ((long)edges.Count << 32));
    }

    /// <summary>
    /// Clave y cara de un extremo de conexión. Los puertos usan su alias de nodo (regleta trasera → nodo frontal);
    /// en rosetas y equipos finales la cara queda sin especificar y la deduce <see cref="GraphEdge.FaceAt"/>.
    /// Un puerto desconocido se conserva como clave colgante para que el índice lo diagnostique.
    /// </summary>
    private static bool TryEnd(
        Guid? portId,
        Guid? outletId,
        Guid? endpointId,
        IReadOnlyDictionary<Guid, (Guid NodeId, TraceFace Face)> portAlias,
        out TraceNodeKey key,
        out TraceFace face)
    {
        face = TraceFace.Unspecified;
        if (portId is { } p)
        {
            if (portAlias.TryGetValue(p, out var alias))
            {
                key = TraceNodeKey.ForPort(new PortId(alias.NodeId));
                face = alias.Face;
            }
            else
            {
                key = TraceNodeKey.ForPort(new PortId(p));
            }
            return true;
        }
        if (outletId is { } o)
        {
            key = TraceNodeKey.ForOutlet(new OutletId(o));
            return true;
        }
        if (endpointId is { } e)
        {
            key = TraceNodeKey.ForEndpoint(new EndpointId(e));
            return true;
        }
        key = default;
        return false;
    }

    private sealed record PortRow(
        Guid Id,
        Guid DeviceId,
        RackFace Face,
        int Number,
        string? Label,
        PortMedium Medium,
        PortLinkState State,
        string? SpeedLabel,
        string? VlanLabel,
        bool PoE,
        string DeviceName,
        DeviceKind DeviceKind,
        int PositionU,
        Guid RackId,
        string RackName);
}
