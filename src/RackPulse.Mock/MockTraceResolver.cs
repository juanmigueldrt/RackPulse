using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Mock;

/// <summary>
/// Calcula la traza física de un puerto recorriendo los enlaces del modelo:
/// equipo - latiguillo - panel - cableado fijo - roseta - equipo final.
/// Los saltos van siempre desde el lado del rack hacia el usuario, sea cual sea el puerto consultado.
/// </summary>
internal sealed class MockTraceResolver
{
    private readonly MockModel _model;
    private readonly Dictionary<PortId, MockDevice> _deviceByPort = new();
    private readonly Dictionary<PortId, MockPort> _portById = new();
    private readonly Dictionary<OutletId, MockOutlet> _outletById = new();
    private readonly Dictionary<EndpointId, MockEndpoint> _endpointById = new();

    /// <summary>Crea el resolver sobre un modelo de datos simulados.</summary>
    /// <param name="model">Modelo con los enlaces físicos.</param>
    public MockTraceResolver(MockModel model)
    {
        _model = model;
        foreach (var rack in model.Racks)
        {
            foreach (var device in rack.Devices)
            {
                foreach (var port in device.Ports)
                {
                    _deviceByPort[port.Id] = device;
                    _portById[port.Id] = port;
                }
            }
        }
        foreach (var outlet in model.Outlets) _outletById[outlet.Id] = outlet;
        foreach (var endpoint in model.Endpoints) _endpointById[endpoint.Id] = endpoint;
    }

    /// <summary>Etiqueta de VLAN de un puerto RJ45 de switch ocupado; nulo en el resto de casos.</summary>
    /// <param name="portId">Puerto consultado.</param>
    /// <returns>Etiqueta "VLAN 10", "VLAN 20" o "VLAN 30", o nulo.</returns>
    public string? VlanLabelOf(PortId portId)
    {
        var port = _portById[portId];
        var device = _deviceByPort[portId];
        if (port.Medium != PortMedium.Rj45 || IsPanel(device)) return null;
        if (!_model.Cords.TryGetValue(portId, out var partnerId)) return null;
        if (!IsPanel(_deviceByPort[partnerId])) return null; // uplink entre equipos: sin VLAN de acceso

        return EndpointKindBehindPanelPort(partnerId) switch
        {
            EndpointKind.AccessPoint => "VLAN 10",
            EndpointKind.IpCamera => "VLAN 30",
            _ => "VLAN 20",
        };
    }

    /// <summary>Calcula la traza física completa de un puerto.</summary>
    /// <param name="portId">Puerto consultado.</param>
    /// <returns>La traza con sus saltos, completitud y aviso.</returns>
    public PortTraceDto Resolve(PortId portId)
    {
        var device = _deviceByPort[portId];
        var port = _portById[portId];

        if (!_model.Cords.TryGetValue(portId, out var partnerId))
        {
            if (IsPanel(device) && _model.OutletByPanelPort.TryGetValue(portId, out var orphanOutlet))
            {
                // Panel con roseta pero sin latiguillo hacia el switch.
                var hops = new List<TraceHopDto> { PanelHop(device, port, patched: false), OutletHop(_outletById[orphanOutlet]) };
                if (_model.EndpointByOutlet.TryGetValue(orphanOutlet, out var orphanEndpoint))
                {
                    hops.Add(EndpointHop(_endpointById[orphanEndpoint]));
                }
                return new PortTraceDto(portId, hops, TraceCompleteness.MissingPatchCord, "Sin latiguillo hacia switch");
            }

            var self = IsPanel(device) ? PanelHop(device, port, patched: false) : RackHop(device, port);
            return new PortTraceDto(portId, new List<TraceHopDto> { self }, TraceCompleteness.Free, null);
        }

        var partnerDevice = _deviceByPort[partnerId];
        var partnerPort = _portById[partnerId];

        if (!IsPanel(device) && !IsPanel(partnerDevice))
        {
            // Uplink SFP+ entre dos equipos del rack.
            var uplink = new List<TraceHopDto> { RackHop(device, port), RackHop(partnerDevice, partnerPort) };
            return new PortTraceDto(portId, uplink, TraceCompleteness.Complete, null, null, partnerId);
        }

        // Latiguillo entre un equipo del rack y un panel.
        var rackPortId = IsPanel(device) ? partnerId : portId;
        var panelPortId = IsPanel(device) ? portId : partnerId;
        PortId? pairedPanelPort = IsPanel(device) ? null : panelPortId;
        PortId? pairedDevicePort = IsPanel(device) ? rackPortId : null;
        var chain = new List<TraceHopDto>
        {
            RackHop(_deviceByPort[rackPortId], _portById[rackPortId]),
            PanelHop(_deviceByPort[panelPortId], _portById[panelPortId], patched: true),
        };

        if (!_model.OutletByPanelPort.TryGetValue(panelPortId, out var outletId))
        {
            return new PortTraceDto(portId, chain, TraceCompleteness.NoWallOutlet, "Puerto de patch panel sin roseta", pairedPanelPort, pairedDevicePort);
        }

        chain.Add(OutletHop(_outletById[outletId]));
        if (!_model.EndpointByOutlet.TryGetValue(outletId, out var endpointId))
        {
            return new PortTraceDto(portId, chain, TraceCompleteness.NoEndpoint, "Roseta sin equipo conectado", pairedPanelPort, pairedDevicePort);
        }

        chain.Add(EndpointHop(_endpointById[endpointId]));
        return new PortTraceDto(portId, chain, TraceCompleteness.Complete, null, pairedPanelPort, pairedDevicePort);
    }

    private static bool IsPanel(MockDevice device) => device.Kind == DeviceKind.PatchPanel;

    private EndpointKind? EndpointKindBehindPanelPort(PortId panelPortId)
    {
        if (!_model.OutletByPanelPort.TryGetValue(panelPortId, out var outletId)) return null;
        if (!_model.EndpointByOutlet.TryGetValue(outletId, out var endpointId)) return null;
        return _endpointById[endpointId].Kind;
    }

    private TraceHopDto RackHop(MockDevice device, MockPort port)
    {
        var details = new List<string>();
        if (port.SpeedLabel is not null) details.Add(port.SpeedLabel);
        var vlan = VlanLabelOf(port.Id);
        if (vlan is not null) details.Add(vlan);
        if (port.PoE) details.Add("PoE");
        return new TraceHopDto(
            TraceHopKind.RackDevice,
            $"{device.Name} · Puerto {port.Number}",
            $"U{device.PositionU}",
            details);
    }

    private static TraceHopDto PanelHop(MockDevice panel, MockPort port, bool patched) =>
        new(TraceHopKind.PatchPanel, $"{panel.Name} · Puerto {port.Number}", patched ? "Latiguillo" : "Sin latiguillo", Array.Empty<string>());

    private static TraceHopDto OutletHop(MockOutlet outlet) =>
        new(TraceHopKind.WallOutlet, $"Roseta {outlet.Code}", outlet.Location, Array.Empty<string>());

    private static TraceHopDto EndpointHop(MockEndpoint endpoint)
    {
        var details = new List<string> { $"IP {endpoint.Ip}", $"MAC {endpoint.Mac}" };
        if (endpoint.AssignedTo is not null) details.Add(endpoint.AssignedTo);
        return new TraceHopDto(TraceHopKind.Endpoint, endpoint.Name, KindLabel(endpoint.Kind), details);
    }

    private static string KindLabel(EndpointKind kind) => kind switch
    {
        EndpointKind.Pc => "PC",
        EndpointKind.AccessPoint => "Punto de Acceso",
        EndpointKind.IpCamera => "Cámara IP",
        EndpointKind.Printer => "Impresora",
        _ => "Otro",
    };
}
