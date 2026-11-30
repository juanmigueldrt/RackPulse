using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Repositories;
using RackPulse.Mock;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// Cierre P2-1 · ORC-219 (impacto de editar una plantilla en uso), ORC-218 (estilo de conexiones de extremo a extremo
/// sobre SQLite) y casos borde de ORC-221 (cableado por arrastre) que no cubre <see cref="P2PortDragWiringTests"/>.
/// </summary>
public sealed class P2TemplateImpactAndConnectionsTests
{
    // =====================================================================================================
    // ORC-219 · SqliteDeviceLibraryService.GetTemplateImpactAsync
    // =====================================================================================================

    [Fact]
    public async Task TemplateImpact_UnusedTemplate_HasNoImpact_AndUnknownIsNull()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var library = fx.Get<IDeviceLibraryService>();
        var template = await UnusedSwitchTemplateAsync(fx);

        var impact = await library.GetTemplateImpactAsync(template.Id);

        Assert.NotNull(impact);
        Assert.False(impact!.HasImpact);
        Assert.Equal(0, impact.AffectedDeviceCount);
        Assert.Equal(0, impact.AffectedConnectionCount);
        Assert.Empty(impact.AffectedDevices);
        Assert.Equal(template.Id, impact.TemplateId);
        Assert.Equal($"{template.Vendor} {template.Model}", impact.TemplateName);

        Assert.Null(await library.GetTemplateImpactAsync(new DeviceTemplateId(Guid.NewGuid())));
        Assert.Null(await library.GetTemplateImpactAsync(new DeviceTemplateId(Guid.Empty)));
    }

    [Fact]
    public async Task TemplateImpact_CountsDevicesAndDistinctConnections_WithLocationDetails()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var library = fx.Get<IDeviceLibraryService>();
        var commands = fx.Get<IInfrastructureCommandService>();
        var template = await UnusedSwitchTemplateAsync(fx);

        var rack = await commands.CreateRackAsync(new CreateRackCommand("RACK-TPL-219", "Sala plantillas", 42));
        Assert.True(rack.Succeeded, rack.ErrorMessage);
        var rackId = rack.Value!.Id;
        async Task<RackDeviceDto> Mount(string name, int u, DeviceTemplateId? tpl, DeviceKind kind = DeviceKind.Switch, int h = 1)
        {
            var r = await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, kind, u, tpl is null ? h : template.HeightU, name, TemplateId: tpl));
            Assert.True(r.Succeeded, r.ErrorMessage);
            return r.Value!;
        }

        var t1 = await Mount("TPL-SW-1", 30, template.Id);
        var t2 = await Mount("TPL-SW-2", 10, template.Id);
        var t3 = await Mount("TPL-SW-3", 20, template.Id);
        await Mount("TPL-PP", 40, null, DeviceKind.PatchPanel);
        Assert.Equal(template.Ports.Count, t1.Ports.Count + (await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(rackId, RackFace.Back))!
            .Devices.Single(d => d.Id == t1.Id).Ports.Count);

        var (a, b) = TwoFrontRj45(template);
        // TPL-SW-1 ↔ TPL-SW-2 (una sola conexión que toca a los dos), TPL-SW-1 → panel, TPL-SW-3 sin cablear.
        Assert.True((await commands.CreateConnectionAsync(new CreateConnectionCommand(TopologyConnectionKind.PatchCable,
            TopologyNodeRef.Port(await fx.PortAsync("TPL-SW-1", a)), TopologyNodeRef.Port(await fx.PortAsync("TPL-SW-2", a))))).Succeeded);
        var toPanel = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("TPL-SW-1", b), await fx.PortAsync("TPL-PP", 1));
        Assert.True(toPanel.Succeeded, toPanel.ErrorMessage);

        var impact = await library.GetTemplateImpactAsync(template.Id);

        Assert.NotNull(impact);
        Assert.True(impact!.HasImpact);
        Assert.Equal(3, impact.AffectedDeviceCount);
        Assert.Equal(2, impact.AffectedConnectionCount); // distintas: el latiguillo SW-1 ↔ SW-2 cuenta una vez
        Assert.Equal(new[] { "TPL-SW-2", "TPL-SW-3", "TPL-SW-1" }, impact.AffectedDevices.Select(d => d.DeviceName).ToArray()); // rack → U
        Assert.All(impact.AffectedDevices, d =>
        {
            Assert.Equal(rackId, d.RackId);
            Assert.Equal("RACK-TPL-219", d.RackName);
        });
        var byName = impact.AffectedDevices.ToDictionary(d => d.DeviceName);
        Assert.Equal((t1.Id, 30, 2), (byName["TPL-SW-1"].DeviceId, byName["TPL-SW-1"].PositionU, byName["TPL-SW-1"].ConnectionCount));
        Assert.Equal((t2.Id, 10, 1), (byName["TPL-SW-2"].DeviceId, byName["TPL-SW-2"].PositionU, byName["TPL-SW-2"].ConnectionCount));
        Assert.Equal((t3.Id, 20, 0), (byName["TPL-SW-3"].DeviceId, byName["TPL-SW-3"].PositionU, byName["TPL-SW-3"].ConnectionCount));

        // Al borrar un equipo, el impacto se recalcula al vuelo.
        Assert.True((await commands.DeleteDeviceAsync(t2.Id)).Succeeded);
        var after = await library.GetTemplateImpactAsync(template.Id);
        Assert.Equal(2, after!.AffectedDeviceCount);
        Assert.Equal(1, after.AffectedConnectionCount);
    }

    [Fact]
    public async Task TemplateImpact_SpansSeveralRacks_OrderedByRackThenU()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var library = fx.Get<IDeviceLibraryService>();
        var template = await UnusedSwitchTemplateAsync(fx);

        List<(Guid Id, string Rack, int U)> expected;
        await using (var db = fx.CreateDbContext())
        {
            var picked = await db.Devices.AsNoTracking()
                .Where(d => d.Rack!.Name == "RACK-CPD-01" || d.Rack!.Name == "RACK-P1-01")
                .Select(d => new { d.Id, Rack = d.Rack!.Name, d.PositionU })
                .ToListAsync();
            var chosen = picked.GroupBy(d => d.Rack).SelectMany(g => g.OrderBy(d => d.PositionU).Take(2)).ToList();
            Assert.Equal(4, chosen.Count);
            var ids = chosen.Select(c => c.Id).ToList();
            await db.Devices.Where(d => ids.Contains(d.Id)).ExecuteUpdateAsync(s => s.SetProperty(d => d.TemplateId, template.Id.Value));
            expected = chosen.OrderBy(c => c.Rack, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.PositionU)
                .Select(c => (c.Id, c.Rack, c.PositionU)).ToList();
        }

        var impact = await library.GetTemplateImpactAsync(template.Id);

        Assert.Equal(4, impact!.AffectedDeviceCount);
        Assert.Equal(expected, impact.AffectedDevices.Select(d => (d.DeviceId.Value, d.RackName, d.PositionU)).ToList());
        await using (var db = fx.CreateDbContext())
        {
            var ids = expected.Select(e => e.Id).ToList();
            var distinct = await db.Connections.CountAsync(c =>
                (c.FromPort != null && ids.Contains(c.FromPort.DeviceId)) || (c.ToPort != null && ids.Contains(c.ToPort.DeviceId)));
            Assert.Equal(distinct, impact.AffectedConnectionCount);
            Assert.True(impact.AffectedConnectionCount <= impact.AffectedDevices.Sum(d => d.ConnectionCount));
        }
    }

    [Fact]
    public async Task MockTemplateImpact_KnownTemplateHasNoImpact_UnknownIsNull()
    {
        using var mock = new ServiceCollection().AddMockData().BuildServiceProvider();
        var library = mock.GetRequiredService<IDeviceLibraryService>();
        var templates = await library.GetTemplatesAsync();
        Assert.NotEmpty(templates);

        foreach (var template in templates)
        {
            var impact = await library.GetTemplateImpactAsync(template.Id);
            Assert.NotNull(impact);
            Assert.False(impact!.HasImpact);
            Assert.Equal(0, impact.AffectedConnectionCount);
            Assert.Empty(impact.AffectedDevices);
            Assert.Equal($"{template.Vendor} {template.Model}".Trim(), impact.TemplateName);
        }
        Assert.Null(await library.GetTemplateImpactAsync(new DeviceTemplateId(Guid.NewGuid())));
    }

    // =====================================================================================================
    // ORC-218 · color y tipo de conexión de extremo a extremo (comandos → repositorio → rack → grafo → traza → plano)
    // =====================================================================================================

    [Fact]
    public async Task ConnectionStyle_CreatedWithColor_PropagatesToRepositoryRackGraphAndTrace()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var commands = fx.Get<IInfrastructureCommandService>();
        var swPort = await fx.PortAsync("SW-Core-02", 40);
        var ppFront = await fx.PortAsync("PP-02", 24);
        var ppBack = await fx.PortAsync("PP-02", 24, RackFace.Back);

        var outlet = await commands.CreateOutletAsync(new OutletDraft("R-ORC218", "Pasillo 218"));
        Assert.True(outlet.Succeeded, outlet.ErrorMessage);
        var structured = await commands.ConnectPatchPanelToOutletAsync(ppFront, outlet.Value!.Id, new CableAttributes(Category: "Cat6A", Color: "#00aa00"));
        Assert.True(structured.Succeeded, structured.ErrorMessage);
        var patch = await commands.ConnectSwitchToPatchPanelAsync(swPort, ppFront, new CableAttributes(Color: "Rojo", LengthM: 1.5));
        Assert.True(patch.Succeeded, patch.ErrorMessage);

        // DTO del comando y fila persistida.
        Assert.Equal(TopologyConnectionKind.PatchCable, patch.Value!.Kind);
        Assert.Equal("Rojo", patch.Value.Color);
        Assert.Equal(TopologyConnectionKind.StructuredCabling, structured.Value!.Kind);
        Assert.Equal("#00aa00", structured.Value.Color);
        await using (var db = fx.CreateDbContext())
        {
            var rows = await db.Connections.AsNoTracking().Where(c => c.Id == patch.Value.Id || c.Id == structured.Value.Id)
                .Select(c => new { c.Id, c.Kind, c.Color }).ToListAsync();
            Assert.Contains(rows, r => r.Id == patch.Value.Id && r.Kind == ConnectionKind.PatchCable && r.Color == "Rojo");
            Assert.Contains(rows, r => r.Id == structured.Value.Id && r.Kind == ConnectionKind.StructuredCabling && r.Color == "#00aa00");
        }

        // Repositorio: GetRackPortCablesAsync lleva tipo y color por extremo.
        Guid swRack;
        await using (var db = fx.CreateDbContext())
        {
            swRack = await db.Ports.Where(p => p.Id == swPort.Value).Select(p => p.Device!.RackId).SingleAsync();
        }
        var links = await fx.Get<IConnectionRepository>().GetRackPortCablesAsync(swRack);
        Assert.Contains(links, l => l.PortId == swPort.Value && l.Kind == ConnectionKind.PatchCable && l.Color == "Rojo");
        Guid ppRack;
        await using (var db = fx.CreateDbContext())
        {
            ppRack = await db.Ports.Where(p => p.Id == ppBack.Value).Select(p => p.Device!.RackId).SingleAsync();
        }
        var ppLinks = await fx.Get<IConnectionRepository>().GetRackPortCablesAsync(ppRack);
        Assert.Contains(ppLinks, l => l.PortId == ppBack.Value && l.Kind == ConnectionKind.StructuredCabling && l.Color == "#00aa00");
        Assert.Contains(ppLinks, l => l.PortId == ppFront.Value && l.Kind == ConnectionKind.PatchCable && l.Color == "Rojo");

        // Rack: CableVisualDto real en el puerto del switch (continuo) y, vía el editor (GetRackFaceAsync), en el trasero
        // del panel (discontinuo) y en su frontal (latiguillo rojo).
        var rack = await fx.Get<IRackQueryService>().GetRackAsync(new RackId(swRack));
        var swDto = rack!.Devices.SelectMany(d => d.Ports).Single(p => p.Id == swPort);
        Assert.Equal(new CableVisualDto(TopologyConnectionKind.PatchCable, "Rojo", CableStatus.Active), swDto.Cable);
        foreach (var theme in Enum.GetValues<ConnectionVisualTheme>())
        {
            var style = ConnectionVisualHelper.Resolve(swDto.Cable!, theme);
            Assert.False(style.IsDashed);
            Assert.Equal(ConnectionColorSource.Explicit, style.ColorSource);
            Assert.True(style.ContrastRatio >= ConnectionVisualHelper.MinContrastRatio);
        }
        Assert.Equal("#FFE03131", ConnectionVisualHelper.Resolve(swDto.Cable!, ConnectionVisualTheme.Light).StrokeColor);

        var ppBackFace = await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(new RackId(ppRack), RackFace.Back);
        var ppBackDto = ppBackFace!.Devices.SelectMany(d => d.Ports).Single(p => p.Id == ppBack);
        var ppFrontFace = await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(new RackId(ppRack), RackFace.Front);
        Assert.Equal(new CableVisualDto(TopologyConnectionKind.PatchCable, "Rojo", CableStatus.Active),
            ppFrontFace!.Devices.SelectMany(d => d.Ports).Single(p => p.Id == ppFront).Cable);
        Assert.Equal(TopologyConnectionKind.StructuredCabling, ppBackDto.Cable?.Kind);
        var dashed = ConnectionVisualHelper.Resolve(ppBackDto.Cable!, ConnectionVisualTheme.Dark);
        Assert.True(dashed.IsDashed);
        Assert.NotEmpty(dashed.DashArray);
        Assert.True(dashed.ContrastRatio >= ConnectionVisualHelper.MinContrastRatio);

        // Grafo: las aristas llevan el color guardado.
        var index = await fx.Get<ITraceabilityGraphService>().GetIndexAsync();
        Assert.Contains(index.GetIncidentEdges(TraceNodeKey.ForPort(swPort)), e => e.Kind == TraceEdgeKind.PatchCable && e.Color == "Rojo");
        var structuredEdge = Assert.Single(index.Edges, e => e.Id.Value == structured.Value.Id);
        Assert.Equal(TraceEdgeKind.StructuredCabling, structuredEdge.Kind);
        Assert.Equal("#00aa00", structuredEdge.Color);
        Assert.Contains(TraceNodeKey.ForOutlet(outlet.Value.Id), new[] { structuredEdge.A, structuredEdge.B });

        // Traza: los saltos llegan por el latiguillo rojo y por el estructurado verde.
        var trace = await fx.Get<IPortTraceTooltipService>().GetTraceAsync(swPort);
        Assert.Contains(trace.Hops, h => h.IncomingCable == new CableVisualDto(TopologyConnectionKind.PatchCable, "Rojo", CableStatus.Active));
        Assert.Contains(trace.Hops, h => h.IncomingCable == new CableVisualDto(TopologyConnectionKind.StructuredCabling, "#00aa00", CableStatus.Active));
    }

    [Fact]
    public async Task ConnectionStyle_UpdateColorAndStatus_ReachesFloorPlanAndTrace()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var commands = fx.Get<IInfrastructureCommandService>();

        Guid connectionId, outletId, floorId;
        await using (var db = fx.CreateDbContext())
        {
            var run = await db.CableRuns.AsNoTracking().Where(r => r.ToOutletId != null).OrderBy(r => r.Id).FirstAsync();
            outletId = run.ToOutletId!.Value;
            floorId = run.FloorId;
            connectionId = await db.Connections.Where(c => c.Kind == ConnectionKind.StructuredCabling && c.ToOutletId == outletId).Select(c => c.Id).SingleAsync();
        }

        var updated = await commands.UpdateConnectionAsync(new UpdateConnectionCommand(connectionId, new CableAttributes(Category: "Cat6A", Color: "Azul", Status: CableStatus.Faulty)));
        Assert.True(updated.Succeeded, updated.ErrorMessage);
        Assert.Equal("Azul", updated.Value!.Color);
        Assert.Equal(CableStatus.Faulty, updated.Value.Status);

        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(new FloorId(floorId));
        var cable = plan!.CableRuns.First(r => r.ToOutlet?.Value == outletId).Cable;
        Assert.Equal(new CableVisualDto(TopologyConnectionKind.StructuredCabling, "Azul", CableStatus.Faulty), cable);
        var style = ConnectionVisualHelper.Resolve(cable!, ConnectionVisualTheme.Light);
        Assert.True(style.IsDashed);
        Assert.True(style.IsFaulty);
        Assert.Equal(ConnectionColorSource.Explicit, style.ColorSource);

        // Color no reconocido: se guarda tal cual y el pintado cae al fallback por estado (averiado).
        Assert.True((await commands.UpdateConnectionAsync(new UpdateConnectionCommand(connectionId, new CableAttributes(Color: "fucsia-neón", Status: CableStatus.Faulty)))).Succeeded);
        var plan2 = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(new FloorId(floorId));
        var cable2 = plan2!.CableRuns.First(r => r.ToOutlet?.Value == outletId).Cable!;
        Assert.Equal("fucsia-neón", cable2.Color);
        var fallback = ConnectionVisualHelper.Resolve(cable2, ConnectionVisualTheme.Dark);
        Assert.Equal(ConnectionColorSource.StatusFallback, fallback.ColorSource);
        Assert.True(fallback.IsDashed);
        Assert.True(fallback.ContrastRatio >= ConnectionVisualHelper.MinContrastRatio);
    }

    [Theory]
    [InlineData(TopologyConnectionKind.PatchCable, false)]
    [InlineData(TopologyConnectionKind.UserDrop, false)]
    [InlineData(TopologyConnectionKind.StructuredCabling, true)]
    public void ConnectionStyle_SpanishNamesAndHex_ResolveIdenticallyInBothThemes(TopologyConnectionKind kind, bool dashed)
    {
        foreach (var theme in Enum.GetValues<ConnectionVisualTheme>())
        {
            var byName = ConnectionVisualHelper.Resolve(kind, "Rojo", CableStatus.Active, theme);
            var byHex = ConnectionVisualHelper.Resolve(kind, "#E03131", CableStatus.Active, theme);
            Assert.Equal(byHex.StrokeColor, byName.StrokeColor);
            Assert.Equal(dashed, byName.IsDashed);
            Assert.Equal(ConnectionColorSource.Explicit, byName.ColorSource);
            Assert.True(byName.ContrastRatio >= ConnectionVisualHelper.MinContrastRatio);
        }
    }

    // =====================================================================================================
    // ORC-221 · casos borde del cableado por arrastre sobre SQLite real
    // =====================================================================================================

    [Fact]
    public async Task DragWiring_UserWithEditRacksButWithoutEditCabling_IsDenied_InUiAndBackend()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using (var db = fx.CreateDbContext())
        {
            var carlos = await db.Users.SingleAsync(u => u.Name == "Carlos Méndez");
            carlos.Permissions = (carlos.Permissions | Permission.EditRacks) & ~Permission.EditCabling;
            await db.SaveChangesAsync();
        }
        await fx.SwitchToAsync("Carlos Méndez"); // técnico con ámbito HQ: puede editar racks, pero ya no cablear
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var (from, to) = await FreeSwitchAndPanelPortsAsync(fx, rackId);
        var permissions = fx.Get<IPermissionService>();
        var scope = ResourceScopeTarget.Of(rackId);
        Assert.True(await permissions.CanAsync(Permission.EditRacks, scope));
        Assert.False(await permissions.CanAsync(Permission.EditCabling, scope));

        var validation = new CountingValidation(fx.Get<ITopologyValidationService>());
        var sut = new PortDragWiringCoordinator(validation, fx.Get<IConnectionCommandService>(), (p, t, ct) => permissions.CanAsync(p, t, ct));
        var connectionsBefore = await ConnectionCountAsync(fx);
        var graph = fx.Get<ITraceabilityGraphService>();
        var version = graph.Version;

        var result = await sut.TryConnectAsync(from, to, scope);

        Assert.Equal(PortDragWiringOutcome.Denied, result.Outcome);
        Assert.Equal(0, validation.Calls);
        // El backend también lo rechaza aunque la UI no lo filtrara (PermissionGate exige EditCabling).
        var direct = await fx.Get<IConnectionCommandService>().CreateConnectionAsync(
            new CreateConnectionCommand(TopologyConnectionKind.PatchCable, TopologyNodeRef.Port(from), TopologyNodeRef.Port(to)));
        AssertDenied(direct);
        Assert.Equal(connectionsBefore, await ConnectionCountAsync(fx));
        Assert.Equal(version, graph.Version);
    }

    [Fact]
    public async Task DragWiring_FloorScopedTechnician_DeniedOutsideScope_AllowedInsideScope()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Hugo Medina"); // EditRacks + EditCabling solo en HQ · P1
        var permissions = fx.Get<IPermissionService>();
        var sut = new PortDragWiringCoordinator(fx.Get<ITopologyValidationService>(), fx.Get<IConnectionCommandService>(), (p, t, ct) => permissions.CanAsync(p, t, ct));

        var cpd = await fx.RackAsync("RACK-CPD-01");
        var (cpdFrom, cpdTo) = await FreeSwitchAndPanelPortsAsync(fx, cpd);
        var outside = await sut.TryConnectAsync(cpdFrom, cpdTo, ResourceScopeTarget.Of(cpd));
        Assert.Equal(PortDragWiringOutcome.Denied, outside.Outcome);

        var p1 = await fx.RackAsync("RACK-P1-01");
        var (p1From, p1To) = await FreeSwitchAndPanelPortsAsync(fx, p1);
        var inside = await sut.TryConnectAsync(p1From, p1To, ResourceScopeTarget.Of(p1));
        Assert.True(inside.Succeeded, inside.Message);
        Assert.Equal(p1From, inside.Connection!.FromPortId);
    }

    [Fact]
    public async Task DragWiring_TwoSwitchesOfSameRack_SfpUplink_CreatesPatch_InvalidatesGraph_AndTraceSeesIt()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var commands = fx.Get<IInfrastructureCommandService>();
        var rack = await commands.CreateRackAsync(new CreateRackCommand("RACK-221-UPLINK", "Sala 221", 12));
        Assert.True(rack.Succeeded, rack.ErrorMessage);
        Assert.True((await commands.CreateDeviceAsync(new CreateDeviceCommand(rack.Value!.Id, DeviceKind.Switch, 10, 1, "SW-221-A"))).Succeeded);
        Assert.True((await commands.CreateDeviceAsync(new CreateDeviceCommand(rack.Value.Id, DeviceKind.Switch, 8, 1, "SW-221-B"))).Succeeded);
        var a = await fx.PortAsync("SW-221-A", 25);
        var b = await fx.PortAsync("SW-221-B", 25);
        var graph = fx.Get<ITraceabilityGraphService>();
        await graph.GetIndexAsync();
        var version = graph.Version;
        var permissions = fx.Get<IPermissionService>();
        var sut = new PortDragWiringCoordinator(fx.Get<ITopologyValidationService>(), fx.Get<IConnectionCommandService>(), (p, t, ct) => permissions.CanAsync(p, t, ct));

        var result = await sut.TryConnectAsync(b, a, ResourceScopeTarget.Of(rack.Value.Id),
            id => id == a ? new PortDragEndpointInfo(id, "SW-221-A", 25, DeviceKind.Switch) : new PortDragEndpointInfo(id, "SW-221-B", 25, DeviceKind.Switch));

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(b, result.Connection!.FromPortId); // entre equipos activos se respeta el sentido del arrastre
        Assert.Equal(a, result.Connection.ToPortId);
        Assert.StartsWith("Conexión creada: SW-221-B · Puerto 25 ↔ SW-221-A · Puerto 25", result.Message, StringComparison.Ordinal);
        Assert.True(graph.Version > version);
        var index = await graph.GetIndexAsync();
        Assert.Contains(index.GetIncidentEdges(TraceNodeKey.ForPort(a)), e => e.Id.Value == result.Connection.Id && e.Kind == TraceEdgeKind.PatchCable);
        var bom = await fx.Get<RackPulse.Contracts.Reports.IRackBomService>().BuildRackBomAsync(rack.Value.Id);
        Assert.Equal(1, bom!.Connections.PatchCableCount);
        Assert.Equal(1, bom.Connections.ByMedium.Single(m => m.Medium == PortMedium.SfpPlus).PatchCables);
    }

    [Fact]
    public async Task DragWiring_TopologyErrors_FromRealValidation_DoNotWrite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var permissions = fx.Get<IPermissionService>();
        var sut = new PortDragWiringCoordinator(fx.Get<ITopologyValidationService>(), fx.Get<IConnectionCommandService>(), (p, t, ct) => permissions.CanAsync(p, t, ct));
        var graph = fx.Get<ITraceabilityGraphService>();
        var version = graph.Version;
        var before = await ConnectionCountAsync(fx);

        // RJ-45 ↔ SFP+: tipos incompatibles.
        var incompatible = await sut.TryConnectAsync(await fx.PortAsync("SW-Core-01", 52), await fx.PortAsync("PP-02", 23));
        Assert.Equal(PortDragWiringOutcome.Invalid, incompatible.Outcome);
        Assert.Contains(incompatible.Errors!, e => e.Code == TopologyRuleCode.IncompatiblePortTypes);

        // Panel ↔ panel: bucle de parcheo.
        var loop = await sut.TryConnectAsync(await fx.PortAsync("PP-02", 23), await fx.PortAsync("PP-02", 24));
        Assert.Equal(PortDragWiringOutcome.Invalid, loop.Outcome);
        Assert.Contains(loop.Errors!, e => e.Code == TopologyRuleCode.PatchPanelLoop);

        // Lado ya ocupado.
        var busy = await sut.TryConnectAsync(await fx.PortAsync("SW-Core-01", 29), await fx.PortAsync("PP-01", 14));
        Assert.Equal(PortDragWiringOutcome.Invalid, busy.Outcome);
        Assert.Contains(busy.Errors!, e => e.Code == TopologyRuleCode.PortSideAlreadyOccupied);

        Assert.Equal(before, await ConnectionCountAsync(fx));
        Assert.Equal(version, graph.Version);
    }

    [Fact]
    public async Task DragWiring_BackendRejection_AfterValidPrecheck_ReportsFailed()
    {
        var connections = new RejectingConnections();
        var sut = new PortDragWiringCoordinator(new AlwaysValid(), connections, (_, _, _) => Task.FromResult(true));
        var a = new PortId(Guid.NewGuid());
        var b = new PortId(Guid.NewGuid());

        var result = await sut.TryConnectAsync(a, b, lookup: id => new PortDragEndpointInfo(id, id == a ? "SW-X" : "SW-Y", 7, DeviceKind.Switch));

        Assert.Equal(PortDragWiringOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Null(result.Connection);
        Assert.Equal(1, connections.Calls);
        Assert.StartsWith("No se pudo crear la conexión SW-X · Puerto 7 ↔ SW-Y · Puerto 7:", result.Message, StringComparison.Ordinal);
        Assert.Contains("Carrera perdida", result.Message, StringComparison.Ordinal);
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private static async Task<DeviceTemplateDto> UnusedSwitchTemplateAsync(SqliteTestFixture fx)
    {
        var library = fx.Get<IDeviceLibraryService>();
        foreach (var t in (await library.GetTemplatesAsync()).Where(t => t.Kind == DeviceKind.Switch && t.HeightU == 1))
        {
            var front = t.Ports.Where(p => p.Face == RackFace.Front && p.Medium == PortMedium.Rj45).Select(p => p.Number).ToHashSet();
            if (front.Count >= 2 && !(await library.GetTemplateImpactAsync(t.Id))!.HasImpact) return t;
        }
        throw new InvalidOperationException("La semilla no tiene una plantilla de switch 1U sin uso.");
    }

    private static (int A, int B) TwoFrontRj45(DeviceTemplateDto template)
    {
        var numbers = template.Ports.Where(p => p.Face == RackFace.Front && p.Medium == PortMedium.Rj45).Select(p => p.Number).OrderBy(n => n).Take(2).ToArray();
        return (numbers[0], numbers[1]);
    }

    private static async Task<(PortId Switch, PortId Panel)> FreeSwitchAndPanelPortsAsync(SqliteTestFixture fx, RackId rackId)
    {
        var face = (await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(rackId, RackFace.Front))!;
        static bool Free(PortDto p) => p.Cable is null && p.State == PortLinkState.Free && p.Medium == PortMedium.Rj45;
        var sw = face.Devices.First(d => d.Kind == DeviceKind.Switch && d.Ports.Any(Free)).Ports.First(Free);
        var pp = face.Devices.First(d => d.Kind == DeviceKind.PatchPanel && d.Ports.Any(Free)).Ports.Last(Free);
        return (sw.Id, pp.Id);
    }

    private static async Task<int> ConnectionCountAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.Connections.CountAsync();
    }

    private sealed class CountingValidation : ITopologyValidationService
    {
        private readonly ITopologyValidationService _inner;

        public CountingValidation(ITopologyValidationService inner) => _inner = inner;

        public int Calls { get; private set; }

        public Task<TopologyValidationResult> ValidateConnectionAsync(ConnectionValidationRequest request, CancellationToken ct = default)
        {
            Calls++;
            return _inner.ValidateConnectionAsync(request, ct);
        }

        public Task<TopologyValidationResult> ValidateDevicePlacementAsync(DevicePlacementValidationRequest request, CancellationToken ct = default) => _inner.ValidateDevicePlacementAsync(request, ct);

        public Task<TopologyValidationResult> ValidateEndpointAsync(EndpointValidationRequest request, CancellationToken ct = default) => _inner.ValidateEndpointAsync(request, ct);

        public Task<TopologyValidationResult> ValidateSnapshotAsync(CancellationToken ct = default) => _inner.ValidateSnapshotAsync(ct);
    }

    private sealed class AlwaysValid : ITopologyValidationService
    {
        public Task<TopologyValidationResult> ValidateConnectionAsync(ConnectionValidationRequest request, CancellationToken ct = default) => Task.FromResult(TopologyValidationResult.Valid);

        public Task<TopologyValidationResult> ValidateDevicePlacementAsync(DevicePlacementValidationRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TopologyValidationResult> ValidateEndpointAsync(EndpointValidationRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TopologyValidationResult> ValidateSnapshotAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class RejectingConnections : IConnectionCommandService
    {
        public int Calls { get; private set; }

        public Task<CommandResult<ConnectionDto>> CreateConnectionAsync(CreateConnectionCommand command, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(CommandResult<ConnectionDto>.Fail(CommandErrorCode.Conflict, "Carrera perdida: otro usuario ocupó el puerto."));
        }

        public Task<CommandResult<ConnectionDto>> ConnectSwitchToPatchPanelAsync(PortId devicePortId, PortId panelPortId, CableAttributes? attributes = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<ConnectionDto>> ConnectPatchPanelToOutletAsync(PortId panelPortId, OutletId outletId, CableAttributes? attributes = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<ConnectionDto>> ConnectOutletToEndpointAsync(OutletId outletId, EndpointId endpointId, CableAttributes? attributes = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<ConnectionDto>> UpdateConnectionAsync(UpdateConnectionCommand command, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult> DisconnectConnectionAsync(Guid connectionId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<int>> FreePortAsync(PortId portId, RackFace? face = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
