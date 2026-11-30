using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;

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

        // Array de tamaño exacto: el DTO se memoriza y se comparte entre hilos, así que no debe ser ampliable.
        var hops = new TraceHopDto[result.Nodes.Count];
        for (var i = 0; i < hops.Length; i++)
        {
            var hop = HopOf(result, i);
            // Edges[i - 1] une Nodes[i - 1] con Nodes[i]: es el cable que «llega» a este salto (ORC-218).
            hops[i] = i > 0 && i - 1 < result.Edges.Count ? hop with { IncomingCable = CableOf(result.Edges[i - 1]) } : hop;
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

        // Arista anterior (une Nodes[i - 1] con Nodes[i]) y arista siguiente (une Nodes[i] con Nodes[i + 1]).
        return PartnerAcross(result, queried, i - 1, i - 1) ?? PartnerAcross(result, queried, i, i + 1) ?? (null, null);
    }

    private static (PortId? Panel, PortId? Device)? PartnerAcross(
        TraceResolutionResult result, PortGraphNode queried, int edgeIndex, int neighbourIndex)
    {
        if (edgeIndex < 0 || edgeIndex >= result.Edges.Count) return null;
        if (neighbourIndex < 0 || neighbourIndex >= result.Nodes.Count) return null;
        var edge = result.Edges[edgeIndex];
        if (edge.Kind != TraceEdgeKind.PatchCable) return null;
        if (queried.IsPatchPanel && edge.FaceAt(queried.Key) != TraceFace.Front) return null;
        if (result.Nodes[neighbourIndex] is not PortGraphNode partner) return null;
        return partner.IsPatchPanel ? (partner.PortId, null) : (null, partner.PortId);
    }

    /// <summary>Tipo, color y estado de una arista, para pintar el cable en el tooltip.</summary>
    /// <param name="edge">Arista.</param>
    /// <returns>Datos visuales del cable.</returns>
    public static CableVisualDto CableOf(GraphEdge edge)
    {
        ArgumentNullException.ThrowIfNull(edge);
        var kind = edge.Kind switch
        {
            TraceEdgeKind.StructuredCabling => TopologyConnectionKind.StructuredCabling,
            TraceEdgeKind.UserDrop => TopologyConnectionKind.UserDrop,
            _ => TopologyConnectionKind.PatchCable,
        };
        var status = edge.CableStatus != CableStatus.Active
            ? edge.CableStatus
            : edge.State == TraceEdgeState.LinkDown ? CableStatus.Faulty : CableStatus.Active;
        return new CableVisualDto(kind, edge.Color, status);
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
        // Mismo orden que el mock: velocidad, VLAN, PoE. Las etiquetas vacías de la base de datos se omiten.
        var details = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(port.SpeedLabel)) details.Add(port.SpeedLabel);
        if (!string.IsNullOrWhiteSpace(port.VlanLabel)) details.Add(port.VlanLabel);
        if (port.PoE) details.Add("PoE");
        return new TraceHopDto(TraceHopKind.RackDevice, $"{port.DeviceName} · Puerto {port.PortNumber}", $"U{port.DevicePositionU}", Freeze(details));
    }

    private static TraceHopDto PanelHop(PortGraphNode panel, bool patched) =>
        new(TraceHopKind.PatchPanel, $"{panel.DeviceName} · Puerto {panel.PortNumber}", patched ? "Latiguillo" : "Sin latiguillo", Array.Empty<string>());

    private static TraceHopDto EndpointHop(EndpointGraphNode endpoint)
    {
        var details = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(endpoint.Ip)) details.Add($"IP {endpoint.Ip}");
        if (!string.IsNullOrWhiteSpace(endpoint.Mac)) details.Add($"MAC {endpoint.Mac}");
        if (!string.IsNullOrWhiteSpace(endpoint.AssignedTo)) details.Add(endpoint.AssignedTo);
        return new TraceHopDto(TraceHopKind.Endpoint, endpoint.Name, KindLabel(endpoint.EndpointKind), Freeze(details));
    }

    private static IReadOnlyList<string> Freeze(List<string> details) =>
        details.Count == 0 ? Array.Empty<string>() : details.ToArray();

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
