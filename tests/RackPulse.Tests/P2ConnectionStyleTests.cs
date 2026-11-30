using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;

namespace RackPulse.Tests;

/// <summary>
/// P2 · ORC-218: <c>ConnectionEntity.Color</c> y <c>Kind</c> viajan hasta los DTO que pintan el rack
/// (<see cref="PortDto.Cable"/>), la traza (<see cref="TraceHopDto.IncomingCable"/>) y el plano (<see cref="CableRunDto.Cable"/>).
/// </summary>
public sealed class P2ConnectionStyleTests
{
    [Fact]
    public void CableOf_MapsKindColorAndStatus()
    {
        var a = TraceNodeKey.ForPort(new PortId(Guid.NewGuid()));
        var b = TraceNodeKey.ForOutlet(new OutletId(Guid.NewGuid()));
        var structured = new GraphEdge(new TraceEdgeId(Guid.NewGuid()), TraceEdgeKind.StructuredCabling, a, b, Color: "Azul");
        var faulty = new GraphEdge(new TraceEdgeId(Guid.NewGuid()), TraceEdgeKind.PatchCable, a, b, State: TraceEdgeState.LinkDown);

        var s = PortTraceDtoBuilder.CableOf(structured);
        Assert.Equal(TopologyConnectionKind.StructuredCabling, s.Kind);
        Assert.Equal("Azul", s.Color);
        Assert.Equal(CableStatus.Active, s.Status);
        Assert.True(ConnectionVisualHelper.Resolve(s, ConnectionVisualTheme.Dark).IsDashed);

        var f = PortTraceDtoBuilder.CableOf(faulty);
        Assert.Equal(TopologyConnectionKind.PatchCable, f.Kind);
        Assert.Equal(CableStatus.Faulty, f.Status);
        Assert.False(ConnectionVisualHelper.Resolve(f, ConnectionVisualTheme.Light).IsDashed);
    }

    [Fact]
    public async Task Color_And_Kind_ReachRackTraceAndFloorPlan()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();

        Guid patchPortId, rackId, structuredOutletId, floorId;
        await using (var db = fx.CreateDbContext())
        {
            var patch = await db.Connections
                .Include(c => c.FromPort!).ThenInclude(p => p.Device)
                .Where(c => c.Kind == ConnectionKind.PatchCable && c.FromPortId != null && c.ToPortId != null && c.FromPort!.Face == RackFace.Front)
                .OrderBy(c => c.Id)
                .FirstAsync();
            patch.Color = "Rojo";
            patchPortId = patch.FromPortId!.Value;
            rackId = patch.FromPort!.Device!.RackId;

            var run = await db.CableRuns.Where(r => r.ToOutletId != null).OrderBy(r => r.Id).FirstAsync();
            structuredOutletId = run.ToOutletId!.Value;
            floorId = run.FloorId;
            var structured = await db.Connections.FirstAsync(c => c.Kind == ConnectionKind.StructuredCabling && c.ToOutletId == structuredOutletId);
            structured.Color = "#00aa00";
            await db.SaveChangesAsync();
        }

        // Rack: el puerto del latiguillo lleva su cable (continuo, color guardado).
        var rack = await fx.Get<IRackQueryService>().GetRackAsync(new RackId(rackId));
        Assert.NotNull(rack);
        var port = rack!.Devices.SelectMany(d => d.Ports).Single(p => p.Id.Value == patchPortId);
        Assert.NotNull(port.Cable);
        Assert.Equal(TopologyConnectionKind.PatchCable, port.Cable!.Kind);
        Assert.Equal("Rojo", port.Cable.Color);
        var portStyle = ConnectionVisualHelper.Resolve(port.Cable, ConnectionVisualTheme.Dark);
        Assert.False(portStyle.IsDashed);
        Assert.Equal(ConnectionColorSource.Explicit, portStyle.ColorSource);

        // Traza: algún salto llega por ese latiguillo rojo.
        var trace = await fx.Get<IPortTraceTooltipService>().GetTraceAsync(new PortId(patchPortId));
        Assert.Contains(trace.Hops, h => h.IncomingCable is { Kind: TopologyConnectionKind.PatchCable, Color: "Rojo" });

        // Plano: el tendido de la roseta lleva el cableado estructurado verde (discontinuo).
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(new FloorId(floorId));
        Assert.NotNull(plan);
        var cable = plan!.CableRuns.First(r => r.ToOutlet?.Value == structuredOutletId).Cable;
        Assert.NotNull(cable);
        Assert.Equal(TopologyConnectionKind.StructuredCabling, cable!.Kind);
        Assert.Equal("#00aa00", cable.Color);
        var runStyle = ConnectionVisualHelper.Resolve(cable, ConnectionVisualTheme.Light);
        Assert.True(runStyle.IsDashed);
        Assert.Equal(ConnectionColorSource.Explicit, runStyle.ColorSource);
        Assert.True(runStyle.ContrastRatio >= ConnectionVisualHelper.MinContrastRatio);
    }
}
