using RackPulse.Contracts;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Resultado inmutable de resolver la cadena física desde un nodo. Los nodos van en sentido canónico
/// (Equipo activo → Patch panel(es) → Roseta → Equipo final) y <c>Edges[i]</c> une <c>Nodes[i]</c> con
/// <c>Nodes[i + 1]</c>. La cadena nunca repite nodos: si hay un ciclo se corta en el primer nodo revisitado.
/// </summary>
public sealed class TraceResolutionResult
{
    internal TraceResolutionResult(
        TraceNodeKey queriedKey,
        long graphVersion,
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<GraphEdge> edges,
        int queriedIndex,
        TraceCompleteness completeness,
        TraceChainStatus status,
        TraceDiagnostics diagnostics,
        IReadOnlyList<TraceNodeKey> cycleNodes,
        IReadOnlyList<GraphEdge> cycleClosingEdges,
        IReadOnlyList<GraphEdge> danglingEdges)
    {
        QueriedKey = queriedKey;
        GraphVersion = graphVersion;
        Nodes = nodes;
        Edges = edges;
        QueriedIndex = queriedIndex;
        Completeness = completeness;
        Status = status;
        Diagnostics = diagnostics;
        CycleNodes = cycleNodes;
        CycleClosingEdges = cycleClosingEdges;
        DanglingEdges = danglingEdges;

        PatchPanelPorts = nodes.OfType<PortGraphNode>().Where(p => p.IsPatchPanel).ToArray();
        if (nodes.Count > 0 && nodes[0] is PortGraphNode { IsPatchPanel: false } head) SourceDevicePort = head;
        if (nodes.Count > 1 && nodes[^1] is PortGraphNode { IsPatchPanel: false } tail) FarDevicePort = tail;
        Outlet = nodes.OfType<OutletGraphNode>().FirstOrDefault();
        Endpoint = nodes.OfType<EndpointGraphNode>().FirstOrDefault();
        PatchCord = edges.FirstOrDefault(e => e.Kind == TraceEdgeKind.PatchCable);
        StructuredCabling = edges.FirstOrDefault(e => e.Kind == TraceEdgeKind.StructuredCabling);
        UserDrop = edges.FirstOrDefault(e => e.Kind == TraceEdgeKind.UserDrop);
        WarningMessage = BuildWarning(status, completeness, diagnostics);
    }

    /// <summary>Nodo consultado.</summary>
    public TraceNodeKey QueriedKey { get; }

    /// <summary>Versión del grafo con la que se resolvió.</summary>
    public long GraphVersion { get; }

    /// <summary>Indica si el nodo consultado existe.</summary>
    public bool IsFound => QueriedIndex >= 0;

    /// <summary>Nodos de la cadena en sentido canónico.</summary>
    public IReadOnlyList<GraphNode> Nodes { get; }

    /// <summary>Aristas de la cadena: <c>Edges[i]</c> une <c>Nodes[i]</c> y <c>Nodes[i + 1]</c>.</summary>
    public IReadOnlyList<GraphEdge> Edges { get; }

    /// <summary>Posición del nodo consultado en <see cref="Nodes"/>, o -1 si no existe.</summary>
    public int QueriedIndex { get; }

    /// <summary>Nodo consultado, o nulo si no existe.</summary>
    public GraphNode? QueriedNode => QueriedIndex >= 0 ? Nodes[QueriedIndex] : null;

    /// <summary>Puerto de equipo activo en el extremo del rack, o nulo.</summary>
    public PortGraphNode? SourceDevicePort { get; }

    /// <summary>Puerto de equipo activo en el extremo opuesto (uplink o troncal por paneles), o nulo.</summary>
    public PortGraphNode? FarDevicePort { get; }

    /// <summary>Puertos de patch panel de la cadena, en orden (varios si hay backbone panel ↔ panel).</summary>
    public IReadOnlyList<PortGraphNode> PatchPanelPorts { get; }

    /// <summary>Primer puerto de patch panel de la cadena, o nulo.</summary>
    public PortGraphNode? PatchPanelPort => PatchPanelPorts.Count > 0 ? PatchPanelPorts[0] : null;

    /// <summary>Roseta de la cadena, o nula.</summary>
    public OutletGraphNode? Outlet { get; }

    /// <summary>Equipo final de la cadena, o nulo.</summary>
    public EndpointGraphNode? Endpoint { get; }

    /// <summary>Primer latiguillo frontal de la cadena, o nulo.</summary>
    public GraphEdge? PatchCord { get; }

    /// <summary>Primer tramo de cableado estructurado, o nulo.</summary>
    public GraphEdge? StructuredCabling { get; }

    /// <summary>Latiguillo de usuario roseta ↔ equipo final, o nulo.</summary>
    public GraphEdge? UserDrop { get; }

    /// <summary>Completitud estructural con los valores exactos del contrato de la UI.</summary>
    public TraceCompleteness Completeness { get; }

    /// <summary>Estado rico (incluye LinkDown, Broken, Cycle, NotFound).</summary>
    public TraceChainStatus Status { get; }

    /// <summary>Incidencias detectadas.</summary>
    public TraceDiagnostics Diagnostics { get; }

    /// <summary>Indica si se detectó un ciclo.</summary>
    public bool HasCycle => (Diagnostics & TraceDiagnostics.Cycle) != 0;

    /// <summary>Nodos que forman el ciclo (en orden de cadena); vacío si no hay ciclo.</summary>
    public IReadOnlyList<TraceNodeKey> CycleNodes { get; }

    /// <summary>Aristas que cierran el ciclo (no incluidas en <see cref="Edges"/>).</summary>
    public IReadOnlyList<GraphEdge> CycleClosingEdges { get; }

    /// <summary>Aristas huérfanas encontradas (su otro extremo no existe).</summary>
    public IReadOnlyList<GraphEdge> DanglingEdges { get; }

    /// <summary>Mensaje de aviso para la vista, o nulo si la cadena está completa y sana.</summary>
    public string? WarningMessage { get; }

    /// <summary>Indica si la cadena llega de equipo activo a equipo final (o a otro equipo activo).</summary>
    public bool IsComplete => Completeness == TraceCompleteness.Complete;

    /// <summary>Resultado para un nodo que no existe en el grafo.</summary>
    internal static TraceResolutionResult NotFound(TraceNodeKey key, long version) => new(
        key,
        version,
        Array.Empty<GraphNode>(),
        Array.Empty<GraphEdge>(),
        -1,
        TraceCompleteness.Free,
        TraceChainStatus.NotFound,
        TraceDiagnostics.NodeNotFound,
        Array.Empty<TraceNodeKey>(),
        Array.Empty<GraphEdge>(),
        Array.Empty<GraphEdge>());

    /// <summary>Texto neutro de cable averiado; la UI lo sustituye por <c>Trace_FaultyCable</c> localizado (ORC-271).</summary>
    public const string FaultyCableText = "Cable averiado";

    /// <summary>Mensajes de aviso; los tres estructurales coinciden literalmente con los del mock de la Fase 1.</summary>
    internal static string? BuildWarning(TraceChainStatus status, TraceCompleteness completeness, TraceDiagnostics diagnostics)
    {
        var structural = completeness switch
        {
            TraceCompleteness.MissingPatchCord => "Sin latiguillo hacia switch",
            TraceCompleteness.NoWallOutlet => "Puerto de patch panel sin roseta",
            TraceCompleteness.NoEndpoint => "Roseta sin equipo conectado",
            _ => null,
        };

        var extra = status switch
        {
            TraceChainStatus.Cycle => "Ciclo de cableado detectado",
            TraceChainStatus.Broken => (diagnostics & TraceDiagnostics.DanglingEdge) != 0
                ? "Cadena rota: conexión hacia un elemento inexistente"
                : "Cadena rota: varios cables en la misma cara de un puerto",
            TraceChainStatus.LinkDown => FaultyCableText,
            _ => null,
        };

        if (structural is null) return extra;
        if (extra is null) return (diagnostics & TraceDiagnostics.LinkDown) != 0 ? $"{structural} · {FaultyCableText}" : structural;
        return $"{structural} · {extra}";
    }
}
