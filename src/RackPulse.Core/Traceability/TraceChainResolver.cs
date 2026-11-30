using RackPulse.Contracts;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Recorrido bidireccional de una cadena física desde cualquier nodo.
/// </summary>
/// <remarks>
/// <para><b>Regla de paso.</b> Un puerto de patch panel y una roseta tienen dos caras: se entra por una y se sale por
/// la otra (latiguillo frontal ↔ cableado trasero; lado de pared ↔ lado de usuario). Un puerto de equipo activo y un
/// equipo final tienen una sola cara: son extremos de la cadena.</para>
/// <para><b>Terminación.</b> Ambos sentidos comparten un único conjunto <c>visited</c>; al llegar a un nodo ya visitado
/// se corta el recorrido y se registra el ciclo. El bucle es iterativo (sin recursión) y está acotado por el número de
/// nodos, así que nunca hay <see cref="StackOverflowException"/> ni bucles infinitos.</para>
/// </remarks>
internal static class TraceChainResolver
{
    private readonly record struct Step(GraphEdge Edge, GraphNode Node);

    public static TraceResolutionResult Resolve(GraphIndex index, TraceNodeKey key)
    {
        if (!index.TryGetNode(key, out var start))
        {
            return TraceResolutionResult.NotFound(key, index.Version);
        }

        var diagnostics = TraceDiagnostics.None;
        var visited = new HashSet<TraceNodeKey> { key };
        var dangling = new List<GraphEdge>();
        var cycleClosures = new List<(TraceNodeKey From, TraceNodeKey To, GraphEdge Edge)>();

        // 1. Elegir las (como mucho) dos aristas iniciales: una por cara.
        var (first, second) = SelectInitialEdges(index, start, key, ref diagnostics);

        // 2. Recorrer cada sentido.
        var sideA = Walk(index, start, first, visited, dangling, cycleClosures, ref diagnostics);
        var sideB = Walk(index, start, second, visited, dangling, cycleClosures, ref diagnostics);

        // 3. Unir: reverse(B) + start + A.
        var (nodes, edges) = JoinSides(start, sideA, sideB);

        // 4. Orientación canónica: equipo activo → panel(es) → roseta → equipo final.
        if (ShouldReverse(nodes, key))
        {
            nodes.Reverse();
            edges.Reverse();
        }

        var queriedIndex = nodes.FindIndex(n => n.Key == key);

        // 5. Ciclos: nodos entre el nodo revisitado y el que lo revisitó, en el orden lineal de la cadena.
        var (cycleNodes, cycleEdges) = CollectCycle(nodes, cycleClosures);
        if (cycleClosures.Count > 0) diagnostics |= TraceDiagnostics.Cycle;
        if (dangling.Count > 0) diagnostics |= TraceDiagnostics.DanglingEdge;

        var completeness = ComputeCompleteness(nodes);

        // 6. Estado físico.
        diagnostics |= ComputePhysicalDiagnostics(nodes, edges, completeness);

        var status = ComputeStatus(completeness, diagnostics);

        return new TraceResolutionResult(
            key,
            index.Version,
            nodes,
            edges,
            queriedIndex,
            completeness,
            status,
            diagnostics,
            cycleNodes,
            cycleEdges,
            dangling);
    }

    /// <summary>
    /// Aristas iniciales del recorrido: en un nodo de dos caras, la primera de cada cara; en uno de una cara,
    /// la primera incidente (la segunda queda nula). Marca bifurcaciones o múltiples conexiones del equipo final.
    /// </summary>
    private static (GraphEdge? First, GraphEdge? Second) SelectInitialEdges(
        GraphIndex index,
        GraphNode start,
        TraceNodeKey key,
        ref TraceDiagnostics diagnostics)
    {
        var incident = index.GetIncidentEdges(key);
        if (IsTwoSided(start))
        {
            if (CountOnFace(incident, key, TraceFace.Front) > 1 || CountOnFace(incident, key, TraceFace.Back) > 1)
            {
                diagnostics |= TraceDiagnostics.Branching;
            }

            return (FirstOnFace(incident, key, TraceFace.Front), FirstOnFace(incident, key, TraceFace.Back));
        }

        if (incident.Count == 0)
        {
            return (null, null);
        }

        if (incident.Count > 1)
        {
            diagnostics |= MultipleAttachmentDiagnostic(start);
        }

        return (incident[0], null);
    }

    /// <summary>Diagnóstico de un nodo de una cara con más de un cable.</summary>
    private static TraceDiagnostics MultipleAttachmentDiagnostic(GraphNode node) =>
        node.Kind == TraceNodeKind.Endpoint
            ? TraceDiagnostics.MultipleEndpointAttachments
            : TraceDiagnostics.Branching;

    /// <summary>
    /// Une ambos sentidos como reverse(B) + start + A.
    /// Invariante: edges[i] une nodes[i] y nodes[i + 1]. Tras el bucle de B, edges[i] = sideB[k].Edge une
    /// sideB[k].Node con su predecesor hacia el inicio, que es el siguiente nodo añadido.
    /// </summary>
    private static (List<GraphNode> Nodes, List<GraphEdge> Edges) JoinSides(GraphNode start, List<Step> sideA, List<Step> sideB)
    {
        var nodes = new List<GraphNode>(sideA.Count + sideB.Count + 1);
        var edges = new List<GraphEdge>(sideA.Count + sideB.Count);
        for (var i = sideB.Count - 1; i >= 0; i--)
        {
            nodes.Add(sideB[i].Node);
            edges.Add(sideB[i].Edge);
        }

        nodes.Add(start);
        foreach (var step in sideA)
        {
            edges.Add(step.Edge);
            nodes.Add(step.Node);
        }

        return (nodes, edges);
    }

    /// <summary>Nodos (sin repetir, en orden lineal) y aristas de cierre de los ciclos detectados.</summary>
    private static (List<TraceNodeKey> Nodes, List<GraphEdge> Edges) CollectCycle(
        List<GraphNode> nodes,
        List<(TraceNodeKey From, TraceNodeKey To, GraphEdge Edge)> cycleClosures)
    {
        var cycleNodes = new List<TraceNodeKey>();
        var cycleEdges = new List<GraphEdge>();
        if (cycleClosures.Count == 0)
        {
            return (cycleNodes, cycleEdges);
        }

        var position = new Dictionary<TraceNodeKey, int>(nodes.Count);
        for (var i = 0; i < nodes.Count; i++) position[nodes[i].Key] = i;
        var seen = new HashSet<TraceNodeKey>();
        foreach (var (from, to, edge) in cycleClosures)
        {
            cycleEdges.Add(edge);
            var a = position[from];
            var b = position[to];
            var lo = Math.Min(a, b);
            var hi = Math.Max(a, b);
            for (var i = lo; i <= hi; i++)
            {
                if (seen.Add(nodes[i].Key)) cycleNodes.Add(nodes[i].Key);
            }
        }

        return (cycleNodes, cycleEdges);
    }

    /// <summary>
    /// Diagnósticos del estado físico: cables caídos y puertos deshabilitados/caídos.
    /// Un puerto activo «Down» solo es una incidencia propia si la cadena está estructuralmente completa.
    /// En una cadena incompleta (sin roseta, sin equipo final...) el puerto está caído precisamente porque
    /// falta el otro extremo: es la consecuencia de lo que ya dice el aviso estructural, no un fallo añadido.
    /// (El seed de la Fase 2 persiste esos puertos como Down, igual que los derivaba el mock; contarlos aquí
    /// convertía «Roseta sin equipo conectado» en «Roseta sin equipo conectado · Enlace caído».)
    /// </summary>
    private static TraceDiagnostics ComputePhysicalDiagnostics(
        List<GraphNode> nodes,
        List<GraphEdge> edges,
        TraceCompleteness completeness)
    {
        var diagnostics = TraceDiagnostics.None;
        foreach (var e in edges)
        {
            if (e.State == TraceEdgeState.LinkDown) diagnostics |= TraceDiagnostics.LinkDown;
        }

        var portDownCounts = completeness == TraceCompleteness.Complete;
        foreach (var n in nodes)
        {
            if (n is not PortGraphNode p) continue;
            if (p.State == PortLinkState.Disabled) diagnostics |= TraceDiagnostics.PortDisabled;
            else if (portDownCounts && p.State == PortLinkState.Down && !p.IsPatchPanel) diagnostics |= TraceDiagnostics.LinkDown;
        }

        return diagnostics;
    }

    /// <summary>Recorre un sentido de la cadena a partir de la arista inicial.</summary>
    private static List<Step> Walk(
        GraphIndex index,
        GraphNode start,
        GraphEdge? edge,
        HashSet<TraceNodeKey> visited,
        List<GraphEdge> dangling,
        List<(TraceNodeKey From, TraceNodeKey To, GraphEdge Edge)> cycleClosures,
        ref TraceDiagnostics diagnostics)
    {
        var steps = new List<Step>();
        var current = start;
        var guard = index.NodeCount + 1;

        while (edge is not null && guard-- > 0)
        {
            if (edge.IsSelfLoop)
            {
                cycleClosures.Add((current.Key, current.Key, edge));
                break;
            }

            var nextKey = edge.Other(current.Key);
            if (!index.TryGetNode(nextKey, out var next))
            {
                dangling.Add(edge);
                break;
            }
            if (!visited.Add(nextKey))
            {
                cycleClosures.Add((current.Key, nextKey, edge));
                break;
            }

            steps.Add(new Step(edge, next));
            var arrivedFace = edge.FaceAt(nextKey);
            var incident = index.GetIncidentEdges(nextKey);

            if (!IsTwoSided(next))
            {
                // Extremo de la cadena. Cualquier otro cable en un puerto de una cara es físicamente imposible.
                if (incident.Count > 1) diagnostics |= MultipleAttachmentDiagnostic(next);
                break;
            }

            if (CountOnFace(incident, nextKey, arrivedFace) > 1) diagnostics |= TraceDiagnostics.Branching;
            var exitFace = arrivedFace == TraceFace.Front ? TraceFace.Back : TraceFace.Front;
            if (CountOnFace(incident, nextKey, exitFace) > 1) diagnostics |= TraceDiagnostics.Branching;

            current = next;
            edge = FirstOnFace(incident, nextKey, exitFace);
        }

        return steps;
    }

    private static bool IsTwoSided(GraphNode node) =>
        node.Kind is TraceNodeKind.PatchPanelPort or TraceNodeKind.Outlet;

    private static GraphEdge? FirstOnFace(IReadOnlyList<GraphEdge> edges, TraceNodeKey key, TraceFace face)
    {
        foreach (var e in edges)
        {
            if (e.FaceAt(key) == face) return e;
        }
        return null;
    }

    private static int CountOnFace(IReadOnlyList<GraphEdge> edges, TraceNodeKey key, TraceFace face)
    {
        var count = 0;
        foreach (var e in edges)
        {
            if (e.FaceAt(key) == face) count++;
        }
        return count;
    }

    private static int Rank(GraphNode node) => node.Kind switch
    {
        TraceNodeKind.DevicePort => 0,
        TraceNodeKind.PatchPanelPort => 1,
        TraceNodeKind.Outlet => 2,
        _ => 3,
    };

    /// <summary>
    /// Decide si invertir la cadena para dejarla en sentido canónico. El extremo de menor rango
    /// (equipo activo &lt; panel &lt; roseta &lt; equipo final) va primero; en empate (p. ej. uplink equipo ↔ equipo)
    /// el nodo consultado va primero, como en el mock; si no es un extremo, decide la clave menor.
    /// </summary>
    private static bool ShouldReverse(List<GraphNode> nodes, TraceNodeKey queried)
    {
        if (nodes.Count < 2) return false;
        var head = nodes[0];
        var tail = nodes[^1];
        var rh = Rank(head);
        var rt = Rank(tail);
        if (rt != rh) return rt < rh;
        if (head.Key == queried) return false;
        if (tail.Key == queried) return true;
        return tail.Key.CompareTo(head.Key) < 0;
    }

    /// <summary>Completitud estructural (los 5 valores del contrato) sobre la cadena acíclica ya orientada.</summary>
    internal static TraceCompleteness ComputeCompleteness(IReadOnlyList<GraphNode> nodes)
    {
        if (nodes.Count <= 1) return TraceCompleteness.Free;

        var head = nodes[0];
        if (head.Kind != TraceNodeKind.DevicePort)
        {
            // Hay cadena hacia el usuario pero ningún equipo activo en el extremo del rack.
            return TraceCompleteness.MissingPatchCord;
        }

        return nodes[^1].Kind switch
        {
            TraceNodeKind.DevicePort => TraceCompleteness.Complete,      // uplink / troncal entre equipos activos
            TraceNodeKind.Endpoint => TraceCompleteness.Complete,        // con o sin roseta (latiguillo directo)
            TraceNodeKind.Outlet => TraceCompleteness.NoEndpoint,
            _ => TraceCompleteness.NoWallOutlet,                         // termina en panel
        };
    }

    private static TraceChainStatus ComputeStatus(TraceCompleteness completeness, TraceDiagnostics diagnostics)
    {
        if ((diagnostics & TraceDiagnostics.Cycle) != 0) return TraceChainStatus.Cycle;
        if ((diagnostics & (TraceDiagnostics.DanglingEdge | TraceDiagnostics.Branching)) != 0) return TraceChainStatus.Broken;
        // Un enlace caído solo pasa a ser el estado principal si la cadena está estructuralmente completa;
        // una cadena incompleta informa primero de lo que falta (el flag LinkDown se conserva en Diagnostics).
        if ((diagnostics & TraceDiagnostics.LinkDown) != 0 && completeness == TraceCompleteness.Complete)
        {
            return TraceChainStatus.LinkDown;
        }
        return completeness switch
        {
            TraceCompleteness.Complete => TraceChainStatus.Complete,
            TraceCompleteness.MissingPatchCord => TraceChainStatus.MissingPatchCord,
            TraceCompleteness.NoWallOutlet => TraceChainStatus.NoWallOutlet,
            TraceCompleteness.NoEndpoint => TraceChainStatus.NoEndpoint,
            _ => TraceChainStatus.Free,
        };
    }
}
