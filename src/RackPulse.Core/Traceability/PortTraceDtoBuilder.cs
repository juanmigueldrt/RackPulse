using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Convierte un <see cref="TraceResolutionResult"/> en el <see cref="PortTraceDto"/> que pinta el tooltip,
/// con los mismos títulos, subtítulos y detalles que el mock de la Fase 1 (<c>MockTraceResolver</c>).
/// </summary>
public static class PortTraceDtoBuilder
{
    /// <summary>Construye la traza del puerto consultado.</summary>
    /// <param name="result">Resolución.</param>
    /// <param name="portId">Puerto al que se atribuye la traza (normalmente el consultado).</param>
    /// <returns>La traza lista para la UI.</returns>
    public static PortTraceDto Build(TraceResolutionResult result, PortId portId)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!result.IsFound)
        {
            return new PortTraceDto(portId, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null);
        }

        var hops = new List<TraceHopDto>(result.Nodes.Count);
        for (var i = 0; i < result.Nodes.Count; i++)
        {
            hops.Add(HopOf(result, i));
        }

        var (patchPanelPortId, patchedDevicePortId) = PatchPartners(result);
        return new PortTraceDto(portId, hops, result.Completeness, result.WarningMessage, patchPanelPortId, patchedDevicePortId);
    }

    /// <summary>
    /// Pareja por latiguillo del nodo consultado (lo que la UI resalta al hacer hover):
    /// desde un equipo activo, el panel (<c>PatchPanelPortId</c>) o el otro equipo de un uplink (<c>PatchedDevicePortId</c>);
    /// desde un panel, el equipo activo (<c>PatchedDevicePortId</c>) o el otro panel (<c>PatchPanelPortId</c>).
    /// </summary>
    private static (PortId? Panel, PortId? Device) PatchPartners(TraceResolutionResult result)
    {
        if (result.QueriedNode is not PortGraphNode queried) return (null, null);
        var i = result.QueriedIndex;

        foreach (var (edgeIndex, neighbourIndex) in new[] { (i - 1, i - 1), (i, i + 1) })
        {
            if (edgeIndex < 0 || edgeIndex >= result.Edges.Count) continue;
            var edge = result.Edges[edgeIndex];
            if (edge.Kind != TraceEdgeKind.PatchCable) continue;
            if (queried.IsPatchPanel && edge.FaceAt(queried.Key) != TraceFace.Front) continue;
            if (result.Nodes[neighbourIndex] is not PortGraphNode partner) continue;
            return partner.IsPatchPanel ? (partner.PortId, null) : (null, partner.PortId);
        }
        return (null, null);
    }

    private static TraceHopDto HopOf(TraceResolutionResult result, int i) => result.Nodes[i] switch
    {
        PortGraphNode { IsPatchPanel: true } panel => PanelHop(panel, HasFrontPatch(result, i)),
        PortGraphNode port => RackHop(port),
        OutletGraphNode outlet => new TraceHopDto(TraceHopKind.WallOutlet, $"Roseta {outlet.Code}", outlet.Location, Array.Empty<string>()),
        EndpointGraphNode endpoint => EndpointHop(endpoint),
        var other => new TraceHopDto(TraceHopKind.RackDevice, other.DisplayName, null, Array.Empty<string>()),
    };

    private static bool HasFrontPatch(TraceResolutionResult result, int i)
    {
        var key = result.Nodes[i].Key;
        if (i > 0 && IsFrontPatch(result.Edges[i - 1], key)) return true;
        return i < result.Edges.Count && IsFrontPatch(result.Edges[i], key);
    }

    private static bool IsFrontPatch(GraphEdge edge, TraceNodeKey key) =>
        edge.Kind == TraceEdgeKind.PatchCable && edge.FaceAt(key) == TraceFace.Front;

    private static TraceHopDto RackHop(PortGraphNode port)
    {
        var details = new List<string>(3);
        if (port.SpeedLabel is not null) details.Add(port.SpeedLabel);
        if (port.VlanLabel is not null) details.Add(port.VlanLabel);
        if (port.PoE) details.Add("PoE");
        return new TraceHopDto(TraceHopKind.RackDevice, $"{port.DeviceName} · Puerto {port.PortNumber}", $"U{port.DevicePositionU}", details);
    }

    private static TraceHopDto PanelHop(PortGraphNode panel, bool patched) =>
        new(TraceHopKind.PatchPanel, $"{panel.DeviceName} · Puerto {panel.PortNumber}", patched ? "Latiguillo" : "Sin latiguillo", Array.Empty<string>());

    private static TraceHopDto EndpointHop(EndpointGraphNode endpoint)
    {
        var details = new List<string>(3);
        if (endpoint.Ip is not null) details.Add($"IP {endpoint.Ip}");
        if (endpoint.Mac is not null) details.Add($"MAC {endpoint.Mac}");
        if (endpoint.AssignedTo is not null) details.Add(endpoint.AssignedTo);
        return new TraceHopDto(TraceHopKind.Endpoint, endpoint.Name, KindLabel(endpoint.EndpointKind), details);
    }

    /// <summary>Etiqueta legible del tipo de equipo final (igual que el mock).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Etiqueta.</returns>
    public static string KindLabel(EndpointKind kind) => kind switch
    {
        EndpointKind.Pc => "PC",
        EndpointKind.AccessPoint => "Punto de Acceso",
        EndpointKind.IpCamera => "Cámara IP",
        EndpointKind.Printer => "Impresora",
        _ => "Otro",
    };
}
