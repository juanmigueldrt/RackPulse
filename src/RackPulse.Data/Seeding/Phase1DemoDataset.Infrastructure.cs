using RackPulse.Contracts;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Seeding;

/// <summary>
/// Réplica determinista de <c>MockDataSeed</c> + <c>MockWorkspaceStore</c> de la Fase 1, expresada como entidades.
/// Infraestructura física: racks, equipos, puertos (Front y Back), rosetas, equipos finales y conexiones.
///
/// Los 8 casos de traza del mock se reproducen con las mismas conexiones (todos en RACK-CPD-01):
/// 1. Completa: SW-Core-01 p14 → PP-01 p14 → R-114 → PC-REC-002.
/// 2. MissingPatchCord: PP-02 p5 → R-128 → AP-P1-SalaReuniones-03, sin latiguillo (SW-Core-01 p29 libre).
/// 3. NoWallOutlet: SW-Core-01 p24 → PP-01 p24, sin cableado estructurado.
/// 4. NoEndpoint: SW-Core-01 p20 → PP-01 p20 → R-120, sin UserDrop.
/// 5. Free: SW-Core-01 p29, sin conexiones.
/// 6. Uplink SFP+: SW-Core-01 p49 ↔ SW-Core-02 p49 (10GbE SFP+).
/// 7. PoE: SW-Core-01 p1 (PoE) → PP-01 p1 → R-101 → CAM-Entrada-01.
/// 8. Simetría: PP-01 p14 forma parte del mismo latiguillo que SW-Core-01 p14.
/// </summary>
internal sealed partial class Phase1DemoDataset
{
    private sealed record Area(string Location, EndpointKind? Kind, string Prefix);

    private static readonly Area[] Areas =
    {
        new("Planta 0 - Entrada", EndpointKind.IpCamera, "CAM-Entrada"),
        new("Planta 0 - Recepción", EndpointKind.Pc, "PC-REC"),
        new("Planta 0 - Almacén", EndpointKind.Printer, "PRN-P0-Almacen"),
        new("Planta 1 - Sala Reuniones", EndpointKind.AccessPoint, "AP-P1-SalaReuniones"),
        new("Planta 1 - Pasillo", EndpointKind.AccessPoint, "AP-P1-Pasillo"),
        new("Planta 1 - Recepción", EndpointKind.Pc, "PC-P1-REC"),
        new("Planta 1 - Cuarto técnico", null, string.Empty),
        new("Planta 2 - Administración", EndpointKind.Pc, "PC-ADM"),
        new("Planta 2 - Contabilidad", EndpointKind.Pc, "PC-CON"),
        new("Planta 2 - Dirección", null, string.Empty),
        new("Planta 2 - Sala de impresión", EndpointKind.Printer, "PRN-P2-Color"),
        new("Planta 2 - Pasillo", EndpointKind.AccessPoint, "AP-P2-Pasillo"),
    };

    private static readonly string[] People =
    {
        "Marta Sánchez", "Javier Ortega", "Lucía Ramírez", "Hugo Medina",
        "Elena Vidal", "Pablo Ibáñez", "Carmen Lozano", "Iván Ruiz",
        "Sara Benítez", "Álvaro Castro", "Nuria Peña", "Diego Molina",
    };

    private static readonly (string Panel, int Ports)[] OutletRanges =
    {
        ("PP-01", 23),
        ("PP-02", 23),
        ("PP-03", 40),
        ("PP-P1-01", 20),
    };

    private const int NoEndpointOutlet = 20;

    // ------------------------------------------------------------------ resultado

    public List<RackEntity> Racks { get; } = new();
    public List<DeviceEntity> Devices { get; } = new();
    public List<PortEntity> Ports { get; } = new();
    public List<OutletEntity> Outlets { get; } = new();
    public List<EndpointEntity> Endpoints { get; } = new();
    public List<ConnectionEntity> Connections { get; } = new();

    // ------------------------------------------------------------------ estado de construcción

    private readonly Dictionary<Guid, DeviceEntity> _deviceByPort = new();
    private readonly Dictionary<Guid, PortEntity> _frontPortById = new();
    private readonly Dictionary<Guid, Guid> _cords = new();
    private readonly List<(Guid A, Guid B)> _links = new();
    private readonly Dictionary<Guid, OutletEntity> _outletByPanelPort = new();
    private readonly Dictionary<Guid, Guid> _panelPortByOutlet = new();
    private readonly Dictionary<Guid, EndpointEntity> _endpointByOutlet = new();
    private readonly HashSet<Guid> _disabledPorts = new();

    /// <summary>Construye el conjunto completo de datos demo.</summary>
    /// <param name="includePerfRack">Si es verdadero añade RACK-PERF-42U (1.616 puertos), como el mock con RACKPULSE_PERF=1.</param>
    public static Phase1DemoDataset Build(bool includePerfRack)
    {
        var d = new Phase1DemoDataset();
        d.BuildInfrastructure(includePerfRack);
        d.BuildInventory();
        d.BuildSites();
        d.BuildNetworks();
        d.BuildPortAssignments();
        d.BuildTemplates();
        d.BuildUsers();
        d.BuildProjects();
        d.BuildBilling();
        d.BuildActivity();
        d.BuildSettings();
        return d;
    }

    private void BuildInfrastructure(bool includePerfRack)
    {
        // Rack A: RACK-CPD-01 (42U).
        var rackA = AddRack("RACK-CPD-01", "Planta 0 - CPD", 42);
        ActiveDevice(rackA, "RT-Edge-01", DeviceKind.Router, "Router 8 RJ45 + 2 SFP+", 42, 8, 2, false);
        ActiveDevice(rackA, "SW-Core-01", DeviceKind.Switch, "Switch 48 PoE + 4 SFP+", 38, 48, 4, true);
        ActiveDevice(rackA, "SW-Core-02", DeviceKind.Switch, "Switch 48 + 4 SFP+", 37, 48, 4, false);
        PanelDevice(rackA, "PP-01", "Patch Panel Cat6 24p", 35, 1, 24);
        PanelDevice(rackA, "PP-02", "Patch Panel Cat6 24p", 34, 1, 24);
        ActiveDevice(rackA, "SW-Access-01", DeviceKind.Switch, "Switch 24 PoE + 2 SFP+", 32, 24, 2, true);
        PanelDevice(rackA, "PP-03", "Patch Panel Cat6 48p 2U", 29, 2, 48);

        // Rack B: RACK-P1-01 (24U).
        var rackB = AddRack("RACK-P1-01", "Planta 1 - Cuarto técnico", 24);
        ActiveDevice(rackB, "RT-P1-01", DeviceKind.Router, "Router 8 RJ45 + 2 SFP+", 24, 8, 2, false);
        ActiveDevice(rackB, "SW-P1-01", DeviceKind.Switch, "Switch 24 PoE + 2 SFP+", 20, 24, 2, true);
        PanelDevice(rackB, "PP-P1-01", "Patch Panel Cat6 24p", 18, 1, 24);

        // Latiguillos switch-panel del rack A.
        for (var p = 1; p <= 24; p++) Link("SW-Core-01", p, "PP-01", p);
        for (var p = 25; p <= 36; p++)
        {
            if (p != 29) Link("SW-Core-01", p, "PP-02", p - 24); // SW-Core-01 p29 queda libre (caso Free)
        }
        for (var p = 1; p <= 24; p++) Link("SW-Core-02", p, "PP-03", p);
        for (var p = 25; p <= 34; p++) Link("SW-Core-02", p, "PP-02", p - 12);
        for (var p = 1; p <= 16; p++) Link("SW-Access-01", p, "PP-03", p + 24);

        // Uplinks SFP+ del rack A.
        Link("SW-Core-01", 49, "SW-Core-02", 49);
        Link("SW-Core-01", 50, "SW-Access-01", 25);
        Link("SW-Core-02", 50, "SW-Access-01", 26);
        Link("SW-Core-01", 51, "RT-Edge-01", 9);

        // Rack B.
        for (var p = 1; p <= 16; p++) Link("SW-P1-01", p, "PP-P1-01", p);
        Link("SW-P1-01", 25, "RT-P1-01", 9);

        // Rosetas y equipos finales (orden global k = 1..N).
        var nameCounters = new Dictionary<string, int>();
        var hostCounters = new Dictionary<int, int>();
        var k = 0;
        foreach (var (panel, ports) in OutletRanges)
        {
            for (var n = 1; n <= ports; n++)
            {
                k++;
                var code = $"R-{100 + k}";
                var area = Areas[(k - 1) % Areas.Length];
                var outlet = AddOutlet(code, area.Location, panel, n);

                if (area.Kind is null || k == NoEndpointOutlet) continue;
                var kind = area.Kind.Value;

                var count = nameCounters.GetValueOrDefault(area.Prefix) + 1;
                nameCounters[area.Prefix] = count;
                var name = kind == EndpointKind.Pc ? $"{area.Prefix}-{count:000}" : $"{area.Prefix}-{count:00}";

                var subnet = SubnetOf(kind);
                var host = hostCounters.GetValueOrDefault(subnet, 10) + 1;
                hostCounters[subnet] = host;

                var index = Endpoints.Count + 1;
                var mac = $"02:4E:4D:00:{(index >> 8) & 0xFF:X2}:{index & 0xFF:X2}";
                AddEndpoint(outlet, name, kind, $"10.1.{subnet}.{host}", mac, AssignedFor(area, kind, count, index));
            }
        }

        if (includePerfRack) AddPerfRack42U();

        _disabledPorts.Add(PortOf("SW-Core-02", 47));
        _disabledPorts.Add(PortOf("SW-Core-02", 48));

        ResolvePortStates();
        AddBackPanelPorts();
        AddConnections();
    }

    private void AddPerfRack42U()
    {
        var rack = AddRack("RACK-PERF-42U", "CPD Benchmark (42U · 1.616 puertos)", 42);
        ActiveDevice(rack, "RT-PERF-01", DeviceKind.Router, "Router 8 RJ45", 42, 8, 0, false);
        ActiveDevice(rack, "RT-PERF-02", DeviceKind.Router, "Router 8 RJ45", 41, 8, 0, false);

        var u = 40;
        for (var i = 1; i <= 16; i++)
        {
            var swName = $"SW-PERF-{i:00}";
            var ppName = $"PP-PERF-{i:00}";
            ActiveDevice(rack, swName, DeviceKind.Switch, "Switch 48 PoE + 4 SFP+", u--, 48, 4, i % 2 == 1);
            PanelDevice(rack, ppName, "Patch Panel Cat6A 48p 1U", u--, 1, 48);

            for (var p = 1; p <= 48; p++)
            {
                var outletCode = $"RP-{i:00}-{p:00}";
                if (p <= 34)
                {
                    Link(swName, p, ppName, p);
                    var area = Areas[(i * 48 + p) % Areas.Length];
                    var outlet = AddOutlet(outletCode, area.Location, ppName, p);
                    var epName = $"EP-PERF-{i:00}-{p:00}";
                    AddEndpoint(outlet, epName, area.Kind ?? EndpointKind.Pc, $"10.2.{i}.{p + 10}", $"02:4E:4D:{i:X2}:00:{p:X2}", "Benchmark M2-11");
                }
                else if (p <= 38)
                {
                    var outlet = AddOutlet(outletCode, "Planta Perf - Zona B", ppName, p);
                    var epName = $"EP-PERF-ORPHAN-{i:00}-{p:00}";
                    AddEndpoint(outlet, epName, EndpointKind.Pc, $"10.2.{i}.{p + 10}", $"02:4E:4D:{i:X2}:01:{p:X2}", "Sin latiguillo");
                }
                else if (p <= 41)
                {
                    Link(swName, p, ppName, p);
                }
                else if (p <= 44)
                {
                    Link(swName, p, ppName, p);
                    AddOutlet(outletCode, "Planta Perf - Zona C", ppName, p);
                }
            }

            if (i < 16) Link(swName, 49, $"SW-PERF-{i + 1:00}", 50);
        }
    }

    // ------------------------------------------------------------------ constructores de filas

    private RackEntity AddRack(string name, string location, int heightU)
    {
        var rack = new RackEntity { Id = SeedIds.Network($"rack:{name}"), Name = name, Location = location, HeightU = heightU };
        Racks.Add(rack);
        return rack;
    }

    private void ActiveDevice(RackEntity rack, string name, DeviceKind kind, string model, int positionU, int rj45Count, int sfpCount, bool poe)
    {
        var device = AddDevice(rack, name, kind, model, positionU, 1);
        for (var n = 1; n <= rj45Count; n++)
        {
            var row = kind == DeviceKind.Switch && n % 2 == 0 ? 1 : 0;
            var column = kind == DeviceKind.Switch ? (n - 1) / 2 : n - 1;
            AddFrontPort(device, n, PortMedium.Rj45, "1GbE", poe, row, column);
        }
        for (var i = 0; i < sfpCount; i++)
        {
            var n = rj45Count + 1 + i;
            var column = kind == DeviceKind.Switch ? rj45Count / 2 + i : n - 1;
            AddFrontPort(device, n, PortMedium.SfpPlus, "10GbE SFP+", false, 0, column);
        }
    }

    private void PanelDevice(RackEntity rack, string name, string model, int positionU, int heightU, int ports)
    {
        var device = AddDevice(rack, name, DeviceKind.PatchPanel, model, positionU, heightU);
        for (var n = 1; n <= ports; n++)
        {
            var second = ports > 24 && n > 24;
            AddFrontPort(device, n, PortMedium.Rj45, null, false, second ? 1 : 0, second ? n - 25 : n - 1);
        }
    }

    private DeviceEntity AddDevice(RackEntity rack, string name, DeviceKind kind, string model, int positionU, int heightU)
    {
        var device = new DeviceEntity
        {
            Id = SeedIds.Network($"device:{name}"),
            RackId = rack.Id,
            Name = name,
            Kind = kind,
            Model = model,
            PositionU = positionU,
            HeightU = heightU,
        };
        Devices.Add(device);
        return device;
    }

    private void AddFrontPort(DeviceEntity device, int number, PortMedium medium, string? speed, bool poe, int row, int column)
    {
        var port = new PortEntity
        {
            Id = PortOf(device.Name, number),
            DeviceId = device.Id,
            Face = RackFace.Front,
            Number = number,
            Medium = medium,
            State = PortLinkState.Free,
            SpeedLabel = speed,
            PoE = poe,
            Row = row,
            Column = column,
        };
        Ports.Add(port);
        _frontPortById[port.Id] = port;
        _deviceByPort[port.Id] = device;
    }

    private OutletEntity AddOutlet(string code, string location, string panel, int panelPort)
    {
        var outlet = new OutletEntity { Id = SeedIds.Network($"outlet:{code}"), Code = code, Location = location };
        Outlets.Add(outlet);
        var portId = PortOf(panel, panelPort);
        _outletByPanelPort[portId] = outlet;
        _panelPortByOutlet[outlet.Id] = portId;
        return outlet;
    }

    private void AddEndpoint(OutletEntity outlet, string name, EndpointKind kind, string ip, string mac, string? assignedTo)
    {
        var endpoint = new EndpointEntity
        {
            Id = SeedIds.Network($"endpoint:{name}"),
            Name = name,
            Kind = kind,
            Ip = ip,
            Mac = mac,
            AssignedTo = assignedTo,
        };
        Endpoints.Add(endpoint);
        _endpointByOutlet[outlet.Id] = endpoint;
    }

    private void Link(string deviceA, int portA, string deviceB, int portB)
    {
        var a = PortOf(deviceA, portA);
        var b = PortOf(deviceB, portB);
        _cords[a] = b;
        _cords[b] = a;
        _links.Add((a, b));
    }

    // ------------------------------------------------------------------ estados, regleta trasera y conexiones

    /// <summary>Estado y VLAN de cada puerto frontal, con las mismas reglas que MockTraceResolver/MockNetworkDataService.</summary>
    private void ResolvePortStates()
    {
        foreach (var port in _frontPortById.Values)
        {
            port.State = _disabledPorts.Contains(port.Id) ? PortLinkState.Disabled : StateOf(port.Id);
            port.VlanLabel = VlanLabelOf(port);
        }
    }

    private PortLinkState StateOf(Guid portId)
    {
        var device = _deviceByPort[portId];
        if (!_cords.TryGetValue(portId, out var partnerId))
        {
            return IsPanel(device) && _outletByPanelPort.ContainsKey(portId) ? PortLinkState.Down : PortLinkState.Free; // MissingPatchCord (Incompleto) | Free
        }

        var partner = _deviceByPort[partnerId];
        if (!IsPanel(device) && !IsPanel(partner)) return PortLinkState.Up; // uplink

        var panelPortId = IsPanel(device) ? portId : partnerId;
        if (!_outletByPanelPort.TryGetValue(panelPortId, out var outlet)) return PortLinkState.Down; // NoWallOutlet (Incompleto)
        return _endpointByOutlet.ContainsKey(outlet.Id) ? PortLinkState.Up : PortLinkState.Down; // Complete | NoEndpoint (Incompleto)
    }

    private string? VlanLabelOf(PortEntity port)
    {
        var device = _deviceByPort[port.Id];
        if (port.Medium != PortMedium.Rj45 || IsPanel(device)) return null;
        if (!_cords.TryGetValue(port.Id, out var partnerId)) return null;
        if (!IsPanel(_deviceByPort[partnerId])) return null;

        EndpointKind? kind = _outletByPanelPort.TryGetValue(partnerId, out var outlet) && _endpointByOutlet.TryGetValue(outlet.Id, out var endpoint)
            ? endpoint.Kind
            : null;
        return kind switch
        {
            EndpointKind.AccessPoint => "VLAN 10",
            EndpointKind.IpCamera => "VLAN 30",
            _ => "VLAN 20",
        };
    }

    /// <summary>Regleta punch-down trasera de cada panel (MockWorkspaceStore.SeedRacks): Up si tiene roseta.</summary>
    private void AddBackPanelPorts()
    {
        foreach (var front in Ports.Where(p => IsPanel(_deviceByPort[p.Id])).ToList())
        {
            var device = _deviceByPort[front.Id];
            Ports.Add(new PortEntity
            {
                Id = BackPortOf(device.Name, front.Number),
                DeviceId = device.Id,
                Face = RackFace.Back,
                Number = front.Number,
                Medium = PortMedium.Rj45,
                State = _outletByPanelPort.ContainsKey(front.Id) ? PortLinkState.Up : PortLinkState.Free,
                PoE = false,
                Row = front.Row,
                Column = front.Column,
            });
        }
    }

    private void AddConnections()
    {
        foreach (var (a, b) in _links)
        {
            var pa = _frontPortById[a];
            var pb = _frontPortById[b];
            var da = _deviceByPort[a];
            var db = _deviceByPort[b];
            Connections.Add(new ConnectionEntity
            {
                Id = SeedIds.Data($"connection:patch:{a}"),
                Kind = ConnectionKind.PatchCable,
                FromPortId = a,
                ToPortId = b,
                Face = RackFace.Front,
                Category = pa.Medium == PortMedium.SfpPlus ? "SFP+" : "Cat6",
                Label = $"{da.Name} p{pa.Number} → {db.Name} p{pb.Number}",
            });
        }

        foreach (var outlet in Outlets)
        {
            var frontId = _panelPortByOutlet[outlet.Id];
            var panel = _deviceByPort[frontId];
            var number = _frontPortById[frontId].Number;
            Connections.Add(new ConnectionEntity
            {
                Id = SeedIds.Data($"connection:structured:{outlet.Id}"),
                Kind = ConnectionKind.StructuredCabling,
                FromPortId = BackPortOf(panel.Name, number),
                ToOutletId = outlet.Id,
                Face = RackFace.Back,
                Category = panel.Model.Contains("Cat6A", StringComparison.Ordinal) ? "Cat6A" : "Cat6",
                Label = $"{panel.Name} p{number} → {outlet.Code}",
            });

            if (_endpointByOutlet.TryGetValue(outlet.Id, out var endpoint))
            {
                Connections.Add(new ConnectionEntity
                {
                    Id = SeedIds.Data($"connection:drop:{outlet.Id}"),
                    Kind = ConnectionKind.UserDrop,
                    FromOutletId = outlet.Id,
                    ToEndpointId = endpoint.Id,
                    Label = $"{outlet.Code} → {endpoint.Name}",
                });
            }
        }
    }

    // ------------------------------------------------------------------ utilidades

    private static bool IsPanel(DeviceEntity device) => device.Kind == DeviceKind.PatchPanel;

    private static string AssignedFor(Area area, EndpointKind kind, int count, int index) => kind switch
    {
        EndpointKind.Pc when area.Location.Contains("Recepción") => $"Recepción · Puesto {count}",
        EndpointKind.Pc => People[index % People.Length],
        EndpointKind.IpCamera => "Seguridad",
        _ => "Uso compartido",
    };

    private static int SubnetOf(EndpointKind kind) => kind switch
    {
        EndpointKind.AccessPoint => 10,
        EndpointKind.IpCamera => 30,
        _ => 20,
    };

    private static Guid PortOf(string device, int number) => SeedIds.Network($"port:{device}:{number}");

    private static Guid BackPortOf(string device, int number) => SeedIds.Workspace($"back-port:{device}:{number}");

    /// <summary>Panel y puerto frontal cableados a una roseta.</summary>
    private (DeviceEntity Panel, PortEntity Port)? PanelOf(Guid outletId)
        => _panelPortByOutlet.TryGetValue(outletId, out var portId) ? (_deviceByPort[portId], _frontPortById[portId]) : null;

    private EndpointEntity? EndpointOf(Guid outletId) => _endpointByOutlet.GetValueOrDefault(outletId);
}
