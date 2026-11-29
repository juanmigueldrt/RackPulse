using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Traceability;

/// <summary>Incidencia detectada al construir el índice.</summary>
/// <param name="Kind">Tipo de incidencia.</param>
/// <param name="Node">Nodo afectado, o nulo.</param>
/// <param name="Edge">Arista afectada, o nulo.</param>
/// <param name="Message">Descripción legible.</param>
public sealed record GraphBuildIssue(GraphBuildIssueKind Kind, TraceNodeKey? Node, TraceEdgeId? Edge, string Message);

/// <summary>
/// Índice inmutable del grafo construido a partir de un <see cref="TraceabilityGraphSnapshot"/>.
/// Todas las lecturas son O(1) o O(longitud de cadena) y no toman bloqueos: es seguro compartirlo entre hilos.
/// Las resoluciones se memorizan por nodo, así que un hover repetido es una búsqueda en diccionario.
/// </summary>
public sealed class GraphIndex
{
    private static readonly IReadOnlyList<GraphEdge> NoEdges = Array.Empty<GraphEdge>();
    private static readonly IReadOnlyDictionary<PortId, PortTraceDto> NoTraces =
        new System.Collections.ObjectModel.ReadOnlyDictionary<PortId, PortTraceDto>(new Dictionary<PortId, PortTraceDto>());

    private readonly Dictionary<TraceNodeKey, GraphNode> _nodes;
    private readonly Dictionary<TraceEdgeId, GraphEdge> _edges;
    private readonly Dictionary<TraceNodeKey, GraphEdge[]> _incident;
    private readonly Dictionary<RackId, PortGraphNode[]> _portsByRack;
    private readonly Dictionary<DeviceId, PortGraphNode[]> _portsByDevice;
    private readonly ConcurrentDictionary<TraceNodeKey, TraceResolutionResult> _resolutions = new();
    private readonly ConcurrentDictionary<PortId, PortTraceDto> _portTraces = new();
    private readonly ConcurrentDictionary<RackId, IReadOnlyDictionary<PortId, PortTraceDto>> _rackTraces = new();

    private GraphIndex(
        long version,
        long sourceRevision,
        Dictionary<TraceNodeKey, GraphNode> nodes,
        Dictionary<TraceEdgeId, GraphEdge> edges,
        Dictionary<TraceNodeKey, GraphEdge[]> incident,
        Dictionary<RackId, PortGraphNode[]> portsByRack,
        Dictionary<DeviceId, PortGraphNode[]> portsByDevice,
        IReadOnlyList<GraphBuildIssue> issues)
    {
        Version = version;
        SourceRevision = sourceRevision;
        _nodes = nodes;
        _edges = edges;
        _incident = incident;
        _portsByRack = portsByRack;
        _portsByDevice = portsByDevice;
        BuildIssues = issues;
    }

    /// <summary>Versión del servicio para la que se construyó el índice.</summary>
    public long Version { get; }

    /// <summary>Revisión informada por la fuente.</summary>
    public long SourceRevision { get; }

    /// <summary>Número de nodos.</summary>
    public int NodeCount => _nodes.Count;

    /// <summary>Número de aristas.</summary>
    public int EdgeCount => _edges.Count;

    /// <summary>Incidencias encontradas al construir (duplicados, aristas huérfanas, bucles).</summary>
    public IReadOnlyList<GraphBuildIssue> BuildIssues { get; }

    /// <summary>Todos los nodos.</summary>
    public IEnumerable<GraphNode> Nodes => _nodes.Values;

    /// <summary>Todas las aristas.</summary>
    public IEnumerable<GraphEdge> Edges => _edges.Values;

    /// <summary>Construye un índice. O(N + E log E).</summary>
    /// <param name="snapshot">Snapshot de la fuente.</param>
    /// <param name="version">Versión del servicio asociada.</param>
    /// <returns>El índice inmutable.</returns>
    public static GraphIndex Build(TraceabilityGraphSnapshot snapshot, long version = 0)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var issues = new List<GraphBuildIssue>();

        var nodes = new Dictionary<TraceNodeKey, GraphNode>(snapshot.Nodes.Count);
        foreach (var node in snapshot.Nodes)
        {
            if (node is null) continue;
            if (nodes.ContainsKey(node.Key))
            {
                issues.Add(new(GraphBuildIssueKind.DuplicateNode, node.Key, null, $"Nodo duplicado {node.Key}"));
            }
            nodes[node.Key] = node;
        }

        var edges = new Dictionary<TraceEdgeId, GraphEdge>(snapshot.Edges.Count);
        foreach (var edge in snapshot.Edges)
        {
            if (edge is null) continue;
            if (edges.ContainsKey(edge.Id))
            {
                issues.Add(new(GraphBuildIssueKind.DuplicateEdge, null, edge.Id, $"Arista duplicada {edge.Id.Value}"));
            }
            edges[edge.Id] = edge;
        }

        var incidentLists = new Dictionary<TraceNodeKey, List<GraphEdge>>();
        void AddIncident(TraceNodeKey key, GraphEdge edge)
        {
            if (!incidentLists.TryGetValue(key, out var list)) incidentLists[key] = list = new List<GraphEdge>(2);
            list.Add(edge);
        }

        foreach (var edge in edges.Values)
        {
            var hasA = nodes.ContainsKey(edge.A);
            var hasB = nodes.ContainsKey(edge.B);
            if (!hasA || !hasB)
            {
                issues.Add(new(GraphBuildIssueKind.DanglingEdge, hasA ? edge.B : edge.A, edge.Id,
                    $"La conexión {edge.Id.Value} apunta a un nodo inexistente"));
            }
            if (edge.IsSelfLoop)
            {
                issues.Add(new(GraphBuildIssueKind.SelfLoop, edge.A, edge.Id, $"La conexión {edge.Id.Value} une un nodo consigo mismo"));
                if (hasA) AddIncident(edge.A, edge);
                continue;
            }
            // Las aristas huérfanas se indexan en el extremo existente para que la resolución las detecte.
            if (hasA) AddIncident(edge.A, edge);
            if (hasB) AddIncident(edge.B, edge);
        }

        var incident = new Dictionary<TraceNodeKey, GraphEdge[]>(incidentLists.Count);
        foreach (var (key, list) in incidentLists)
        {
            var array = list.ToArray();
            Array.Sort(array, CompareEdges);
            incident[key] = array;
        }

        var ports = nodes.Values.OfType<PortGraphNode>().ToArray();
        var portsByRack = ports
            .GroupBy(p => p.RackId)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.DeviceId.Value).ThenBy(p => p.PortNumber).ToArray());
        var portsByDevice = ports
            .GroupBy(p => p.DeviceId)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.PortNumber).ToArray());

        return new GraphIndex(version, snapshot.SourceRevision, nodes, edges, incident, portsByRack, portsByDevice, issues);
    }

    /// <summary>Orden determinista de aristas: tipo y luego identificador.</summary>
    internal static int CompareEdges(GraphEdge x, GraphEdge y)
    {
        var c = x.Kind.CompareTo(y.Kind);
        return c != 0 ? c : x.Id.CompareTo(y.Id);
    }

    // ───────────────────────────── Consultas básicas ─────────────────────────────

    /// <summary>Busca un nodo.</summary>
    /// <param name="key">Clave.</param>
    /// <param name="node">Nodo encontrado.</param>
    /// <returns>Verdadero si existe.</returns>
    public bool TryGetNode(TraceNodeKey key, [NotNullWhen(true)] out GraphNode? node) => _nodes.TryGetValue(key, out node);

    /// <summary>Busca un puerto.</summary>
    /// <param name="portId">Identificador del puerto.</param>
    /// <param name="node">Nodo encontrado.</param>
    /// <returns>Verdadero si existe.</returns>
    public bool TryGetPort(PortId portId, [NotNullWhen(true)] out PortGraphNode? node)
    {
        node = _nodes.TryGetValue(TraceNodeKey.ForPort(portId), out var n) ? n as PortGraphNode : null;
        return node is not null;
    }

    /// <summary>Busca una arista.</summary>
    /// <param name="id">Identificador.</param>
    /// <param name="edge">Arista encontrada.</param>
    /// <returns>Verdadero si existe.</returns>
    public bool TryGetEdge(TraceEdgeId id, [NotNullWhen(true)] out GraphEdge? edge) => _edges.TryGetValue(id, out edge);

    /// <summary>Indica si el nodo existe.</summary>
    /// <param name="key">Clave.</param>
    /// <returns>Verdadero si existe.</returns>
    public bool Contains(TraceNodeKey key) => _nodes.ContainsKey(key);

    /// <summary>Aristas que tocan un nodo, en orden determinista (tipo, id). O(1).</summary>
    /// <param name="key">Nodo.</param>
    /// <returns>Aristas incidentes (incluye las huérfanas cuyo otro extremo no existe).</returns>
    public IReadOnlyList<GraphEdge> GetIncidentEdges(TraceNodeKey key) =>
        _incident.TryGetValue(key, out var edges) ? edges : NoEdges;

    /// <summary>Aristas que entran por una cara concreta del nodo.</summary>
    /// <param name="key">Nodo.</param>
    /// <param name="face">Cara efectiva (ver <see cref="GraphEdge.FaceAt"/>).</param>
    /// <returns>Aristas de esa cara.</returns>
    public IReadOnlyList<GraphEdge> GetIncidentEdges(TraceNodeKey key, TraceFace face)
    {
        var all = GetIncidentEdges(key);
        if (all.Count == 0) return NoEdges;
        var result = new List<GraphEdge>(all.Count);
        foreach (var e in all) if (e.FaceAt(key) == face) result.Add(e);
        return result;
    }

    /// <summary>Puertos de un rack, ordenados por equipo y número.</summary>
    /// <param name="rackId">Rack.</param>
    /// <returns>Puertos del rack.</returns>
    public IReadOnlyList<PortGraphNode> GetPortsOfRack(RackId rackId) =>
        _portsByRack.TryGetValue(rackId, out var p) ? p : Array.Empty<PortGraphNode>();

    /// <summary>Puertos de un equipo (o patch panel), ordenados por número.</summary>
    /// <param name="deviceId">Equipo.</param>
    /// <returns>Puertos del equipo.</returns>
    public IReadOnlyList<PortGraphNode> GetPortsOfDevice(DeviceId deviceId) =>
        _portsByDevice.TryGetValue(deviceId, out var p) ? p : Array.Empty<PortGraphNode>();

    // ───────────────────────────── Resolución ─────────────────────────────

    /// <summary>Resuelve (y memoriza) la cadena física de un nodo. Lock-free.</summary>
    /// <param name="key">Nodo consultado.</param>
    /// <returns>Resultado de la resolución.</returns>
    public TraceResolutionResult Resolve(TraceNodeKey key) =>
        _resolutions.TryGetValue(key, out var cached)
            ? cached
            : _resolutions.GetOrAdd(key, TraceChainResolver.Resolve(this, key));

    /// <summary>Traza de un puerto en el formato de la UI (memorizada).</summary>
    /// <param name="portId">Puerto.</param>
    /// <returns>La traza; si el puerto no existe, una traza <c>Free</c> vacía como hace el mock.</returns>
    public PortTraceDto GetPortTrace(PortId portId)
    {
        if (_portTraces.TryGetValue(portId, out var dto)) return dto;
        return _portTraces.GetOrAdd(portId, PortTraceDtoBuilder.Build(Resolve(TraceNodeKey.ForPort(portId)), portId));
    }

    /// <summary>Trazas de todos los puertos de un rack (memorizadas).</summary>
    /// <param name="rackId">Rack.</param>
    /// <returns>Diccionario por puerto.</returns>
    public IReadOnlyDictionary<PortId, PortTraceDto> GetPortTracesForRack(RackId rackId)
    {
        if (_rackTraces.TryGetValue(rackId, out var traces)) return traces;
        var ports = GetPortsOfRack(rackId);
        // Rack desconocido o sin puertos: diccionario vacío compartido, sin memorizar (la caché no crece con ids ajenos).
        if (ports.Count == 0) return NoTraces;
        var map = new Dictionary<PortId, PortTraceDto>(ports.Count);
        foreach (var p in ports) map[p.PortId] = GetPortTrace(p.PortId);
        return _rackTraces.GetOrAdd(rackId, map);
    }

    // ───────────────────────────── Topología (M4-01) ─────────────────────────────

    /// <summary>
    /// Indica si dos nodos están unidos por algún camino de cables (sin reglas de cara). BFS iterativo con
    /// conjunto de visitados: termina siempre, también con ciclos.
    /// </summary>
    /// <param name="a">Nodo A.</param>
    /// <param name="b">Nodo B.</param>
    /// <param name="edgeFilter">Filtro opcional de aristas transitables.</param>
    /// <returns>Verdadero si hay camino.</returns>
    public bool AreConnected(TraceNodeKey a, TraceNodeKey b, Func<GraphEdge, bool>? edgeFilter = null)
    {
        if (!Contains(a) || !Contains(b)) return false;
        if (a == b) return true;
        var target = new HashSet<TraceNodeKey> { b };
        return FindReachable(new[] { a }, target, edgeFilter) is not null;
    }

    /// <summary>Indica si algún puerto de un patch panel está cableado (directa o indirectamente) con otro panel.</summary>
    /// <param name="panelA">Patch panel A.</param>
    /// <param name="panelB">Patch panel B.</param>
    /// <param name="edgeFilter">Filtro opcional de aristas (p. ej. solo <see cref="TraceEdgeKind.StructuredCabling"/>).</param>
    /// <returns>Verdadero si están conectados.</returns>
    public bool ArePatchPanelsConnected(DeviceId panelA, DeviceId panelB, Func<GraphEdge, bool>? edgeFilter = null)
    {
        var from = GetPortsOfDevice(panelA).Select(p => p.Key).ToArray();
        var to = GetPortsOfDevice(panelB).Select(p => p.Key).ToHashSet();
        if (from.Length == 0 || to.Count == 0) return false;
        if (panelA == panelB) return true;
        return FindReachable(from, to, edgeFilter) is not null;
    }

    /// <summary>Componente conexa (por cables, sin reglas de cara) que contiene el nodo.</summary>
    /// <param name="key">Nodo.</param>
    /// <returns>Claves del componente, incluido el propio nodo; vacío si no existe.</returns>
    public IReadOnlyCollection<TraceNodeKey> GetConnectedComponent(TraceNodeKey key)
    {
        if (!Contains(key)) return Array.Empty<TraceNodeKey>();
        var visited = new HashSet<TraceNodeKey> { key };
        var queue = new Queue<TraceNodeKey>();
        queue.Enqueue(key);
        while (queue.Count > 0)
        {
            var n = queue.Dequeue();
            foreach (var e in GetIncidentEdges(n))
            {
                var o = e.Other(n);
                if (Contains(o) && visited.Add(o)) queue.Enqueue(o);
            }
        }
        return visited;
    }

    /// <summary>
    /// Encuentra los ciclos fundamentales del grafo no dirigido (uno por arista de retroceso), con DFS iterativo.
    /// Útil para validación topológica global; cada ciclo se devuelve como lista ordenada de nodos.
    /// </summary>
    /// <returns>Ciclos encontrados (bucles propios incluidos como ciclos de un nodo).</returns>
    public IReadOnlyList<IReadOnlyList<TraceNodeKey>> FindCycles()
    {
        var cycles = new List<IReadOnlyList<TraceNodeKey>>();
        var parent = new Dictionary<TraceNodeKey, (TraceNodeKey Node, TraceEdgeId Edge)?>();
        var depth = new Dictionary<TraceNodeKey, int>();
        var finished = new HashSet<TraceNodeKey>();
        var usedBackEdges = new HashSet<TraceEdgeId>();

        foreach (var root in _nodes.Keys.OrderBy(k => k))
        {
            if (depth.ContainsKey(root)) continue;
            depth[root] = 0;
            parent[root] = null;
            var stack = new Stack<(TraceNodeKey Node, int NextEdge)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                var (node, next) = stack.Pop();
                var incident = GetIncidentEdges(node);
                if (next >= incident.Count)
                {
                    finished.Add(node);
                    continue;
                }
                stack.Push((node, next + 1));

                var edge = incident[next];
                if (edge.IsSelfLoop)
                {
                    if (usedBackEdges.Add(edge.Id)) cycles.Add(new[] { node });
                    continue;
                }
                var other = edge.Other(node);
                if (!Contains(other)) continue;
                if (parent[node] is { } p && p.Edge == edge.Id) continue; // arista por la que llegamos

                if (!depth.ContainsKey(other))
                {
                    depth[other] = depth[node] + 1;
                    parent[other] = (node, edge.Id);
                    stack.Push((other, 0));
                }
                else if (!finished.Contains(other) && usedBackEdges.Add(edge.Id))
                {
                    // Arista de retroceso hacia un antecesor en la pila: ciclo node → ... → other.
                    var cycle = new List<TraceNodeKey>();
                    var cur = node;
                    cycle.Add(cur);
                    while (cur != other && parent[cur] is { } up)
                    {
                        cur = up.Node;
                        cycle.Add(cur);
                    }
                    cycle.Reverse();
                    cycles.Add(cycle);
                }
            }
        }
        return cycles;
    }

    private TraceNodeKey? FindReachable(IEnumerable<TraceNodeKey> from, HashSet<TraceNodeKey> targets, Func<GraphEdge, bool>? edgeFilter)
    {
        var visited = new HashSet<TraceNodeKey>();
        var queue = new Queue<TraceNodeKey>();
        foreach (var f in from)
        {
            if (visited.Add(f)) queue.Enqueue(f);
        }
        while (queue.Count > 0)
        {
            var n = queue.Dequeue();
            foreach (var e in GetIncidentEdges(n))
            {
                if (edgeFilter is not null && !edgeFilter(e)) continue;
                var o = e.Other(n);
                if (!Contains(o) || !visited.Add(o)) continue;
                if (targets.Contains(o)) return o;
                queue.Enqueue(o);
            }
        }
        return null;
    }
}
