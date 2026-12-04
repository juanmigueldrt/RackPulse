using RackPulse.Contracts;
using RackPulse.Contracts.Discovery;
using RackPulse.Core.Discovery;
using RackPulse.Core.Traceability;

namespace RackPulse.Tests;

/// <summary>ORC-258: mapeo de puertos y motor de contraste SNMP/LLDP sobre un <see cref="GraphIndex"/> (puro, sin red).</summary>
public sealed class Orc258TopologyDiffTests
{
    private sealed class Fixture
    {
        private readonly List<GraphNode> _nodes = new();
        private readonly List<GraphEdge> _edges = new();
        public readonly List<DocumentedDevice> Devices = new();
        public readonly List<DocumentedEndpoint> Endpoints = new();
        public readonly List<DocumentedVlan> Vlans = new();
        private readonly RackId _rack = new(Guid.NewGuid());

        public DocumentedDevice Add(string name, DeviceKind kind, int ports, Func<int, string?>? label = null, Func<int, string?>? vlan = null)
        {
            var id = new DeviceId(Guid.NewGuid());
            var list = new List<DocumentedPort>();
            for (var n = 1; n <= ports; n++)
            {
                var pid = new PortId(Guid.NewGuid());
                var lbl = label?.Invoke(n);
                var v = vlan?.Invoke(n);
                list.Add(new DocumentedPort(pid, id, n, lbl, true, v));
                _nodes.Add(new PortGraphNode(pid, _rack, "R1", id, name, kind, 1, n, PortMedium.Rj45, PortLinkState.Free, null, v, false, lbl));
            }
            var dev = new DocumentedDevice(id, name, kind, list);
            Devices.Add(dev);
            return dev;
        }

        public void Cable(DocumentedPort a, DocumentedPort b)
            => _edges.Add(new GraphEdge(new TraceEdgeId(Guid.NewGuid()), TraceEdgeKind.PatchCable, TraceNodeKey.ForPort(a.PortId), TraceNodeKey.ForPort(b.PortId)));

        public IReadOnlyList<TopologyDiscrepancy> Diff(ObservedTopology observed)
            => TopologyDiffEngine.Diff(GraphIndex.Build(new TraceabilityGraphSnapshot(_nodes, _edges)), new DocumentedContext(Devices, Endpoints, Vlans), observed);
    }

    private static ObservedTopology Obs(IEnumerable<ObservedDevice>? devices = null, IEnumerable<ObservedLink>? links = null,
        IEnumerable<ObservedPortVlan>? vlans = null, IEnumerable<ObservedFdbEntry>? fdb = null)
        => new((devices ?? Array.Empty<ObservedDevice>()).ToList(), (links ?? Array.Empty<ObservedLink>()).ToList(),
            (vlans ?? Array.Empty<ObservedPortVlan>()).ToList(), (fdb ?? Array.Empty<ObservedFdbEntry>()).ToList());

    private static ObservedLink Link(DocumentedDevice from, string localName, string remoteSys, string remotePort)
        => new(from.Id, localName, null, null, remotePort, null, remoteSys);

    // ------------------------------------------------------------------ PortNameMatcher

    [Fact]
    public void Matcher_ByLabel_ThenTrailingNumber_AndNeverGuesses()
    {
        var dev = new DeviceId(Guid.NewGuid());
        DocumentedPort P(int n, string? label, bool front = true) => new(new PortId(Guid.NewGuid()), dev, n, label, front, null);
        var wan = P(1, "WAN");
        var p12 = P(12, null);
        var back12 = P(12, null, front: false);
        var ports = new[] { wan, p12, back12 };

        Assert.Equal(wan, PortNameMatcher.Match(ports, "wan").Port);
        Assert.Equal(wan, PortNameMatcher.Match(ports, "W-A-N").Port);
        Assert.Equal(p12, PortNameMatcher.Match(ports, "Gi1/0/12").Port); // número final contra puerto frontal
        Assert.Equal(p12, PortNameMatcher.Match(ports, "xx", "Port 12").Port);

        var miss = PortNameMatcher.Match(ports, "Gi1/0/48");
        Assert.False(miss.IsResolved);
        Assert.Equal(PortNameMatcher.Unidentified, miss.Reason);
        Assert.False(PortNameMatcher.Match(ports, "Vlan", null).IsResolved);
        Assert.False(PortNameMatcher.Match(ports).IsResolved);

        // Dos puertos frontales con el mismo número no se adivinan.
        var dup = new[] { P(5, null), P(5, null) };
        Assert.False(PortNameMatcher.Match(dup, "Gi0/5").IsResolved);
        Assert.Equal(12, PortNameMatcher.TrailingNumberOf("Gi1/0/12"));
        Assert.Null(PortNameMatcher.TrailingNumberOf("mgmt"));
    }

    // ------------------------------------------------------------------ Reglas del motor

    [Fact]
    public void Rule1_NeighborConnectedInGraph_NoDiscrepancy()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var b = f.Add("SW-B", DeviceKind.Switch, 4);
        f.Cable(a.Ports[0], b.Ports[1]);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1), new ObservedDevice(b.Id, true, 1) },
            new[] { Link(a, "Gi0/1", "sw-b.local", "Gi0/2") }));
        Assert.Empty(d);
    }

    [Fact]
    public void Rule1_NeighborWithoutCable_IsNewLink_AndDedupedFromBothEnds()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var b = f.Add("SW-B", DeviceKind.Switch, 4);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1), new ObservedDevice(b.Id, true, 1) },
            new[] { Link(a, "Gi0/1", "SW-B", "Gi0/3"), Link(b, "Gi0/3", "SW-A", "Gi0/1") }));
        var link = Assert.Single(d);
        Assert.Equal(DiscoveryProposalKind.NewLink, link.Kind);
        Assert.Equal(a.Ports[0].PortId, link.LocalPortId);
        Assert.Equal(b.Ports[2].PortId, link.RemotePortId);
    }

    [Fact]
    public void Rule1_PortAlreadyCabledElsewhere_IsPortMismatch()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var b = f.Add("SW-B", DeviceKind.Switch, 4);
        var c = f.Add("SW-C", DeviceKind.Switch, 4);
        f.Cable(a.Ports[0], c.Ports[0]);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1) }, new[] { Link(a, "Gi0/1", "SW-B", "Gi0/2") }));
        Assert.Equal(DiscoveryProposalKind.PortMismatch, Assert.Single(d).Kind);
    }

    [Fact]
    public void Rule1_UnidentifiedPort_IsNotGuessed()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        f.Add("SW-B", DeviceKind.Switch, 4);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1) }, new[] { Link(a, "Te9/9/9/99", "SW-B", "Gi0/2") }));
        Assert.Empty(d);
    }

    [Fact]
    public void Rule2_NeighborWithoutDocumentedDevice_IsUndocumentedNeighbor()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1) }, new[] { Link(a, "Gi0/1", "AP-DESCONOCIDO", "eth0") }));
        var u = Assert.Single(d);
        Assert.Equal(DiscoveryProposalKind.UndocumentedNeighbor, u.Kind);
        Assert.Equal("AP-DESCONOCIDO", u.RemoteName);
    }

    [Fact]
    public void Rule3_DocumentedLinkMissingInBothLldpTables_IsReported()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var b = f.Add("SW-B", DeviceKind.Switch, 4);
        var c = f.Add("SW-C", DeviceKind.Switch, 4);
        f.Cable(a.Ports[0], b.Ports[0]);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1), new ObservedDevice(b.Id, true, 1) },
            new[] { Link(a, "Gi0/4", "SW-C", "Gi0/1") })); // LLDP no vacío, pero no ve el enlace documentado
        Assert.Contains(d, x => x.Kind == DiscoveryProposalKind.DocumentedLinkNotObserved);
        Assert.DoesNotContain(d, x => x.Kind == DiscoveryProposalKind.NewLink && x.RemoteDeviceId == b.Id);
        _ = c;
    }

    [Fact]
    public void Rule3_DocumentedLink_ObservedFromOneSide_IsNotReported()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var b = f.Add("SW-B", DeviceKind.Switch, 4);
        f.Cable(a.Ports[0], b.Ports[0]);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1), new ObservedDevice(b.Id, true, 1) },
            new[] { Link(b, "Gi0/1", "SW-A", "Gi0/1") }));
        Assert.Empty(d);
    }

    [Fact]
    public void Rule3_DoesNotInfer_WhenAnEndWasNotQueried_OrLldpWasEmpty()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var b = f.Add("SW-B", DeviceKind.Switch, 4);
        f.Cable(a.Ports[0], b.Ports[0]);
        Assert.Empty(f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 2), new ObservedDevice(b.Id, false, 0) })));
        Assert.Empty(f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 2), new ObservedDevice(b.Id, true, 0) })));
        Assert.Empty(f.Diff(Obs()));
    }

    [Fact]
    public void Rule4_VlanMismatch_Match_Empty_AndNetworkName()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4, vlan: n => n switch { 1 => "VLAN 10", 2 => "10", 3 => "Invitados", _ => null });
        f.Vlans.Add(new DocumentedVlan(30, "Invitados"));
        var dev = new[] { new ObservedDevice(a.Id, true, 0) };
        var d = f.Diff(Obs(dev, vlans: new[]
        {
            new ObservedPortVlan(a.Id, "Gi0/1", null, 10),  // coincide ("VLAN 10")
            new ObservedPortVlan(a.Id, "Gi0/2", null, 20),  // difiere ("10" vs 20)
            new ObservedPortVlan(a.Id, "Gi0/3", null, 30),  // coincide por nombre de red
            new ObservedPortVlan(a.Id, "Gi0/4", null, 40),  // etiqueta vacía → propuesta de relleno
        }));
        Assert.Equal(2, d.Count);
        Assert.All(d, x => Assert.Equal(DiscoveryProposalKind.VlanMismatch, x.Kind));
        var changed = d.Single(x => x.LocalPortId == a.Ports[1].PortId);
        Assert.Equal(20, changed.ObservedVlan);
        Assert.Equal("10", changed.DocumentedVlan);
        var fill = d.Single(x => x.LocalPortId == a.Ports[3].PortId);
        Assert.Null(fill.DocumentedVlan);
        Assert.Equal(40, fill.ObservedVlan);
    }

    [Fact]
    public void Rule5_EndpointOnAccessPort_IsLocated_ButNotOnUplinkOrCrowdedPorts()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        var ep = new DocumentedEndpoint(new EndpointId(Guid.NewGuid()), "PC-01", "AA:BB:CC:00:00:01");
        f.Endpoints.Add(ep);
        var dev = new[] { new ObservedDevice(a.Id, true, 1) };
        var d = f.Diff(Obs(dev, fdb: new[]
        {
            new ObservedFdbEntry(a.Id, "Gi0/1", null, "AA:BB:CC:00:00:01", 10),
            new ObservedFdbEntry(a.Id, "Gi0/2", null, "AA:BB:CC:00:00:01", 10),
            new ObservedFdbEntry(a.Id, "Gi0/2", null, "AA:BB:CC:00:00:02", 10),
            new ObservedFdbEntry(a.Id, "Gi0/2", null, "AA:BB:CC:00:00:03", 10),
        }));
        var located = Assert.Single(d, x => x.Kind == DiscoveryProposalKind.EndpointLocated);
        Assert.Equal(a.Ports[0].PortId, located.LocalPortId);
        Assert.Equal(ep.Id, located.EndpointId);

        // Con un vecino LLDP en el puerto (uplink) tampoco se localiza.
        var up = f.Diff(Obs(dev, new[] { Link(a, "Gi0/1", "X-UNK", "p1") }, fdb: new[] { new ObservedFdbEntry(a.Id, "Gi0/1", null, "AA:BB:CC:00:00:01", 10) }));
        Assert.DoesNotContain(up, x => x.Kind == DiscoveryProposalKind.EndpointLocated);
    }

    [Fact]
    public void NoDiscrepancies_WhenEverythingMatches()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 2, vlan: _ => "VLAN 10");
        var b = f.Add("SW-B", DeviceKind.Switch, 2);
        f.Cable(a.Ports[0], b.Ports[0]);
        var d = f.Diff(Obs(new[] { new ObservedDevice(a.Id, true, 1), new ObservedDevice(b.Id, true, 1) },
            new[] { Link(a, "Gi0/1", "SW-B", "Gi0/1"), Link(b, "Gi0/1", "SW-A", "Gi0/1") },
            new[] { new ObservedPortVlan(a.Id, "Gi0/1", null, 10) }));
        Assert.Empty(d);
    }

    [Fact]
    public void Diff_IsDeterministic()
    {
        var f = new Fixture();
        var a = f.Add("SW-A", DeviceKind.Switch, 4);
        f.Add("SW-B", DeviceKind.Switch, 4);
        var obs = Obs(new[] { new ObservedDevice(a.Id, true, 2) },
            new[] { Link(a, "Gi0/1", "SW-B", "Gi0/1"), Link(a, "Gi0/2", "ZZZ", "x") });
        Assert.Equal(f.Diff(obs).Select(x => x.Fingerprint), f.Diff(obs).Select(x => x.Fingerprint));
    }
}
