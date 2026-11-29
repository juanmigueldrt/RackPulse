using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Traceability;

namespace RackPulse.Tests;

/// <summary>Formateo estable de trazas para comparar por valor (los <c>IReadOnlyList</c> de los records comparan por referencia).</summary>
internal static class TraceFormat
{
    public static string Hops(PortTraceDto trace) =>
        string.Join(" | ", trace.Hops.Select(h => $"{h.Kind}:{h.Title}:{h.Subtitle}:[{string.Join(",", h.Details)}]"));

    public static string Full(PortTraceDto trace) =>
        $"{trace.PortId.Value}|{trace.Completeness}|{trace.WarningMessage}|{trace.PatchPanelPortId?.Value}|{trace.PatchedDevicePortId?.Value}|{Hops(trace)}";

    public static string Chain(TraceResolutionResult result) => string.Join(" -> ", result.Nodes.Select(n => n.Key.ToString()));
}

/// <summary>Constructor fluido de snapshots en memoria para el motor de trazabilidad.</summary>
internal sealed class GraphBuilder
{
    private readonly List<GraphNode> _nodes = new();
    private readonly List<GraphEdge> _edges = new();
    private readonly Dictionary<string, DeviceId> _devices = new();
    private int _nextU = 42;

    public GraphBuilder(string rackName = "RACK-TEST")
    {
        RackId = new RackId(Guid.NewGuid());
        RackName = rackName;
    }

    public RackId RackId { get; }

    public string RackName { get; }

    public PortGraphNode Port(
        string device,
        int number,
        DeviceKind kind = DeviceKind.Switch,
        PortMedium medium = PortMedium.Rj45,
        PortLinkState state = PortLinkState.Up,
        bool poe = false)
    {
        if (!_devices.TryGetValue(device, out var deviceId)) _devices[device] = deviceId = new DeviceId(Guid.NewGuid());
        var node = new PortGraphNode(new PortId(Guid.NewGuid()), RackId, RackName, deviceId, device, kind, _nextU--, number, medium, state,
            medium == PortMedium.SfpPlus ? "10GbE SFP+" : "1GbE", null, poe);
        _nodes.Add(node);
        return node;
    }

    public PortGraphNode Panel(string device, int number) => Port(device, number, DeviceKind.PatchPanel, state: PortLinkState.Up);

    public OutletGraphNode Outlet(string code)
    {
        var node = new OutletGraphNode(new OutletId(Guid.NewGuid()), code, "Planta test");
        _nodes.Add(node);
        return node;
    }

    public EndpointGraphNode Endpoint(string name, EndpointKind kind = EndpointKind.Pc)
    {
        var node = new EndpointGraphNode(new EndpointId(Guid.NewGuid()), name, kind, "10.9.9.9", "02:00:00:00:00:01", null);
        _nodes.Add(node);
        return node;
    }

    public GraphEdge Patch(GraphNode a, GraphNode b, TraceEdgeState state = TraceEdgeState.Unknown, TraceFace faceA = TraceFace.Unspecified, TraceFace faceB = TraceFace.Unspecified)
        => Edge(TraceEdgeKind.PatchCable, a.Key, b.Key, faceA, faceB, state);

    public GraphEdge Structured(GraphNode a, GraphNode b, TraceFace faceA = TraceFace.Unspecified, TraceFace faceB = TraceFace.Unspecified)
        => Edge(TraceEdgeKind.StructuredCabling, a.Key, b.Key, faceA, faceB);

    public GraphEdge Drop(GraphNode outlet, GraphNode endpoint) => Edge(TraceEdgeKind.UserDrop, outlet.Key, endpoint.Key);

    public GraphEdge Edge(TraceEdgeKind kind, TraceNodeKey a, TraceNodeKey b, TraceFace faceA = TraceFace.Unspecified, TraceFace faceB = TraceFace.Unspecified, TraceEdgeState state = TraceEdgeState.Unknown)
    {
        var edge = new GraphEdge(new TraceEdgeId(Guid.NewGuid()), kind, a, b, faceA, faceB, state);
        _edges.Add(edge);
        return edge;
    }

    public bool Remove(GraphEdge edge) => _edges.Remove(edge);

    public TraceabilityGraphSnapshot Build() => new(_nodes.ToArray(), _edges.ToArray());

    public GraphIndex Index() => GraphIndex.Build(Build(), 1);
}
