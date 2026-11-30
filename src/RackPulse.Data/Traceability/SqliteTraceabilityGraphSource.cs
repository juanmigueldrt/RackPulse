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

        var ports = await LoadPortRowsAsync(db, ct).ConfigureAwait(false);
        var outlets = await LoadOutletRowsAsync(db, ct).ConfigureAwait(false);
        var endpoints = await LoadEndpointRowsAsync(db, ct).ConfigureAwait(false);
        var connections = await LoadConnectionRowsAsync(db, ct).ConfigureAwait(false);
        var cableRuns = await LoadCableRunRowsAsync(db, ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);

        var nodes = BuildNodes(ports, outlets, endpoints, out var portAlias);
        var edges = BuildEdges(connections, cableRuns, portAlias);
        return new TraceabilityGraphSnapshot(nodes, edges, SourceRevision: nodes.Count + ((long)edges.Count << 32));
    }

    // ------------------------------------------------------------ consultas planas (proyección, sin N+1)

    private static Task<List<PortRow>> LoadPortRowsAsync(RackPulseDbContext db, CancellationToken ct) =>
        db.Ports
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
            .ToListAsync(ct);

    private static Task<List<OutletRow>> LoadOutletRowsAsync(RackPulseDbContext db, CancellationToken ct) =>
        db.Outlets
            .Select(o => new OutletRow(o.Id, o.Code, o.Location, o.RoomId))
            .ToListAsync(ct);

    private static Task<List<EndpointRow>> LoadEndpointRowsAsync(RackPulseDbContext db, CancellationToken ct) =>
        db.Endpoints
            .Select(e => new EndpointRow(e.Id, e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo))
            .ToListAsync(ct);

    /// <summary>Conexiones físicas (las <see cref="ConnectionStatus.Planned"/> no existen físicamente).</summary>
    private static Task<List<ConnectionRow>> LoadConnectionRowsAsync(RackPulseDbContext db, CancellationToken ct) =>
        db.Connections
            .Where(c => c.Status != ConnectionStatus.Planned)
            .Select(c => new ConnectionRow(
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
                c.Color))
            .ToListAsync(ct);

    private static Task<List<CableRunRow>> LoadCableRunRowsAsync(RackPulseDbContext db, CancellationToken ct) =>
        db.CableRuns
            .Where(r => r.ToOutletId != null)
            .Select(r => new CableRunRow(r.Id, r.FromPortId, r.ToOutletId!.Value))
            .ToListAsync(ct);

    // ------------------------------------------------------------ construcción pura del grafo

    /// <summary>
    /// Nodos del grafo en orden determinista: puertos (rack, U descendente, cara, número), rosetas (código) y equipos
    /// finales (nombre). La regleta trasera de un panel con puerto frontal no genera nodo: se alias al frontal.
    /// </summary>
    /// <param name="ports">Filas de puertos.</param>
    /// <param name="outlets">Filas de rosetas.</param>
    /// <param name="endpoints">Filas de equipos finales.</param>
    /// <param name="portAlias">Puerto físico → (nodo del grafo, cara por la que entra un cable conectado a ese puerto).</param>
    /// <returns>Lista de nodos.</returns>
    internal static List<GraphNode> BuildNodes(
        IReadOnlyCollection<PortRow> ports,
        IReadOnlyCollection<OutletRow> outlets,
        IReadOnlyCollection<EndpointRow> endpoints,
        out Dictionary<Guid, (Guid NodeId, TraceFace Face)> portAlias)
    {
        var nodes = new List<GraphNode>(ports.Count + outlets.Count + endpoints.Count);
        portAlias = new Dictionary<Guid, (Guid NodeId, TraceFace Face)>(ports.Count);
        AddPortNodes(ports, nodes, portAlias);

        foreach (var o in outlets.OrderBy(o => o.Code, StringComparer.Ordinal))
        {
            nodes.Add(new OutletGraphNode(new OutletId(o.Id), o.Code, o.Location, o.RoomId is { } room ? new RoomId(room) : null));
        }

        foreach (var e in endpoints.OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            nodes.Add(new EndpointGraphNode(new EndpointId(e.Id), e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo));
        }

        return nodes;
    }

    private static void AddPortNodes(
        IReadOnlyCollection<PortRow> ports,
        List<GraphNode> nodes,
        Dictionary<Guid, (Guid NodeId, TraceFace Face)> portAlias)
    {
        var panelFront = new Dictionary<(Guid DeviceId, int Number), Guid>();
        foreach (var p in ports)
        {
            if (p.DeviceKind == DeviceKind.PatchPanel && p.Face == RackFace.Front) panelFront[(p.DeviceId, p.Number)] = p.Id;
        }

        foreach (var p in ports.OrderBy(p => p.RackName, StringComparer.Ordinal).ThenByDescending(p => p.PositionU).ThenBy(p => p.Face).ThenBy(p => p.Number))
        {
            if (p.DeviceKind == DeviceKind.PatchPanel && p.Face == RackFace.Back
                && panelFront.TryGetValue((p.DeviceId, p.Number), out var frontId))
            {
                portAlias[p.Id] = (frontId, TraceFace.Back); // regleta trasera = mismo nodo que el frontal
                continue;
            }

            portAlias[p.Id] = (p.Id, p.Face == RackFace.Back ? TraceFace.Back : TraceFace.Front);
            nodes.Add(ToPortNode(p));
        }
    }

    private static PortGraphNode ToPortNode(PortRow p) => new(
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
        p.Label);

    /// <summary>
    /// Aristas del grafo en orden de id de conexión. Las conexiones sin extremo resoluble se descartan; el cableado
    /// estructurado se enlaza con el tendido (<see cref="CableRunId"/>) de su roseta, si existe.
    /// </summary>
    /// <param name="connections">Filas de conexiones físicas.</param>
    /// <param name="cableRuns">Filas de tendidos con roseta destino.</param>
    /// <param name="portAlias">Alias de puertos devuelto por <see cref="BuildNodes"/>.</param>
    /// <returns>Lista de aristas.</returns>
    internal static List<GraphEdge> BuildEdges(
        IReadOnlyCollection<ConnectionRow> connections,
        IReadOnlyCollection<CableRunRow> cableRuns,
        IReadOnlyDictionary<Guid, (Guid NodeId, TraceFace Face)> portAlias)
    {
        var runByOutlet = new Dictionary<Guid, Guid>();
        foreach (var run in cableRuns) runByOutlet.TryAdd(run.ToOutletId, run.Id);

        var edges = new List<GraphEdge>(connections.Count);
        foreach (var c in connections.OrderBy(c => c.Id))
        {
            if (!TryEnd(c.FromPortId, c.FromOutletId, null, portAlias, out var a, out var faceA)) continue;
            if (!TryEnd(c.ToPortId, c.ToOutletId, c.ToEndpointId, portAlias, out var b, out var faceB)) continue;

            var kind = ToEdgeKind(c.Kind);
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
                ResolveRun(kind, c, runByOutlet),
                c.Color,
                c.Status == ConnectionStatus.Faulty ? CableStatus.Faulty : CableStatus.Active));
        }

        return edges;
    }

    private static TraceEdgeKind ToEdgeKind(ConnectionKind kind) => kind switch
    {
        ConnectionKind.StructuredCabling => TraceEdgeKind.StructuredCabling,
        ConnectionKind.UserDrop => TraceEdgeKind.UserDrop,
        _ => TraceEdgeKind.PatchCable,
    };

    private static CableRunId? ResolveRun(TraceEdgeKind kind, ConnectionRow c, IReadOnlyDictionary<Guid, Guid> runByOutlet)
    {
        var outletEnd = c.ToOutletId ?? c.FromOutletId;
        return kind == TraceEdgeKind.StructuredCabling && outletEnd is { } outletId && runByOutlet.TryGetValue(outletId, out var run)
            ? new CableRunId(run)
            : null;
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

    /// <summary>Fila plana de puerto con su equipo y rack.</summary>
    internal sealed record PortRow(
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

    /// <summary>Fila plana de roseta.</summary>
    internal sealed record OutletRow(Guid Id, string Code, string Location, Guid? RoomId);

    /// <summary>Fila plana de equipo final.</summary>
    internal sealed record EndpointRow(Guid Id, string Name, EndpointKind Kind, string? Ip, string? Mac, string? AssignedTo);

    /// <summary>Fila plana de conexión física.</summary>
    internal sealed record ConnectionRow(
        Guid Id,
        ConnectionKind Kind,
        Guid? FromPortId,
        Guid? ToPortId,
        Guid? FromOutletId,
        Guid? ToOutletId,
        Guid? ToEndpointId,
        ConnectionStatus Status,
        string? Category,
        string? Label,
        string? Color);

    /// <summary>Fila plana de tendido con roseta destino.</summary>
    internal sealed record CableRunRow(Guid Id, Guid? FromPortId, Guid ToOutletId);
}
