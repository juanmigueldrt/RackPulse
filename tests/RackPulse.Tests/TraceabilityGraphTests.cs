using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Mock;

namespace RackPulse.Tests;

/// <summary>
/// Motor de trazabilidad: los 8 casos de la semilla contra el grafo real (SQLite → índice → adaptador del tooltip) con
/// paridad exacta frente al mock, resolución desde cada nodo, backbone, ciclos, cadenas rotas e invalidación.
/// </summary>
public sealed class TraceabilityGraphTests
{
    // =====================================================================================================
    // Los 8 casos de traza del mock / semilla
    // =====================================================================================================

    public static TheoryData<string, int, TraceCompleteness, int> SeedCases => new()
    {
        { "SW-Core-01", 14, TraceCompleteness.Complete, 4 },          // 1. completa
        { "PP-02", 5, TraceCompleteness.MissingPatchCord, 3 },       // 2. sin latiguillo
        { "SW-Core-01", 24, TraceCompleteness.NoWallOutlet, 2 },      // 3. panel sin roseta
        { "SW-Core-01", 20, TraceCompleteness.NoEndpoint, 3 },        // 4. roseta sin equipo
        { "SW-Core-01", 29, TraceCompleteness.Free, 1 },              // 5. libre
        { "SW-Core-01", 49, TraceCompleteness.Complete, 2 },          // 6. uplink SFP+
        { "SW-Core-01", 1, TraceCompleteness.Complete, 4 },           // 7. PoE → cámara
        { "PP-01", 14, TraceCompleteness.Complete, 4 },               // 8. simetría
    };

    [Theory]
    [MemberData(nameof(SeedCases))]
    public async Task SeedCase_GraphTrace_MatchesMockExactly(string device, int number, TraceCompleteness expected, int hopCount)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var portId = await fx.PortAsync(device, number);
        var graphTooltip = fx.Get<IPortTraceTooltipService>();
        Assert.IsType<GraphPortTraceTooltipService>(graphTooltip);
        IPortTraceTooltipService mock = new MockNetworkDataService();

        var real = await graphTooltip.GetTraceAsync(portId);
        var expectedTrace = await mock.GetTraceAsync(portId);

        Assert.Equal(expected, real.Completeness);
        Assert.Equal(hopCount, real.Hops.Count);
        Assert.Equal(TraceFormat.Full(expectedTrace), TraceFormat.Full(real));
    }

    [Fact]
    public async Task SeedCases_CoverEveryTraceCompletenessValue()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tooltip = fx.Get<IPortTraceTooltipService>();
        var seen = new HashSet<TraceCompleteness>();
        foreach (var row in SeedCases)
        {
            var trace = await tooltip.GetTraceAsync(await fx.PortAsync((string)row[0], (int)row[1]));
            seen.Add(trace.Completeness);
        }

        Assert.Equal(Enum.GetValues<TraceCompleteness>().ToHashSet(), seen);
    }

    [Fact]
    public async Task SeedCase1_Complete_HasFourCanonicalHops()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var trace = await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await fx.PortAsync("SW-Core-01", 14));

        Assert.Equal(new[] { TraceHopKind.RackDevice, TraceHopKind.PatchPanel, TraceHopKind.WallOutlet, TraceHopKind.Endpoint },
            trace.Hops.Select(h => h.Kind));
        Assert.Equal("SW-Core-01 · Puerto 14", trace.Hops[0].Title);
        Assert.Equal("PP-01 · Puerto 14", trace.Hops[1].Title);
        Assert.Equal("Roseta R-114", trace.Hops[2].Title);
        Assert.Equal("PC-REC-002", trace.Hops[3].Title);
        Assert.Null(trace.WarningMessage);
        Assert.Equal(await fx.PortAsync("PP-01", 14), trace.PatchPanelPortId);
    }

    [Fact]
    public async Task SeedCase2_MissingPatchCord_StartsAtPanelAndWarns()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var trace = await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await fx.PortAsync("PP-02", 5));

        Assert.Equal(TraceCompleteness.MissingPatchCord, trace.Completeness);
        Assert.Equal("Sin latiguillo hacia switch", trace.WarningMessage);
        Assert.Equal(TraceHopKind.PatchPanel, trace.Hops[0].Kind);
        Assert.Equal("Roseta R-128", trace.Hops[1].Title);
        Assert.Equal("AP-P1-SalaReuniones-03", trace.Hops[2].Title);
    }

    [Fact]
    public async Task SeedCases3and4_NoWallOutletAndNoEndpoint_WarnLiterally()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tooltip = fx.Get<IPortTraceTooltipService>();

        var noOutlet = await tooltip.GetTraceAsync(await fx.PortAsync("SW-Core-01", 24));
        Assert.Equal(TraceCompleteness.NoWallOutlet, noOutlet.Completeness);
        Assert.Equal("Puerto de patch panel sin roseta", noOutlet.WarningMessage);

        var noEndpoint = await tooltip.GetTraceAsync(await fx.PortAsync("SW-Core-01", 20));
        Assert.Equal(TraceCompleteness.NoEndpoint, noEndpoint.Completeness);
        Assert.Equal("Roseta sin equipo conectado", noEndpoint.WarningMessage);
        Assert.Equal("Roseta R-120", noEndpoint.Hops[^1].Title);
    }

    [Fact]
    public async Task SeedCase6_UplinkSfp_PairsDevicePorts()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var trace = await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await fx.PortAsync("SW-Core-01", 49));

        Assert.Equal(TraceCompleteness.Complete, trace.Completeness);
        Assert.All(trace.Hops, h => Assert.Equal(TraceHopKind.RackDevice, h.Kind));
        Assert.Equal(await fx.PortAsync("SW-Core-02", 49), trace.PatchedDevicePortId);
        Assert.Contains("10GbE SFP+", trace.Hops[0].Details);
    }

    [Fact]
    public async Task SeedCase7_PoE_CameraChainShowsPoeAndVlan30()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var trace = await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await fx.PortAsync("SW-Core-01", 1));

        Assert.Equal(TraceCompleteness.Complete, trace.Completeness);
        Assert.Contains("PoE", trace.Hops[0].Details);
        Assert.Contains("VLAN 30", trace.Hops[0].Details);
        Assert.Equal("CAM-Entrada-01", trace.Hops[^1].Title);
    }

    [Fact]
    public async Task SeedCase8_Symmetry_PanelPortReturnsSameHopsAsSwitchPort()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tooltip = fx.Get<IPortTraceTooltipService>();
        var fromSwitch = await tooltip.GetTraceAsync(await fx.PortAsync("SW-Core-01", 14));
        var fromPanel = await tooltip.GetTraceAsync(await fx.PortAsync("PP-01", 14));

        Assert.Equal(TraceFormat.Hops(fromSwitch), TraceFormat.Hops(fromPanel));
        Assert.Equal(await fx.PortAsync("SW-Core-01", 14), fromPanel.PatchedDevicePortId);
    }

    [Fact]
    public async Task AllRacks_EveryPortTrace_HasExactParityWithMock()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var graph = fx.Get<IPortTraceTooltipService>();
        var mock = new MockNetworkDataService();

        var racks = await mock.GetRacksAsync();
        Assert.Equal(2, racks.Count);
        var compared = 0;
        foreach (var rack in racks)
        {
            var expected = await mock.GetTracesForRackAsync(rack.Id);
            var actual = await graph.GetTracesForRackAsync(rack.Id);
            Assert.NotEmpty(expected);
            foreach (var (portId, trace) in expected)
            {
                Assert.True(actual.TryGetValue(portId, out var real), $"Falta la traza del puerto {portId.Value} en el grafo");
                Assert.Equal(TraceFormat.Full(trace), TraceFormat.Full(real!));
                compared++;
            }
        }

        Assert.True(compared > 200, $"Solo se compararon {compared} puertos");
    }

    [Fact]
    public async Task LinkDown_FaultyCableOnCompleteChain_ReportsLinkDownStatus()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sw14 = await fx.PortAsync("SW-Core-01", 14);
        await using (var db = fx.CreateDbContext())
        {
            var cable = await db.Connections.SingleAsync(c => c.Kind == ConnectionKind.PatchCable && (c.FromPortId == sw14.Value || c.ToPortId == sw14.Value));
            cable.Status = ConnectionStatus.Faulty;
            await db.SaveChangesAsync();
        }

        var graph = fx.Get<ITraceabilityGraphService>();
        graph.Invalidate();
        var result = await graph.ResolveFromPortAsync(sw14);

        Assert.Equal(TraceChainStatus.LinkDown, result.Status);
        Assert.Equal(TraceCompleteness.Complete, result.Completeness);
        Assert.True(result.Diagnostics.HasFlag(TraceDiagnostics.LinkDown));
        Assert.Equal("Cable averiado", result.WarningMessage);
    }

    // =====================================================================================================
    // Resolución desde cada extremo y nodos intermedios
    // =====================================================================================================

    [Fact]
    public async Task SeedChain_ResolvedFromEveryNode_ReturnsSameCanonicalChain()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();
        var sw = await fx.PortAsync("SW-Core-01", 14);
        var ppFront = await fx.PortAsync("PP-01", 14);
        var outlet = await fx.OutletAsync("R-114");
        var endpoint = await fx.EndpointAsync("PC-REC-002");

        var results = new[]
        {
            await graph.ResolveFromPortAsync(sw),
            await graph.ResolveFromPortAsync(ppFront),
            await graph.ResolveFromOutletAsync(outlet),
            await graph.ResolveFromEndpointAsync(endpoint),
        };

        var canonical = TraceFormat.Chain(results[0]);
        Assert.All(results, r =>
        {
            Assert.Equal(canonical, TraceFormat.Chain(r));
            Assert.Equal(TraceChainStatus.Complete, r.Status);
            Assert.Equal(4, r.Nodes.Count);
            Assert.Equal(3, r.Edges.Count);
        });
        Assert.Equal(new[] { TraceNodeKind.DevicePort, TraceNodeKind.PatchPanelPort, TraceNodeKind.Outlet, TraceNodeKind.Endpoint },
            results[0].Nodes.Select(n => n.Kind));
        Assert.Equal(new[] { 0, 1, 2, 3 }, results.Select(r => r.QueriedIndex));
        Assert.Equal(sw, results[0].SourceDevicePort!.PortId);
        Assert.Equal(ppFront, results[0].PatchPanelPort!.PortId);
        Assert.Equal(outlet, results[0].Outlet!.OutletId);
        Assert.Equal(endpoint, results[0].Endpoint!.EndpointId);
        Assert.NotNull(results[0].PatchCord);
        Assert.NotNull(results[0].StructuredCabling);
        Assert.NotNull(results[0].UserDrop);
    }

    [Fact]
    public async Task SeedChain_ResolvedFromPatchPanelBackFace_ReturnsSameCanonicalChain()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();
        var fromSwitch = await graph.ResolveFromPortAsync(await fx.PortAsync("SW-Core-01", 14));

        // La regleta trasera de un patch panel es, en el grafo, el mismo nodo que su puerto frontal: la cadena
        // estructurada (PP-01 p14 trasero → R-114) entra por la cara Back de ese nodo.
        var index = await graph.GetIndexAsync();
        var panelNode = fromSwitch.PatchPanelPort!;
        Assert.Single(index.GetIncidentEdges(panelNode.Key, TraceFace.Back));
        Assert.Single(index.GetIncidentEdges(panelNode.Key, TraceFace.Front));

        // El nodo del panel resuelto entrando por su cara trasera (lado roseta) da la misma cadena canónica.
        var structured = Assert.Single(index.GetIncidentEdges(panelNode.Key, TraceFace.Back));
        Assert.Equal(TraceEdgeKind.StructuredCabling, structured.Kind);
        var fromOutletSide = await graph.ResolveFromNodeAsync(structured.Other(panelNode.Key));
        Assert.Equal(TraceFormat.Chain(fromSwitch), TraceFormat.Chain(fromOutletSide));
        Assert.Equal(TraceFormat.Chain(fromSwitch), TraceFormat.Chain(index.Resolve(panelNode.Key)));

        // Hallazgo documentado: el Id del puerto trasero (fila Face=Back en SQLite) NO es un nodo propio del grafo
        // (SqliteTraceabilityGraphSource lo convierte en alias del frontal), así que consultarlo directamente devuelve
        // NotFound y el tooltip una traza Free vacía. El alias sí se aplica a las aristas: el cableado estructurado
        // del trasero aparece en la cara Back del nodo frontal.
        var backPortId = await fx.PortAsync("PP-01", 14, RackFace.Back);
        Assert.Equal(TraceChainStatus.NotFound, (await graph.ResolveFromPortAsync(backPortId)).Status);
        Assert.Equal(TraceCompleteness.Free, (await fx.Get<IPortTraceTooltipService>().GetTraceAsync(backPortId)).Completeness);
    }

    [Fact]
    public async Task InMemoryChain_ResolvedFromEveryNode_ReturnsSameCanonicalChain()
    {
        var g = new GraphBuilder();
        var sw = g.Port("SW-01", 3);
        var pp = g.Panel("PP-01", 3);
        var outlet = g.Outlet("R-003");
        var pc = g.Endpoint("PC-003");
        var patch = g.Patch(sw, pp);
        var structured = g.Structured(pp, outlet);
        var drop = g.Drop(outlet, pc);
        var index = g.Index();

        var expected = new[] { sw.Key, pp.Key, outlet.Key, pc.Key };
        foreach (var node in new GraphNode[] { sw, pp, outlet, pc })
        {
            var r = index.Resolve(node.Key);
            Assert.Equal(expected, r.Nodes.Select(n => n.Key));
            Assert.Equal(new[] { patch.Id, structured.Id, drop.Id }, r.Edges.Select(e => e.Id));
            Assert.Equal(TraceChainStatus.Complete, r.Status);
            Assert.Equal(node.Key, r.QueriedNode!.Key);
            Assert.False(r.HasCycle);
        }

        // Desde el panel por la cara trasera (consultando la misma clave pero comprobando la arista de esa cara).
        Assert.Equal(structured, Assert.Single(index.GetIncidentEdges(pp.Key, TraceFace.Back)));
        Assert.Equal(patch, Assert.Single(index.GetIncidentEdges(pp.Key, TraceFace.Front)));
    }

    [Fact]
    public void MultiPanelBackbone_SwitchPp1Pp2OutletEndpoint_IsCompleteWithTwoPanels()
    {
        var g = new GraphBuilder();
        var sw = g.Port("SW-01", 1);
        var pp1 = g.Panel("PP-CPD", 1);
        var pp2 = g.Panel("PP-PLANTA", 1);
        var outlet = g.Outlet("R-201");
        var ap = g.Endpoint("AP-201", EndpointKind.AccessPoint);
        g.Patch(sw, pp1);
        g.Structured(pp1, pp2, TraceFace.Back, TraceFace.Front); // troncal CPD → planta
        g.Structured(pp2, outlet);
        g.Drop(outlet, ap);
        var index = g.Index();

        var expected = new[] { sw.Key, pp1.Key, pp2.Key, outlet.Key, ap.Key };
        foreach (var node in new GraphNode[] { sw, pp1, pp2, outlet, ap })
        {
            var r = index.Resolve(node.Key);
            Assert.Equal(expected, r.Nodes.Select(n => n.Key));
            Assert.Equal(TraceChainStatus.Complete, r.Status);
            Assert.Equal(2, r.PatchPanelPorts.Count);
            Assert.Equal(pp1.Key, r.PatchPanelPort!.Key);
        }

        var dto = index.GetPortTrace(sw.PortId);
        Assert.Equal(TraceCompleteness.Complete, dto.Completeness);
        Assert.Equal(5, dto.Hops.Count);
        Assert.Equal(2, dto.Hops.Count(h => h.Kind == TraceHopKind.PatchPanel));
    }

    [Fact]
    public void DirectLink_SwitchToEndpoint_IsComplete()
    {
        var g = new GraphBuilder();
        var sw = g.Port("SW-01", 5);
        var printer = g.Endpoint("PRN-01", EndpointKind.Printer);
        g.Patch(sw, printer);
        var index = g.Index();

        var fromSwitch = index.Resolve(sw.Key);
        var fromPrinter = index.Resolve(printer.Key);
        Assert.Equal(new[] { sw.Key, printer.Key }, fromSwitch.Nodes.Select(n => n.Key));
        Assert.Equal(TraceFormat.Chain(fromSwitch), TraceFormat.Chain(fromPrinter));
        Assert.Equal(TraceChainStatus.Complete, fromSwitch.Status);
        Assert.Null(fromSwitch.Outlet);
        Assert.Empty(fromSwitch.PatchPanelPorts);

        var dto = index.GetPortTrace(sw.PortId);
        Assert.Equal(new[] { TraceHopKind.RackDevice, TraceHopKind.Endpoint }, dto.Hops.Select(h => h.Kind));
    }

    [Fact]
    public void InMemory_AllStructuralStatuses_AreProduced()
    {
        var g = new GraphBuilder();
        var swFree = g.Port("SW-01", 1);
        var swNoOutlet = g.Port("SW-01", 2);
        var ppNoOutlet = g.Panel("PP-01", 2);
        g.Patch(swNoOutlet, ppNoOutlet);
        var swNoEp = g.Port("SW-01", 3);
        var ppNoEp = g.Panel("PP-01", 3);
        var outletNoEp = g.Outlet("R-3");
        g.Patch(swNoEp, ppNoEp);
        g.Structured(ppNoEp, outletNoEp);
        var ppOrphan = g.Panel("PP-01", 4);
        var outletOrphan = g.Outlet("R-4");
        var epOrphan = g.Endpoint("PC-4");
        g.Structured(ppOrphan, outletOrphan);
        g.Drop(outletOrphan, epOrphan);
        var swDown = g.Port("SW-01", 5);
        var epDown = g.Endpoint("PC-5");
        g.Patch(swDown, epDown, TraceEdgeState.LinkDown);
        var index = g.Index();

        Assert.Equal(TraceChainStatus.Free, index.Resolve(swFree.Key).Status);
        Assert.Equal(TraceChainStatus.NoWallOutlet, index.Resolve(swNoOutlet.Key).Status);
        Assert.Equal(TraceChainStatus.NoEndpoint, index.Resolve(outletNoEp.Key).Status);
        Assert.Equal(TraceChainStatus.MissingPatchCord, index.Resolve(epOrphan.Key).Status);
        var down = index.Resolve(epDown.Key);
        Assert.Equal(TraceChainStatus.LinkDown, down.Status);
        Assert.Equal(TraceCompleteness.Complete, down.Completeness);
    }

    // =====================================================================================================
    // Ciclos
    // =====================================================================================================

    [Fact]
    public void Cycle_BetweenTwoPatchPanels_IsDetected()
    {
        var g = new GraphBuilder();
        var a = g.Panel("PP-A", 1);
        var b = g.Panel("PP-B", 1);
        g.Patch(a, b);                 // frontal ↔ frontal
        var closing = g.Structured(a, b); // trasera ↔ trasera: PP-A → PP-B → PP-A
        var index = g.Index();

        foreach (var key in new[] { a.Key, b.Key })
        {
            var r = AssertTerminatesQuickly(() => index.Resolve(key));
            Assert.True(r.HasCycle);
            Assert.Equal(TraceChainStatus.Cycle, r.Status);
            Assert.Contains(a.Key, r.CycleNodes);
            Assert.Contains(b.Key, r.CycleNodes);
            Assert.NotEmpty(r.CycleClosingEdges);
            Assert.Equal(r.Nodes.Count, r.Nodes.Select(n => n.Key).Distinct().Count()); // nunca repite nodos
            Assert.Contains("Ciclo de cableado detectado", r.WarningMessage);
        }

        Assert.Contains(closing.Id, index.Resolve(a.Key).CycleClosingEdges.Select(e => e.Id).Concat(index.Resolve(b.Key).Edges.Select(e => e.Id)));
        Assert.Single(index.FindCycles());
    }

    [Fact]
    public void Cycle_SwitchPanelSwitch_IsDetected()
    {
        var g = new GraphBuilder();
        var sw = g.Port("SW-01", 1);
        var pp = g.Panel("PP-01", 1);
        g.Patch(sw, pp);
        g.Edge(TraceEdgeKind.StructuredCabling, pp.Key, sw.Key, TraceFace.Back, TraceFace.Front); // vuelve al mismo switch
        var index = g.Index();

        foreach (var key in new[] { sw.Key, pp.Key })
        {
            var r = AssertTerminatesQuickly(() => index.Resolve(key));
            Assert.True(r.HasCycle);
            Assert.Equal(TraceChainStatus.Cycle, r.Status);
            Assert.NotEmpty(r.CycleNodes);
            Assert.Contains(sw.Key, r.CycleNodes);
            Assert.Contains(pp.Key, r.CycleNodes);
        }
    }

    [Fact]
    public void Cycle_SelfLoop_IsDetectedAndReportedAsBuildIssue()
    {
        var g = new GraphBuilder();
        var pp = g.Panel("PP-01", 7);
        var loop = g.Patch(pp, pp);
        var sw = g.Port("SW-01", 7);
        g.Patch(sw, sw);
        var index = g.Index();

        Assert.Contains(index.BuildIssues, i => i.Kind == GraphBuildIssueKind.SelfLoop && i.Edge == loop.Id);
        foreach (var key in new[] { pp.Key, sw.Key })
        {
            var r = AssertTerminatesQuickly(() => index.Resolve(key));
            Assert.True(r.HasCycle);
            Assert.Equal(TraceChainStatus.Cycle, r.Status);
            Assert.Equal(new[] { key }, r.CycleNodes);
            Assert.Single(r.Nodes);
        }
    }

    [Fact]
    public void Cycle_LongRingOfPanels_TerminatesQuickly()
    {
        var g = new GraphBuilder();
        const int count = 2_000;
        var panels = Enumerable.Range(1, count).Select(i => g.Panel($"PP-{i:0000}", 1)).ToArray();
        for (var i = 0; i < count; i++)
        {
            var next = panels[(i + 1) % count];
            if (i % 2 == 0) g.Patch(panels[i], next);
            else g.Structured(panels[i], next);
        }
        var index = g.Index();

        var r = AssertTerminatesQuickly(() => index.Resolve(panels[count / 2].Key));
        Assert.True(r.HasCycle);
        Assert.Equal(TraceChainStatus.Cycle, r.Status);
        Assert.Equal(count, r.Nodes.Count);
        Assert.Equal(count, r.CycleNodes.Count);
    }

    // =====================================================================================================
    // Cadenas rotas / huérfanas
    // =====================================================================================================

    [Fact]
    public void DanglingEdge_ToMissingNode_IsBrokenWithoutThrowing()
    {
        var g = new GraphBuilder();
        var sw = g.Port("SW-01", 1);
        var ghost = TraceNodeKey.ForPort(new PortId(Guid.NewGuid()));
        var dangling = g.Edge(TraceEdgeKind.PatchCable, sw.Key, ghost);
        var index = g.Index();

        Assert.Contains(index.BuildIssues, i => i.Kind == GraphBuildIssueKind.DanglingEdge && i.Edge == dangling.Id);
        var r = index.Resolve(sw.Key);
        Assert.Equal(TraceChainStatus.Broken, r.Status);
        Assert.True(r.Diagnostics.HasFlag(TraceDiagnostics.DanglingEdge));
        Assert.Equal(dangling.Id, Assert.Single(r.DanglingEdges).Id);
        Assert.Equal("Cadena rota: conexión hacia un elemento inexistente", r.WarningMessage);
        Assert.Single(r.Nodes);
        var dto = index.GetPortTrace(sw.PortId);
        Assert.Equal(TraceCompleteness.Free, dto.Completeness);
    }

    [Fact]
    public async Task NotFound_UnknownPort_ReturnsDiagnosticAndEmptyFreeTrace()
    {
        var source = new InMemoryTraceabilityGraphSource(new GraphBuilder().Build());
        var graph = new TraceabilityGraphService(source);
        using var tooltip = new GraphPortTraceTooltipService(graph);
        var unknown = new PortId(Guid.NewGuid());

        var r = await graph.ResolveFromPortAsync(unknown);
        Assert.False(r.IsFound);
        Assert.Equal(TraceChainStatus.NotFound, r.Status);
        Assert.True(r.Diagnostics.HasFlag(TraceDiagnostics.NodeNotFound));
        Assert.Null(r.QueriedNode);
        Assert.Empty(r.Nodes);

        var trace = await tooltip.GetTraceAsync(unknown);
        Assert.Equal(TraceCompleteness.Free, trace.Completeness);
        Assert.Empty(trace.Hops);
        Assert.Empty(await tooltip.GetTracesForRackAsync(new RackId(Guid.NewGuid())));
        Assert.Equal(TraceChainStatus.NotFound, (await graph.ResolveFromOutletAsync(new OutletId(Guid.NewGuid()))).Status);
        Assert.Equal(TraceChainStatus.NotFound, (await graph.ResolveFromEndpointAsync(new EndpointId(Guid.NewGuid()))).Status);
    }

    [Fact]
    public void AnomalousBranching_TwoPatchCordsOnSamePanelFace_IsBroken()
    {
        var g = new GraphBuilder();
        var sw1 = g.Port("SW-01", 1);
        var sw2 = g.Port("SW-02", 1);
        var pp = g.Panel("PP-01", 1);
        var outlet = g.Outlet("R-1");
        g.Patch(sw1, pp);
        g.Patch(sw2, pp); // segundo latiguillo en la misma cara frontal
        g.Structured(pp, outlet);
        var index = g.Index();

        var r = index.Resolve(pp.Key);
        Assert.Equal(TraceChainStatus.Broken, r.Status);
        Assert.True(r.Diagnostics.HasFlag(TraceDiagnostics.Branching));
        Assert.Contains("Cadena rota: varios cables en la misma cara de un puerto", r.WarningMessage);
        Assert.False(r.HasCycle);
    }

    [Fact]
    public void EndpointWithTwoNics_ReportsMultipleAttachments()
    {
        var g = new GraphBuilder();
        var sw1 = g.Port("SW-01", 1);
        var sw2 = g.Port("SW-01", 2);
        var server = g.Endpoint("SRV-01", EndpointKind.Other);
        g.Patch(sw1, server);
        g.Patch(sw2, server);
        var index = g.Index();

        var r = index.Resolve(server.Key);
        Assert.True(r.Diagnostics.HasFlag(TraceDiagnostics.MultipleEndpointAttachments));
        Assert.Equal(2, r.Nodes.Count);
    }

    // =====================================================================================================
    // Invalidación del grafo
    // =====================================================================================================

    [Fact]
    public async Task Invalidation_InMemory_BumpsVersionRaisesEventsAndServesFreshTrace()
    {
        var g = new GraphBuilder();
        var sw = g.Port("SW-01", 1);
        var pp = g.Panel("PP-01", 1);
        var outlet = g.Outlet("R-1");
        var pc = g.Endpoint("PC-1");
        g.Structured(pp, outlet);
        g.Drop(outlet, pc);
        var source = new InMemoryTraceabilityGraphSource(g.Build());
        var graph = new TraceabilityGraphService(source);
        using var tooltip = new GraphPortTraceTooltipService(graph);

        var graphEvents = 0;
        var traceEvents = 0;
        graph.GraphInvalidated += (_, _) => graphEvents++;
        tooltip.TracesInvalidated += (_, _) => traceEvents++;

        Assert.False(graph.IsLoaded);
        Assert.Equal(0, source.LoadCount);
        var before = await tooltip.GetTraceAsync(pp.PortId);
        Assert.Equal(TraceCompleteness.MissingPatchCord, before.Completeness);
        Assert.True(graph.IsLoaded);
        Assert.Equal(1, source.LoadCount);
        Assert.True(tooltip.TryGetTrace(pp.PortId, out _));

        // Añadir el latiguillo.
        var cord = g.Patch(sw, pp);
        source.Replace(g.Build());
        var v0 = graph.Version;
        graph.Invalidate();
        Assert.Equal(v0 + 1, graph.Version);
        Assert.Equal(graph.Version, tooltip.Version);
        Assert.Equal(1, graphEvents);
        Assert.Equal(1, traceEvents);
        Assert.False(graph.IsLoaded);
        Assert.False(tooltip.TryGetTrace(pp.PortId, out _)); // sin caché obsoleta

        var after = await tooltip.GetTraceAsync(pp.PortId);
        Assert.Equal(TraceCompleteness.Complete, after.Completeness);
        Assert.Equal(4, after.Hops.Count);
        Assert.Equal(2, source.LoadCount);

        // Quitar el latiguillo.
        g.Remove(cord);
        source.Replace(g.Build());
        graph.Invalidate();
        Assert.Equal(v0 + 2, graph.Version);
        Assert.Equal(2, graphEvents);
        Assert.Equal(2, traceEvents);
        Assert.Equal(TraceCompleteness.MissingPatchCord, (await tooltip.GetTraceAsync(pp.PortId)).Completeness);
        Assert.Equal(TraceCompleteness.Free, (await tooltip.GetTraceAsync(sw.PortId)).Completeness);
    }

    [Fact]
    public async Task Invalidation_FaultyHandler_DoesNotBlockOtherSubscribers()
    {
        var graph = new TraceabilityGraphService(new InMemoryTraceabilityGraphSource());
        using var tooltip = new GraphPortTraceTooltipService(graph);
        var reached = 0;
        tooltip.TracesInvalidated += (_, _) => throw new InvalidOperationException("vista descargada");
        tooltip.TracesInvalidated += (_, _) => reached++;

        graph.Invalidate();
        Assert.Equal(1, reached);
        await graph.RefreshAsync();
        Assert.True(graph.IsLoaded);
        Assert.Equal(2, reached);
    }

    [Fact]
    public async Task Invalidation_Sqlite_CommandsInvalidateAndNextQueryIsFresh()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();
        var tooltip = fx.Get<IPortTraceTooltipService>();
        var invalidation = fx.Get<IPortTraceInvalidationSource>();
        var commands = fx.Get<IInfrastructureCommandService>();
        var graphEvents = 0;
        var traceEvents = 0;
        graph.GraphInvalidated += (_, _) => graphEvents++;
        invalidation.TracesInvalidated += (_, _) => traceEvents++;

        var sw29 = await fx.PortAsync("SW-Core-01", 29);
        var pp05 = await fx.PortAsync("PP-02", 5);
        Assert.Equal(TraceCompleteness.Free, (await tooltip.GetTraceAsync(sw29)).Completeness);
        Assert.Equal(TraceCompleteness.MissingPatchCord, (await tooltip.GetTraceAsync(pp05)).Completeness);
        var v0 = graph.Version;

        // Añadir latiguillo SW-Core-01 p29 → PP-02 p5 cierra el caso MissingPatchCord.
        var connect = await commands.ConnectSwitchToPatchPanelAsync(sw29, pp05);
        Assert.True(connect.Succeeded, connect.ErrorMessage);
        Assert.True(graph.Version > v0);
        Assert.True(graphEvents >= 1);
        Assert.True(traceEvents >= 1);
        var connected = await tooltip.GetTraceAsync(sw29);
        Assert.Equal(TraceCompleteness.Complete, connected.Completeness);
        Assert.Equal("AP-P1-SalaReuniones-03", connected.Hops[^1].Title);
        Assert.Equal(TraceCompleteness.Complete, (await tooltip.GetTraceAsync(pp05)).Completeness);

        // Quitarlo devuelve los estados originales inmediatamente.
        var v1 = graph.Version;
        var disconnect = await commands.DisconnectConnectionAsync(connect.Value!.Id);
        Assert.True(disconnect.Succeeded, disconnect.ErrorMessage);
        Assert.True(graph.Version > v1);
        Assert.Equal(TraceCompleteness.Free, (await tooltip.GetTraceAsync(sw29)).Completeness);
        Assert.Equal(TraceCompleteness.MissingPatchCord, (await tooltip.GetTraceAsync(pp05)).Completeness);
    }

    [Fact]
    public async Task RackTraces_PrecomputedPerRack_MatchSinglePortQueries()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();
        var rackId = await fx.RackAsync("RACK-CPD-01");

        var traces = await graph.GetPortTracesForRackAsync(rackId);
        Assert.NotEmpty(traces);
        foreach (var (portId, trace) in traces.Take(50))
        {
            Assert.True(graph.TryGetPortTrace(portId, out var single));
            Assert.Same(trace, single); // memorizada por índice
        }
    }

    private static TraceResolutionResult AssertTerminatesQuickly(Func<TraceResolutionResult> resolve)
    {
        var sw = Stopwatch.StartNew();
        var task = Task.Run(resolve);
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)), "La resolución no terminó (posible bucle infinito)");
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"La resolución tardó {sw.Elapsed}");
        return task.Result;
    }
}
