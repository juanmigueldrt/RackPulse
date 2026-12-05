using System.Collections.ObjectModel;
using RackPulse.Core.Collections;
using RackPulse.Contracts;
using RackPulse.Core.Traceability;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Reports;
using RackPulse.Data.Traceability;

namespace RackPulse.Tests;

/// <summary>
/// OPT-A2 · ORC-239 — Tests deterministas (sin base de datos ni UI) de los helpers puros extraídos en la refactorización:
/// <see cref="ObservableCollectionSync"/>, <see cref="PortStateSynchronizer.ComputeStates"/>, los builders de
/// <see cref="PdfReportDataLoader"/> y <see cref="SqliteTraceabilityGraphSource.BuildNodes"/> /
/// <see cref="SqliteTraceabilityGraphSource.BuildEdges"/>.
/// </summary>
public sealed class OptA2RefactorHelpersTests
{
    // =============================================================== ObservableCollectionSync

    private sealed class Item
    {
        public Item(string name) => Name = name;

        public string Name { get; }

        public override string ToString() => Name;
    }

    private static readonly Item A = new("a"), B = new("b"), C = new("c"), D = new("d"), E = new("e");

    private static void AssertSame(IReadOnlyList<Item> expected, ObservableCollection<Item> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Same(expected[i], actual[i]);
        }
    }

    [Fact]
    public void Sync_EmptyTarget_InsertsAllInOrder()
    {
        var target = new ObservableCollection<Item>();
        ObservableCollectionSync.Sync(target, new[] { A, B, C });
        AssertSame(new[] { A, B, C }, target);
    }

    [Fact]
    public void Sync_EmptyDesired_ClearsTarget()
    {
        var target = new ObservableCollection<Item> { A, B, C };
        ObservableCollectionSync.Sync(target, Array.Empty<Item>());
        Assert.Empty(target);
    }

    [Fact]
    public void Sync_FilterSubsequence_OnlyRemovesWithoutReset()
    {
        var target = new ObservableCollection<Item> { A, B, C, D, E };
        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);

        ObservableCollectionSync.Sync(target, new[] { A, C, E });

        AssertSame(new[] { A, C, E }, target);
        Assert.Equal(2, actions.Count);
        Assert.All(actions, a => Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Remove, a));
    }

    [Fact]
    public void Sync_WidenFilter_InsertsInPlace()
    {
        var target = new ObservableCollection<Item> { B, D };
        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);

        ObservableCollectionSync.Sync(target, new[] { A, B, C, D, E });

        AssertSame(new[] { A, B, C, D, E }, target);
        Assert.Equal(3, actions.Count);
        Assert.All(actions, a => Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, a));
    }

    [Fact]
    public void Sync_Reorder_UsesMoveWithoutDuplicates()
    {
        var target = new ObservableCollection<Item> { A, B, C };
        var actions = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        target.CollectionChanged += (_, e) => actions.Add(e.Action);

        ObservableCollectionSync.Sync(target, new[] { C, A, B });

        AssertSame(new[] { C, A, B }, target);
        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Add, actions);
        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, actions);
    }

    [Fact]
    public void Sync_MixedInsertRemoveMove_ReachesDesired()
    {
        var target = new ObservableCollection<Item> { A, B, C, D };
        ObservableCollectionSync.Sync(target, new[] { D, E, B });
        AssertSame(new[] { D, E, B }, target);
    }

    [Fact]
    public void Sync_IsIdempotent()
    {
        var target = new ObservableCollection<Item> { A, C };
        var desired = new[] { A, B, C };
        ObservableCollectionSync.Sync(target, desired);

        var changes = 0;
        target.CollectionChanged += (_, _) => changes++;
        ObservableCollectionSync.Sync(target, desired);

        AssertSame(desired, target);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Sync_ComparesByReference()
    {
        var twin = new Item("a");
        var target = new ObservableCollection<Item> { A };
        ObservableCollectionSync.Sync(target, new[] { twin });
        Assert.Single(target);
        Assert.Same(twin, target[0]);
    }

    // =============================================================== PortStateSynchronizer.ComputeStates

    private static readonly Guid SwitchDev = Guid.NewGuid(), Switch2Dev = Guid.NewGuid(), PanelDev = Guid.NewGuid();

    private static PortStateSynchronizer.PortRow Active(Guid id, int number = 1, Guid? device = null) =>
        new(id, device ?? SwitchDev, RackFace.Front, number, IsPanel: false);

    private static PortStateSynchronizer.PortRow Panel(Guid id, RackFace face, int number = 1) =>
        new(id, PanelDev, face, number, IsPanel: true);

    private static Dictionary<Guid, PortStateSynchronizer.PortRow> Info(params PortStateSynchronizer.PortRow[] rows) =>
        rows.ToDictionary(r => r.Id);

    private static void Patch(PortStateSynchronizer.CablingSnapshot c, Guid a, Guid b, ConnectionStatus status = ConnectionStatus.Active)
    {
        c.Patch[a] = (b, status);
        c.Patch[b] = (a, status);
    }

    /// <summary>Switch p1 → panel frontal 1 / regleta trasera 1 → roseta (con o sin equipo final).</summary>
    private static (Dictionary<Guid, PortStateSynchronizer.PortRow> Info, PortStateSynchronizer.CablingSnapshot Cabling, Guid Sw, Guid Front, Guid Back, Guid Outlet)
        Chain(ConnectionStatus patch = ConnectionStatus.Active, ConnectionStatus? drop = ConnectionStatus.Active, ConnectionStatus structured = ConnectionStatus.Active)
    {
        Guid sw = Guid.NewGuid(), front = Guid.NewGuid(), back = Guid.NewGuid(), outlet = Guid.NewGuid();
        var cabling = new PortStateSynchronizer.CablingSnapshot();
        Patch(cabling, sw, front, patch);
        cabling.Structured[back] = (outlet, structured);
        if (drop is { } d) cabling.Drops[outlet] = d;
        return (Info(Active(sw), Panel(front, RackFace.Front), Panel(back, RackFace.Back)), cabling, sw, front, back, outlet);
    }

    [Fact]
    public void ComputeStates_ActiveWithoutCable_IsFree()
    {
        var sw = Guid.NewGuid();
        var states = PortStateSynchronizer.ComputeStates(Info(Active(sw)), new PortStateSynchronizer.CablingSnapshot());
        Assert.Equal(PortLinkState.Free, states[sw]);
    }

    [Fact]
    public void ComputeStates_UplinkBetweenActives_IsUp_AndPlannedCableIsPlanned()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var cabling = new PortStateSynchronizer.CablingSnapshot();
        Patch(cabling, a, b);
        var states = PortStateSynchronizer.ComputeStates(Info(Active(a), Active(b, device: Switch2Dev)), cabling);
        Assert.Equal(PortLinkState.Up, states[a]);
        Assert.Equal(PortLinkState.Up, states[b]);

        var planned = new PortStateSynchronizer.CablingSnapshot();
        Patch(planned, a, b, ConnectionStatus.Planned);
        states = PortStateSynchronizer.ComputeStates(Info(Active(a), Active(b, device: Switch2Dev)), planned);
        Assert.Equal(PortLinkState.Planned, states[a]);
        Assert.Equal(PortLinkState.Planned, states[b]);
    }

    [Fact]
    public void ComputeStates_CompleteChain_IsUpEverywhere()
    {
        var x = Chain();
        var states = PortStateSynchronizer.ComputeStates(x.Info, x.Cabling);
        Assert.Equal(PortLinkState.Up, states[x.Sw]);
        Assert.Equal(PortLinkState.Up, states[x.Front]);
        Assert.Equal(PortLinkState.Up, states[x.Back]);
    }

    [Fact]
    public void ComputeStates_OutletWithoutEndpoint_ActiveAndFrontDown_BackUp()
    {
        var x = Chain(drop: null);
        var states = PortStateSynchronizer.ComputeStates(x.Info, x.Cabling);
        Assert.Equal(PortLinkState.Down, states[x.Sw]);
        Assert.Equal(PortLinkState.Down, states[x.Front]);
        Assert.Equal(PortLinkState.Up, states[x.Back]);
    }

    [Theory]
    [InlineData(ConnectionStatus.Planned, PortLinkState.Planned)]
    [InlineData(ConnectionStatus.Faulty, PortLinkState.Faulty)]
    public void ComputeStates_NonActiveDrop_ReflectsDocumentedCableStatus(ConnectionStatus drop, PortLinkState expected)
    {
        var x = Chain(drop: drop);
        var states = PortStateSynchronizer.ComputeStates(x.Info, x.Cabling);
        Assert.Equal(expected, states[x.Sw]);
        Assert.Equal(expected, states[x.Front]);
    }

    [Theory]
    [InlineData(true, new[] { ConnectionStatus.Active, ConnectionStatus.Faulty, ConnectionStatus.Planned }, PortLinkState.Faulty)]
    [InlineData(false, new[] { ConnectionStatus.Planned, ConnectionStatus.Active }, PortLinkState.Planned)]
    [InlineData(false, new[] { ConnectionStatus.Active, ConnectionStatus.Active }, PortLinkState.Down)]
    [InlineData(true, new[] { ConnectionStatus.Active, ConnectionStatus.Active }, PortLinkState.Up)]
    [InlineData(false, new[] { ConnectionStatus.Faulty }, PortLinkState.Faulty)]
    public void Combine_Precedence_FaultyOverPlannedOverIncompleteOverUp(bool complete, ConnectionStatus[] statuses, PortLinkState expected)
        => Assert.Equal(expected, PortStateSynchronizer.Combine(complete, statuses));

    [Fact]
    public void ComputeStates_FaultyPatchOnCompleteChain_IsFaulty()
    {
        var x = Chain(patch: ConnectionStatus.Faulty);
        var states = PortStateSynchronizer.ComputeStates(x.Info, x.Cabling);
        Assert.Equal(PortLinkState.Faulty, states[x.Sw]);
        Assert.Equal(PortLinkState.Faulty, states[x.Front]);
        Assert.Equal(PortLinkState.Up, states[x.Back]);
    }

    [Fact]
    public void ComputeStates_FaultyStructured_BackFaulty_ChainFaulty()
    {
        var x = Chain(structured: ConnectionStatus.Faulty);
        var states = PortStateSynchronizer.ComputeStates(x.Info, x.Cabling);
        Assert.Equal(PortLinkState.Faulty, states[x.Back]);
        Assert.Equal(PortLinkState.Faulty, states[x.Front]);
        Assert.Equal(PortLinkState.Faulty, states[x.Sw]);
    }

    [Fact]
    public void ComputeStates_PanelFrontWithoutPatch_DownIfOutlet_FreeOtherwise()
    {
        Guid front = Guid.NewGuid(), back = Guid.NewGuid(), outlet = Guid.NewGuid();
        var withOutlet = new PortStateSynchronizer.CablingSnapshot();
        withOutlet.Structured[back] = (outlet, ConnectionStatus.Active);
        var info = Info(Panel(front, RackFace.Front), Panel(back, RackFace.Back));

        Assert.Equal(PortLinkState.Down, PortStateSynchronizer.ComputeStates(info, withOutlet)[front]);

        var states = PortStateSynchronizer.ComputeStates(info, new PortStateSynchronizer.CablingSnapshot());
        Assert.Equal(PortLinkState.Free, states[front]);
        Assert.Equal(PortLinkState.Free, states[back]);
    }

    [Fact]
    public void ComputeStates_BackOnlyPanelPort_ActsAsPatchFace()
    {
        // Panel sin puerto frontal: el trasero es el único y se trata como cara de latiguillo.
        Guid sw = Guid.NewGuid(), back = Guid.NewGuid(), outlet = Guid.NewGuid();
        var cabling = new PortStateSynchronizer.CablingSnapshot();
        Patch(cabling, sw, back);
        cabling.Structured[back] = (outlet, ConnectionStatus.Active);
        cabling.Drops[outlet] = ConnectionStatus.Active;

        var states = PortStateSynchronizer.ComputeStates(Info(Active(sw), Panel(back, RackFace.Back)), cabling);
        Assert.Equal(PortLinkState.Up, states[back]);
        Assert.Equal(PortLinkState.Up, states[sw]);
    }

    [Fact]
    public void ComputeStates_ActiveDirectToOutlet_UpOnlyWithEndpoint()
    {
        Guid sw = Guid.NewGuid(), outlet = Guid.NewGuid();
        var cabling = new PortStateSynchronizer.CablingSnapshot();
        cabling.Structured[sw] = (outlet, ConnectionStatus.Active);
        var info = Info(Active(sw));

        Assert.Equal(PortLinkState.Down, PortStateSynchronizer.ComputeStates(info, cabling)[sw]);
        cabling.Drops[outlet] = ConnectionStatus.Active;
        Assert.Equal(PortLinkState.Up, PortStateSynchronizer.ComputeStates(info, cabling)[sw]);
    }

    [Fact]
    public void ComputeStates_PartnerOutsideClosure_CapsByCableStatus()
    {
        Guid sw = Guid.NewGuid(), unknown = Guid.NewGuid();
        var cabling = new PortStateSynchronizer.CablingSnapshot();
        Patch(cabling, sw, unknown);
        Assert.Equal(PortLinkState.Up, PortStateSynchronizer.ComputeStates(Info(Active(sw)), cabling)[sw]);
    }

    // =============================================================== PdfReportDataLoader (builders puros)

    [Fact]
    public void OrderHierarchy_SortsFloorsRoomsAndRacks()
    {
        var site = Guid.NewGuid();
        var f0 = new FloorEntity { Id = Guid.NewGuid(), SiteId = site, Name = "Planta B", Level = 0 };
        var f1 = new FloorEntity { Id = Guid.NewGuid(), SiteId = site, Name = "Planta A", Level = 1 };
        var defaultRoom = new RoomEntity { Id = Guid.NewGuid(), FloorId = f0.Id, Name = "General", IsDefault = true, SortOrder = 0 };
        var r0b = new RoomEntity { Id = Guid.NewGuid(), FloorId = f0.Id, Name = "Sala B", SortOrder = 1 };
        var r0a = new RoomEntity { Id = Guid.NewGuid(), FloorId = f0.Id, Name = "Sala A", SortOrder = 1 };
        var r1 = new RoomEntity { Id = Guid.NewGuid(), FloorId = f1.Id, Name = "Sala 1", SortOrder = 0 };
        var rackNoFloor = new RackEntity { Id = Guid.NewGuid(), Name = "AAA sin ubicar" };
        var rackF1 = new RackEntity { Id = Guid.NewGuid(), Name = "R1", FloorId = f1.Id, RoomId = r1.Id };
        var rackF0RoomA = new RackEntity { Id = Guid.NewGuid(), Name = "R-z", FloorId = f0.Id, RoomId = r0a.Id };
        var rackF0NoRoom = new RackEntity { Id = Guid.NewGuid(), Name = "R-a", FloorId = f0.Id };

        var h = PdfReportDataLoader.OrderHierarchy(
            new[] { f1, f0 },
            new[] { r1, defaultRoom, r0b, r0a },
            new[] { rackNoFloor, rackF1, rackF0NoRoom, rackF0RoomA });

        Assert.Equal(new[] { f0.Id, f1.Id }, h.Floors.Select(f => f.Id));
        Assert.Equal(new[] { r0a.Id, r0b.Id, defaultRoom.Id, r1.Id }, h.Rooms.Select(r => r.Id));
        Assert.Equal(new[] { rackF0RoomA.Id, rackF0NoRoom.Id, rackF1.Id, rackNoFloor.Id }, h.Racks.Select(r => r.Id));
        Assert.Same(f1, h.FloorById[f1.Id]);
        Assert.Same(r1, h.RoomById[r1.Id]);
    }

    [Fact]
    public void BuildReportRacks_GroupsDevicesByRackTopDown_WithPath()
    {
        var site = new SiteEntity { Id = Guid.NewGuid(), Name = "Sede" };
        var floor = new FloorEntity { Id = Guid.NewGuid(), SiteId = site.Id, Name = "P0" };
        var room = new RoomEntity { Id = Guid.NewGuid(), FloorId = floor.Id, Name = "CPD" };
        var rack = new RackEntity { Id = Guid.NewGuid(), Name = "R1", HeightU = 0, FloorId = floor.Id, RoomId = room.Id };
        var empty = new RackEntity { Id = Guid.NewGuid(), Name = "R2", HeightU = 42 };
        var low = new DeviceEntity { Id = Guid.NewGuid(), RackId = rack.Id, Name = "Bajo", PositionU = 1, HeightU = 1 };
        var tall = new DeviceEntity { Id = Guid.NewGuid(), RackId = rack.Id, Name = "Alto", PositionU = 5, HeightU = 2 };
        tall.Ports.Add(new PortEntity { Id = Guid.NewGuid(), DeviceId = tall.Id, Face = RackFace.Front, Number = 1, State = PortLinkState.Up, PoE = true });
        tall.Ports.Add(new PortEntity { Id = Guid.NewGuid(), DeviceId = tall.Id, Face = RackFace.Front, Number = 2, State = PortLinkState.Free });
        tall.Ports.Add(new PortEntity { Id = Guid.NewGuid(), DeviceId = tall.Id, Face = RackFace.Back, Number = 1, State = PortLinkState.Down });

        var h = PdfReportDataLoader.OrderHierarchy(new[] { floor }, new[] { room }, new[] { rack, empty });
        var racks = PdfReportDataLoader.BuildReportRacks(site, h, new[] { low, tall });

        Assert.Equal(2, racks.Count);
        var r1 = racks[0];
        Assert.Equal(rack.Id, r1.Id);
        Assert.Equal(1, r1.HeightU); // nunca menos de 1U
        Assert.Equal("Sede » P0 » CPD » R1", r1.Path);
        Assert.Equal(new[] { "Alto", "Bajo" }, r1.Devices.Select(d => d.Name));
        var alto = r1.Devices[0];
        Assert.Equal(2, alto.FrontPorts);
        Assert.Equal(1, alto.BackPorts);
        Assert.Equal(1, alto.FrontActivePorts);

        Assert.Empty(racks[1].Devices);
        Assert.Equal("Sede » R2", racks[1].Path);
    }

    [Fact]
    public void BuildReportRacks_WithoutSiteOrPlacement_UsesNotPlacedPrefix()
    {
        var rack = new RackEntity { Id = Guid.NewGuid(), Name = "Suelto", HeightU = 12 };
        var h = PdfReportDataLoader.OrderHierarchy(Array.Empty<FloorEntity>(), Array.Empty<RoomEntity>(), new[] { rack });
        var racks = PdfReportDataLoader.BuildReportRacks(null, h, Array.Empty<DeviceEntity>());
        Assert.Equal("Sin ubicar en plano » Suelto", Assert.Single(racks).Path);
    }

    [Fact]
    public void IndexConnections_IndexesByKind_FirstWins()
    {
        Guid p1 = Guid.NewGuid(), p2 = Guid.NewGuid(), back = Guid.NewGuid(), outlet = Guid.NewGuid(), ep = Guid.NewGuid();
        var patch = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.PatchCable, FromPortId = p1, ToPortId = p2 };
        var patchDup = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.PatchCable, FromPortId = p1, ToPortId = Guid.NewGuid() };
        var structured = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.StructuredCabling, FromPortId = back, ToOutletId = outlet };
        var drop = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.UserDrop, FromOutletId = outlet, ToEndpointId = ep };

        var index = PdfReportDataLoader.IndexConnections(new[] { patch, patchDup, structured, drop });

        Assert.Same(patch, index.PatchByPort[p1]);
        Assert.Same(patch, index.PatchByPort[p2]);
        Assert.Same(structured, index.StructuredByPort[back]);
        Assert.Same(drop, index.DropByOutlet[outlet]);
        Assert.False(index.StructuredByPort.ContainsKey(p1));
    }

    [Fact]
    public void FollowStructured_BuildsHopsToEndpoint_OrOutletOrUndocumented()
    {
        var back = new PortEntity { Id = Guid.NewGuid(), Face = RackFace.Back, Number = 3 };
        var outlet = new OutletEntity { Id = Guid.NewGuid(), Code = "R-01", Location = "Recepción" };
        var endpoint = new EndpointEntity { Id = Guid.NewGuid(), Name = "PC-01", Kind = EndpointKind.Pc };
        var structured = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.StructuredCabling, FromPortId = back.Id, ToOutletId = outlet.Id, LengthM = 12.5 };
        var drop = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.UserDrop, FromOutletId = outlet.Id, ToEndpointId = endpoint.Id };
        var outlets = new Dictionary<Guid, OutletEntity> { [outlet.Id] = outlet };
        var endpoints = new Dictionary<Guid, EndpointEntity> { [endpoint.Id] = endpoint };
        Func<EndpointKind, string> label = k => k.ToString();

        var full = new PdfReportDataLoader.Chain();
        Assert.True(PdfReportDataLoader.FollowStructured(back, PdfReportDataLoader.IndexConnections(new[] { structured, drop }), outlets, endpoints, full, label));
        Assert.Equal(new[] { structured, drop }, full.Connections);
        Assert.Equal(new[] { "Roseta R-01 (Recepción)" }, full.Route);
        Assert.Equal("PC-01 (Pc)", full.Destination);

        var noEndpoint = new PdfReportDataLoader.Chain();
        Assert.True(PdfReportDataLoader.FollowStructured(back, PdfReportDataLoader.IndexConnections(new[] { structured }), outlets, endpoints, noEndpoint, label));
        Assert.Empty(noEndpoint.Route);
        Assert.Equal("Roseta R-01 (Recepción)", noEndpoint.Destination);

        var undocumented = new PdfReportDataLoader.Chain();
        Assert.True(PdfReportDataLoader.FollowStructured(back, PdfReportDataLoader.IndexConnections(new[] { structured }), new Dictionary<Guid, OutletEntity>(), endpoints, undocumented, label));
        Assert.Equal("Roseta no documentada", undocumented.Destination);

        var none = new PdfReportDataLoader.Chain();
        Assert.False(PdfReportDataLoader.FollowStructured(back, PdfReportDataLoader.IndexConnections(Array.Empty<ConnectionEntity>()), outlets, endpoints, none, label));
        Assert.Empty(none.Connections);
        Assert.Null(none.Destination);
    }

    [Fact]
    public void BuildPatchedChain_ThroughPanel_FollowsBackStructured()
    {
        var rackId = Guid.NewGuid();
        var sw = new PortEntity { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), Face = RackFace.Front, Number = 1 };
        var panelDevice = Guid.NewGuid();
        var front = new PortEntity { Id = Guid.NewGuid(), DeviceId = panelDevice, Face = RackFace.Front, Number = 7 };
        var back = new PortEntity { Id = Guid.NewGuid(), DeviceId = panelDevice, Face = RackFace.Back, Number = 7 };
        var outlet = new OutletEntity { Id = Guid.NewGuid(), Code = "R-07" };
        var patch = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.PatchCable, FromPortId = sw.Id, ToPortId = front.Id };
        var structured = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.StructuredCabling, FromPortId = back.Id, ToOutletId = outlet.Id };
        var portsById = new[] { sw, front, back }.ToDictionary(p => p.Id);
        var context = new PdfReportDataLoader.TraceContext(
            new Dictionary<Guid, string> { [rackId] = "Rack-1" },
            new Dictionary<Guid, PdfReportDataLoader.DeviceLite> { [panelDevice] = new(panelDevice, "PP-01", DeviceKind.PatchPanel, rackId, 10) },
            new Dictionary<Guid, OutletEntity> { [outlet.Id] = outlet },
            new Dictionary<Guid, EndpointEntity>(),
            portsById,
            new HashSet<Guid> { sw.Id },
            portsById.Values.ToLookup(p => p.DeviceId),
            PdfReportDataLoader.IndexConnections(new[] { patch, structured }));

        var chain = PdfReportDataLoader.BuildPatchedChain(sw, patch, context, k => k.ToString());

        Assert.Equal(new[] { patch, structured }, chain.Connections);
        Assert.Equal(new[] { "PP-01 · Puerto 7 (Rack-1)" }, chain.Route);
        Assert.Equal("Roseta R-07", chain.Destination);

        // Puerto de panel: su frontal va a un equipo del propio alcance → no duplica la traza.
        Assert.Null(PdfReportDataLoader.BuildPanelChain(back, context, k => k.ToString()));
    }

    [Fact]
    public void BuildPatchedChain_UnknownPeer_IsUndocumented()
    {
        var sw = new PortEntity { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), Number = 1 };
        var patch = new ConnectionEntity { Id = Guid.NewGuid(), Kind = ConnectionKind.PatchCable, FromPortId = sw.Id, ToPortId = Guid.NewGuid() };
        var context = new PdfReportDataLoader.TraceContext(
            new Dictionary<Guid, string>(),
            new Dictionary<Guid, PdfReportDataLoader.DeviceLite>(),
            new Dictionary<Guid, OutletEntity>(),
            new Dictionary<Guid, EndpointEntity>(),
            new Dictionary<Guid, PortEntity> { [sw.Id] = sw },
            new HashSet<Guid> { sw.Id },
            new[] { sw }.ToLookup(p => p.DeviceId),
            PdfReportDataLoader.IndexConnections(new[] { patch }));

        var chain = PdfReportDataLoader.BuildPatchedChain(sw, patch, context, k => k.ToString());
        Assert.Equal("Extremo no documentado", chain.Destination);
        Assert.Single(chain.Connections);
    }

    [Fact]
    public void BuildReportTrace_MediumLengthAndFaultFromChain()
    {
        var rackId = Guid.NewGuid();
        var device = new DeviceEntity { Id = Guid.NewGuid(), RackId = rackId, Name = "SW-01" };
        var port = new PortEntity { Id = Guid.NewGuid(), Face = RackFace.Back, Number = 4, Medium = PortMedium.SfpPlus, VlanLabel = " VLAN 10 ", State = PortLinkState.Up };
        var chain = new PdfReportDataLoader.Chain();
        chain.Add(new ConnectionEntity { Category = "Cat6A", LengthM = 2 });
        chain.Add(new ConnectionEntity { Category = " Cat6A ", LengthM = 3, Status = ConnectionStatus.Faulty });

        var row = PdfReportDataLoader.BuildReportTrace(new Dictionary<Guid, string> { [rackId] = "R1" }, device, port, "Directo", "—", chain, null);

        Assert.Equal("R1", row.OriginRack);
        Assert.Equal("Puerto 4 (T)", row.OriginPort);
        Assert.Equal("Cat6A", row.Medium);
        Assert.Equal(5d, row.LengthM);
        Assert.Equal("VLAN 10", row.Vlan);
        Assert.True(row.Faulty);
        Assert.Null(row.Completeness);

        var bare = PdfReportDataLoader.BuildReportTrace(new Dictionary<Guid, string>(), device, port, "Directo", "—", new PdfReportDataLoader.Chain(), null);
        Assert.Equal("SFP+", bare.Medium);
        Assert.Null(bare.LengthM);
        Assert.Equal("?", bare.OriginRack);
    }

    [Fact]
    public void SortTraceRows_ByRackThenUDescendingThenDeviceThenPort()
    {
        static PdfReportDataLoader.TraceRow Row(string rack, int u, string device, int number) =>
            new(new ReportTrace(rack, device, $"Puerto {number}", "Directo", "—", "RJ45", null, "—", PortLinkState.Up, null, false), rack, u, number);

        var sorted = PdfReportDataLoader.SortTraceRows(new[]
        {
            Row("R2", 40, "SW-A", 1),
            Row("R1", 10, "SW-B", 2),
            Row("R1", 20, "SW-C", 1),
            Row("R1", 10, "SW-A", 3),
            Row("R1", 10, "SW-A", 1),
        });

        Assert.Equal(
            new[] { "R1/SW-C/Puerto 1", "R1/SW-A/Puerto 1", "R1/SW-A/Puerto 3", "R1/SW-B/Puerto 2", "R2/SW-A/Puerto 1" },
            sorted.Select(t => $"{t.OriginRack}/{t.OriginDevice}/{t.OriginPort}"));
    }

    [Fact]
    public void ComputeNetworkUsage_AndBuildVlans_FromLabelsAndAssignments()
    {
        var vlan10 = new NetworkEntity { Id = Guid.NewGuid(), Name = "Datos", VlanTag = 10, Cidr = "10.0.10.0/24", SortOrder = 1 };
        var voice = new NetworkEntity { Id = Guid.NewGuid(), Name = "Voz", VlanTag = 20, Cidr = "10.0.20.0/24", SortOrder = 0 };
        var unused = new NetworkEntity { Id = Guid.NewGuid(), Name = "Invitados", VlanTag = 30 };
        var device = new DeviceEntity { Id = Guid.NewGuid() };
        var p1 = new PortEntity { Id = Guid.NewGuid(), DeviceId = device.Id, VlanLabel = "VLAN 10" };
        var p2 = new PortEntity { Id = Guid.NewGuid(), DeviceId = device.Id, VlanLabel = "voz" };
        var p3 = new PortEntity { Id = Guid.NewGuid(), DeviceId = device.Id, VlanLabel = "  " };
        device.Ports.AddRange(new[] { p1, p2, p3 });
        var assignment = new PortAssignmentEntity { Id = Guid.NewGuid(), NetworkId = vlan10.Id, PortId = p1.Id, IsWireless = true };

        var networks = new[] { vlan10, voice, unused };
        var usage = PdfReportDataLoader.ComputeNetworkUsage(networks, new[] { device }, device.Ports, new[] { assignment });
        var vlans = PdfReportDataLoader.BuildVlans(networks, usage);

        Assert.Equal(new[] { vlan10.Id, voice.Id }, vlans.Select(v => v.Id));
        Assert.Equal(1, vlans[0].PortCount);
        Assert.Equal(1, vlans[0].DeviceCount);
        Assert.Equal(1, vlans[0].AssignmentCount);
        Assert.Equal(0, vlans[1].AssignmentCount);

        var wlan = new WlanEntity { Id = Guid.NewGuid(), Ssid = "Corp", NetworkId = vlan10.Id };
        var orphan = new WlanEntity { Id = Guid.NewGuid(), Ssid = "Guest", NetworkId = unused.Id };
        var wlans = PdfReportDataLoader.BuildWlans(new[] { orphan, wlan }, networks, vlans, new[] { assignment });
        var only = Assert.Single(wlans);
        Assert.Equal("Datos", only.NetworkName);
        Assert.Equal(10, only.VlanTag);
        Assert.Equal(1, only.WirelessAssignments);
    }

    // =============================================================== SqliteTraceabilityGraphSource (BuildNodes / BuildEdges)

    private static SqliteTraceabilityGraphSource.PortRow GraphPort(Guid id, Guid device, DeviceKind kind, RackFace face, int number, string rack = "R1", int u = 10) =>
        new(id, device, face, number, null, PortMedium.Rj45, PortLinkState.Up, null, null, false, "DEV", kind, u, Guid.Empty, rack);

    [Fact]
    public void BuildNodes_AliasesPanelBackToFront_AndOrdersDeterministically()
    {
        Guid panel = Guid.NewGuid(), sw = Guid.NewGuid();
        Guid front = Guid.NewGuid(), back = Guid.NewGuid(), lonelyBack = Guid.NewGuid(), swPort = Guid.NewGuid();
        var ports = new[]
        {
            GraphPort(back, panel, DeviceKind.PatchPanel, RackFace.Back, 1),
            GraphPort(lonelyBack, panel, DeviceKind.PatchPanel, RackFace.Back, 2),
            GraphPort(front, panel, DeviceKind.PatchPanel, RackFace.Front, 1),
            GraphPort(swPort, sw, DeviceKind.Switch, RackFace.Front, 1, u: 20),
        };
        var outlets = new[]
        {
            new SqliteTraceabilityGraphSource.OutletRow(Guid.NewGuid(), "R-02", "B", null),
            new SqliteTraceabilityGraphSource.OutletRow(Guid.NewGuid(), "R-01", "A", Guid.NewGuid()),
        };
        var endpoints = new[] { new SqliteTraceabilityGraphSource.EndpointRow(Guid.NewGuid(), "PC", EndpointKind.Pc, null, null, null) };

        var nodes = SqliteTraceabilityGraphSource.BuildNodes(ports, outlets, endpoints, out var alias);

        // Switch (U20) antes que el panel (U10); la regleta trasera con frontal no genera nodo.
        Assert.Equal(
            new[] { swPort, front, lonelyBack },
            nodes.OfType<PortGraphNode>().Select(n => n.Key.Id));
        Assert.Equal(new[] { "R-01", "R-02" }, nodes.OfType<OutletGraphNode>().Select(n => n.Code));
        Assert.Single(nodes.OfType<EndpointGraphNode>());
        Assert.Equal(6, nodes.Count);

        Assert.Equal((front, TraceFace.Back), alias[back]);
        Assert.Equal((front, TraceFace.Front), alias[front]);
        Assert.Equal((lonelyBack, TraceFace.Back), alias[lonelyBack]);
    }

    [Fact]
    public void BuildEdges_MapsKindsFacesStatesAndRuns()
    {
        Guid panel = Guid.NewGuid(), sw = Guid.NewGuid();
        Guid front = Guid.NewGuid(), back = Guid.NewGuid(), swPort = Guid.NewGuid();
        Guid outlet = Guid.NewGuid(), endpoint = Guid.NewGuid(), runId = Guid.NewGuid(), unknownPort = Guid.NewGuid();
        var ports = new[]
        {
            GraphPort(front, panel, DeviceKind.PatchPanel, RackFace.Front, 1),
            GraphPort(back, panel, DeviceKind.PatchPanel, RackFace.Back, 1),
            GraphPort(swPort, sw, DeviceKind.Switch, RackFace.Front, 1),
        };
        SqliteTraceabilityGraphSource.BuildNodes(ports, Array.Empty<SqliteTraceabilityGraphSource.OutletRow>(), Array.Empty<SqliteTraceabilityGraphSource.EndpointRow>(), out var alias);

        // Ids ordenados para fijar el orden de salida (las aristas se emiten por id de conexión).
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).OrderBy(g => g).ToArray();
        var connections = new[]
        {
            new SqliteTraceabilityGraphSource.ConnectionRow(ids[3], ConnectionKind.UserDrop, null, null, outlet, null, endpoint, ConnectionStatus.Active, null, null, null),
            new SqliteTraceabilityGraphSource.ConnectionRow(ids[0], ConnectionKind.PatchCable, swPort, front, null, null, null, ConnectionStatus.Active, "Cat6A", "L1", "#00FF00"),
            new SqliteTraceabilityGraphSource.ConnectionRow(ids[1], ConnectionKind.StructuredCabling, back, null, null, outlet, null, ConnectionStatus.Faulty, null, null, null),
            new SqliteTraceabilityGraphSource.ConnectionRow(ids[2], ConnectionKind.PatchCable, unknownPort, swPort, null, null, null, ConnectionStatus.Active, null, null, null),
            new SqliteTraceabilityGraphSource.ConnectionRow(ids[4], ConnectionKind.PatchCable, null, null, null, null, null, ConnectionStatus.Active, null, null, null),
        };
        var runs = new[] { new SqliteTraceabilityGraphSource.CableRunRow(runId, back, outlet) };

        var edges = SqliteTraceabilityGraphSource.BuildEdges(connections, runs, alias);

        Assert.Equal(4, edges.Count); // la conexión sin extremos se descarta
        Assert.Equal(new[] { ids[0], ids[1], ids[2], ids[3] }, edges.Select(e => e.Id.Value));

        var patch = edges[0];
        Assert.Equal(TraceEdgeKind.PatchCable, patch.Kind);
        Assert.Equal(TraceNodeKey.ForPort(new PortId(swPort)), patch.A);
        Assert.Equal(TraceNodeKey.ForPort(new PortId(front)), patch.B);
        Assert.Equal(TraceFace.Front, patch.FaceB);
        Assert.Equal("Cat6A", patch.CableCategory);
        Assert.Null(patch.CableRunId);
        Assert.Equal(TraceEdgeState.Unknown, patch.State);

        var structured = edges[1];
        Assert.Equal(TraceEdgeKind.StructuredCabling, structured.Kind);
        Assert.Equal(TraceNodeKey.ForPort(new PortId(front)), structured.A); // regleta proyectada sobre el frontal
        Assert.Equal(TraceFace.Back, structured.FaceA);
        Assert.Equal(TraceNodeKey.ForOutlet(new OutletId(outlet)), structured.B);
        Assert.Equal(TraceFace.Unspecified, structured.FaceB);
        Assert.Equal(TraceEdgeState.LinkDown, structured.State);
        Assert.Equal(RackPulse.Contracts.Commands.CableStatus.Faulty, structured.CableStatus);
        Assert.Equal(new CableRunId(runId), structured.CableRunId);

        var dangling = edges[2];
        Assert.Equal(TraceNodeKey.ForPort(new PortId(unknownPort)), dangling.A);
        Assert.Equal(TraceFace.Unspecified, dangling.FaceA);

        var drop = edges[3];
        Assert.Equal(TraceEdgeKind.UserDrop, drop.Kind);
        Assert.Equal(TraceNodeKey.ForEndpoint(new EndpointId(endpoint)), drop.B);
        Assert.Null(drop.CableRunId);
    }
}
