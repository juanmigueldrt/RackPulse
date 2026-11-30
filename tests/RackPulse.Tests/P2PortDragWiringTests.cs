using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;
using RackPulse.Core.Traceability;

namespace RackPulse.Tests;

/// <summary>
/// P2 · ORC-221: lógica del cableado arrastrando de puerto a puerto en el editor de rack
/// (<see cref="PortDragWiringCoordinator"/>, usada por <c>RackEditorViewModel.TryConnectPortsByDragAsync</c>).
/// </summary>
public sealed class P2PortDragWiringTests
{
    private static readonly PortId A = new(Guid.NewGuid());
    private static readonly PortId B = new(Guid.NewGuid());

    [Fact]
    public async Task SamePort_IsRejected_WithoutAnyServiceCall()
    {
        var validation = new FakeValidation(TopologyValidationResult.Valid);
        var connections = new FakeConnections();
        var permissionCalls = 0;
        var sut = new PortDragWiringCoordinator(validation, connections, (_, _, _) =>
        {
            permissionCalls++;
            return Task.FromResult(true);
        });

        var result = await sut.TryConnectAsync(A, A);

        Assert.Equal(PortDragWiringOutcome.SamePort, result.Outcome);
        Assert.Equal(0, permissionCalls);
        Assert.Equal(0, validation.Calls);
        Assert.Equal(0, connections.Calls);
    }

    [Fact]
    public async Task Denied_DoesNotValidateNorCreate_AndChecksRackScope()
    {
        var validation = new FakeValidation(TopologyValidationResult.Valid);
        var connections = new FakeConnections();
        Permission? asked = null;
        ResourceScopeTarget? scopeAsked = null;
        var sut = new PortDragWiringCoordinator(validation, connections, (p, t, _) =>
        {
            asked = p;
            scopeAsked = t;
            return Task.FromResult(false);
        });
        var rack = ResourceScopeTarget.Of(new RackId(Guid.NewGuid()));

        var result = await sut.TryConnectAsync(A, B, rack);

        Assert.Equal(PortDragWiringOutcome.Denied, result.Outcome);
        Assert.Equal(Permission.EditRacks | Permission.EditCabling, asked);
        Assert.Equal(rack, scopeAsked);
        Assert.Contains("Permiso denegado", result.Message);
        Assert.Equal(0, validation.Calls);
        Assert.Equal(0, connections.Calls);
    }

    [Fact]
    public async Task BlockingValidation_DoesNotCreate_AndExplainsReason()
    {
        var error = new TopologyIssue("PortBusy", TopologyIssueSeverity.Error, "El puerto ya tiene un latiguillo.");
        var validation = new FakeValidation(new TopologyValidationResult(new[] { error }));
        var connections = new FakeConnections();
        var sut = new PortDragWiringCoordinator(validation, connections);

        var result = await sut.TryConnectAsync(A, B, lookup: Info);

        Assert.Equal(PortDragWiringOutcome.Invalid, result.Outcome);
        Assert.Equal(1, validation.Calls);
        Assert.Equal(TopologyConnectionKind.PatchCable, validation.Last!.Kind);
        Assert.Equal(0, connections.Calls);
        Assert.Contains("El puerto ya tiene un latiguillo.", result.Message);
        Assert.Contains("SW-A · Puerto 1", result.Message);
    }

    [Fact]
    public async Task Warnings_AreReported_OnSuccess()
    {
        var warning = new TopologyIssue("PoeBudget", TopologyIssueSeverity.Warning, "Presupuesto PoE cerca del límite.");
        var validation = new FakeValidation(new TopologyValidationResult(new[] { warning }));
        var connections = new FakeConnections();
        var sut = new PortDragWiringCoordinator(validation, connections);

        var result = await sut.TryConnectAsync(A, B, lookup: Info);

        Assert.True(result.Succeeded);
        Assert.True(result.HasWarnings);
        Assert.Equal(1, connections.Calls);
        Assert.StartsWith("Conexión creada: SW-A · Puerto 1 ↔ PP-B · Puerto 2", result.Message);
        Assert.Contains("Presupuesto PoE", result.Message);
    }

    [Fact]
    public void Orient_PutsActiveDeviceFirst_WhenDraggingFromPanel()
    {
        Assert.Equal((B, A), PortDragWiringCoordinator.Orient(A, B, DeviceKind.PatchPanel, DeviceKind.Switch));
        Assert.Equal((A, B), PortDragWiringCoordinator.Orient(A, B, DeviceKind.Switch, DeviceKind.PatchPanel));
        Assert.Equal((A, B), PortDragWiringCoordinator.Orient(A, B, DeviceKind.Switch, DeviceKind.Router));
        Assert.Equal((A, B), PortDragWiringCoordinator.Orient(A, B, null, null));
    }

    [Fact]
    public async Task Unavailable_WithoutServices()
    {
        var result = await new PortDragWiringCoordinator(null, null).TryConnectAsync(A, B);
        Assert.Equal(PortDragWiringOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task Sqlite_DragFromPanelToSwitch_CreatesPatchCable_LogsActivity_InvalidatesGraph_ThenRejectsBusyPort()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var face = (await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(rackId, RackFace.Front))!;
        var sw = face.Devices.First(d => d.Kind == DeviceKind.Switch && d.Ports.Any(IsFree));
        var panel = face.Devices.First(d => d.Kind == DeviceKind.PatchPanel && d.Ports.Any(IsFree));
        var swPort = sw.Ports.First(IsFree);
        var panelPort = panel.Ports.Last(IsFree);
        PortDragEndpointInfo? Lookup(PortId id) =>
            id == swPort.Id ? new(id, sw.Name, swPort.Number, sw.Kind)
            : id == panelPort.Id ? new(id, panel.Name, panelPort.Number, panel.Kind)
            : null;

        await fx.SwitchToAsync("Laura Gómez"); // administradora: EditRacks + EditCabling
        var graph = fx.Get<ITraceabilityGraphService>();
        var versionBefore = graph.Version;
        var activityBefore = await CountActivityAsync(fx);
        var permissions = fx.Get<IPermissionService>();
        var sut = new PortDragWiringCoordinator(
            fx.Get<ITopologyValidationService>(),
            fx.Get<IConnectionCommandService>(),
            (p, t, ct) => permissions.CanAsync(p, t, ct));

        // Arrastre desde el panel hasta el switch: se orienta switch → panel como ConnectSwitchToPatchPanelAsync.
        var created = await sut.TryConnectAsync(panelPort.Id, swPort.Id, ResourceScopeTarget.Of(rackId), Lookup);

        Assert.True(created.Succeeded, created.Message);
        Assert.Equal(TopologyConnectionKind.PatchCable, created.Connection!.Kind);
        Assert.Equal(swPort.Id, created.Connection.FromPortId);
        Assert.Equal(panelPort.Id, created.Connection.ToPortId);
        Assert.Equal($"Conexión creada: {panel.Name} · Puerto {panelPort.Number} ↔ {sw.Name} · Puerto {swPort.Number}", created.Message.Split(" · Aviso:")[0]);
        Assert.True(graph.Version > versionBefore, "CreateConnectionAsync debe invalidar el grafo de trazabilidad.");
        Assert.Equal(activityBefore + 1, await CountActivityAsync(fx));

        // La cara recargada pinta el puerto ocupado.
        var reloaded = (await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(rackId, RackFace.Front))!;
        Assert.NotEqual(PortLinkState.Free, reloaded.Devices.SelectMany(d => d.Ports).Single(p => p.Id == swPort.Id).State);

        // Volver a usar el mismo puerto: error bloqueante de ITopologyValidationService, sin nueva conexión.
        var other = face.Devices.SelectMany(d => d.Ports).First(p => IsFree(p) && p.Id != panelPort.Id && p.Id != swPort.Id);
        await using (var db = fx.CreateDbContext())
        {
            var before = await db.Connections.CountAsync();
            var busy = await sut.TryConnectAsync(swPort.Id, other.Id, ResourceScopeTarget.Of(rackId));
            Assert.Equal(PortDragWiringOutcome.Invalid, busy.Outcome);
            Assert.NotEmpty(busy.Errors!);
            Assert.Equal(before, await db.Connections.CountAsync());
        }
    }

    [Fact]
    public async Task Sqlite_Viewer_IsDenied_BeforeValidation()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var face = (await fx.Get<IRackLayoutEditService>().GetRackFaceAsync(rackId, RackFace.Front))!;
        var free = face.Devices.SelectMany(d => d.Ports).Where(IsFree).Take(2).ToArray();
        await fx.SwitchToAsync("Sara Benítez");
        var permissions = fx.Get<IPermissionService>();
        var validation = new FakeValidation(TopologyValidationResult.Valid);
        var sut = new PortDragWiringCoordinator(validation, fx.Get<IConnectionCommandService>(), (p, t, ct) => permissions.CanAsync(p, t, ct));

        var result = await sut.TryConnectAsync(free[0].Id, free[1].Id, ResourceScopeTarget.Of(rackId));

        Assert.Equal(PortDragWiringOutcome.Denied, result.Outcome);
        Assert.Equal(0, validation.Calls);
    }

    private static bool IsFree(PortDto p) => p.Cable is null && p.State == PortLinkState.Free;

    private static PortDragEndpointInfo? Info(PortId id) =>
        id == A ? new(id, "SW-A", 1, DeviceKind.Switch) : id == B ? new(id, "PP-B", 2, DeviceKind.PatchPanel) : null;

    private static async Task<int> CountActivityAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.ActivityEntries.CountAsync();
    }

    private sealed class FakeValidation : ITopologyValidationService
    {
        private readonly TopologyValidationResult _result;

        public FakeValidation(TopologyValidationResult result) => _result = result;

        public int Calls { get; private set; }

        public ConnectionValidationRequest? Last { get; private set; }

        public Task<TopologyValidationResult> ValidateConnectionAsync(ConnectionValidationRequest request, CancellationToken ct = default)
        {
            Calls++;
            Last = request;
            return Task.FromResult(_result);
        }

        public Task<TopologyValidationResult> ValidateDevicePlacementAsync(DevicePlacementValidationRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TopologyValidationResult> ValidateEndpointAsync(EndpointValidationRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TopologyValidationResult> ValidateSnapshotAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeConnections : IConnectionCommandService
    {
        public int Calls { get; private set; }

        public Task<CommandResult<ConnectionDto>> CreateConnectionAsync(CreateConnectionCommand command, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(CommandResult.Ok(new ConnectionDto(
                Guid.NewGuid(), command.Kind, new PortId(command.Source.Id), new PortId(command.Target.Id), null, null, null,
                null, null, null, null, null, CableStatus.Active)));
        }

        public Task<CommandResult<ConnectionDto>> ConnectSwitchToPatchPanelAsync(PortId devicePortId, PortId panelPortId, CableAttributes? attributes = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<ConnectionDto>> ConnectPatchPanelToOutletAsync(PortId panelPortId, OutletId outletId, CableAttributes? attributes = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<ConnectionDto>> ConnectOutletToEndpointAsync(OutletId outletId, EndpointId endpointId, CableAttributes? attributes = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<ConnectionDto>> UpdateConnectionAsync(UpdateConnectionCommand command, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult> DisconnectConnectionAsync(Guid connectionId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CommandResult<int>> FreePortAsync(PortId portId, RackFace? face = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
