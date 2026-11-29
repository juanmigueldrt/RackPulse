using RackPulse.Contracts;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Validation;

namespace RackPulse.Tests;

/// <summary>
/// Reglas de validación topológica (M4-01) sobre snapshots en memoria (<see cref="TopologyValidator"/>) y, para las
/// reglas que dependen de datos reales, sobre la semilla en SQLite (<see cref="ITopologyValidationService"/>).
/// </summary>
public sealed class TopologyValidationTests
{
    // =====================================================================================================
    // Bloqueante 1: un enlace por lado de puerto
    // =====================================================================================================

    [Fact]
    public void Rule1_SecondLinkOnSamePortSide_IsRejected()
    {
        var t = new Topology();
        var existing = t.Patch(t.SwPort(1), t.PanelPort("PP-A", 1));

        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(2), t.PanelPort("PP-A", 1)));

        Assert.False(r.IsValid);
        var issue = Assert.Single(r.Errors, e => e.Code == TopologyRuleCode.PortSideAlreadyOccupied);
        Assert.Equal(existing, issue.SecondaryEntityId);
        Assert.Contains("frontal", issue.Message);
    }

    [Fact]
    public void Rule1_SecondLinkOnSwitchPort_IsRejected()
    {
        var t = new Topology();
        t.Patch(t.SwPort(1), t.PanelPort("PP-A", 1));

        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(1), t.PanelPort("PP-A", 2)));

        Assert.False(r.IsValid);
        Assert.True(r.Contains(TopologyRuleCode.PortSideAlreadyOccupied));
    }

    [Fact]
    public void Rule1_OppositeFaceOfPatchPanelPort_IsAllowed()
    {
        var t = new Topology();
        t.Patch(t.SwPort(1), t.PanelPort("PP-A", 1));
        var outlet = t.Outlet("R-001");

        var r = t.Validator().ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.StructuredCabling, TopologyNodeRef.Port(new PortId(t.PanelPort("PP-A", 1))), TopologyNodeRef.Outlet(new OutletId(outlet))));

        Assert.True(r.IsValid, string.Join("; ", r.Errors.Select(e => e.Message)));
        Assert.Empty(r.Issues);
    }

    [Fact]
    public void Rule1_SameFaceTwiceOnBackOfPanel_IsRejected()
    {
        var t = new Topology();
        var o1 = t.Outlet("R-001");
        var o2 = t.Outlet("R-002");
        t.Structured(t.PanelPort("PP-A", 1), o1);

        var r = t.Validator().ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.StructuredCabling, TopologyNodeRef.Port(new PortId(t.PanelPort("PP-A", 1))), TopologyNodeRef.Outlet(new OutletId(o2))));

        Assert.False(r.IsValid);
        Assert.True(r.Contains(TopologyRuleCode.PortSideAlreadyOccupied));
        Assert.Contains("trasera", r.Errors.First(e => e.Code == TopologyRuleCode.PortSideAlreadyOccupied).Message);
    }

    [Fact]
    public void Rule1_EditingWithExcludeConnectionId_IsAllowed()
    {
        var t = new Topology();
        var existing = t.Patch(t.SwPort(1), t.PanelPort("PP-A", 1));

        // Re-parchear el mismo cable desde otro puerto del switch.
        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(2), t.PanelPort("PP-A", 1)) with { ExcludeConnectionId = existing });

        Assert.True(r.IsValid, string.Join("; ", r.Errors.Select(e => e.Message)));
    }

    // =====================================================================================================
    // Bloqueante 2: medios incompatibles
    // =====================================================================================================

    [Fact]
    public void Rule2_Rj45ToSfpPlus_IsIncompatible()
    {
        var t = new Topology();
        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(25), t.PanelPort("PP-A", 1)));

        Assert.False(r.IsValid);
        var issue = Assert.Single(r.Errors);
        Assert.Equal(TopologyRuleCode.IncompatiblePortTypes, issue.Code);
        Assert.Contains("SFP+", issue.Message);
        Assert.Contains("RJ45", issue.Message);
    }

    [Fact]
    public void Rule2_SfpPlusToUtpOutlet_IsIncompatible()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-009");
        var r = t.Validator().ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.StructuredCabling, TopologyNodeRef.Outlet(new OutletId(outlet)), TopologyNodeRef.Port(new PortId(t.SwPort(25)))));

        Assert.False(r.IsValid);
        Assert.True(r.Contains(TopologyRuleCode.IncompatiblePortTypes));
    }

    [Fact]
    public void Rule2_SfpPlusToSfpPlus_IsAllowed()
    {
        var t = new Topology();
        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(25), t.Sw2Port(25)));
        Assert.True(r.IsValid, string.Join("; ", r.Errors.Select(e => e.Message)));
    }

    [Fact]
    public void Rule2_InvalidShape_IsRejected()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-1");
        var r = t.Validator().ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.UserDrop, TopologyNodeRef.Port(new PortId(t.SwPort(1))), TopologyNodeRef.Outlet(new OutletId(outlet))));
        Assert.True(r.Contains(TopologyRuleCode.InvalidConnectionShape));
    }

    // =====================================================================================================
    // Bloqueante 3: bucles entre patch panels
    // =====================================================================================================

    [Fact]
    public void Rule3_DirectLoopBetweenTwoPanels_IsRejected()
    {
        var t = new Topology();
        t.Patch(t.PanelPort("PP-A", 1), t.PanelPort("PP-B", 1));

        var r = t.Validator().ValidateConnection(PatchRequest(t.PanelPort("PP-B", 2), t.PanelPort("PP-A", 2)));

        Assert.False(r.IsValid);
        var issue = Assert.Single(r.Errors);
        Assert.Equal(TopologyRuleCode.PatchPanelLoop, issue.Code);
        Assert.Contains("PP-A", issue.Message);
        Assert.Contains("PP-B", issue.Message);
    }

    [Fact]
    public void Rule3_IndirectMultiHopLoop_IsRejected()
    {
        var t = new Topology();
        t.Patch(t.PanelPort("PP-A", 1), t.PanelPort("PP-B", 1));
        t.Patch(t.PanelPort("PP-B", 2), t.PanelPort("PP-C", 2));

        var r = t.Validator().ValidateConnection(PatchRequest(t.PanelPort("PP-C", 3), t.PanelPort("PP-A", 3)));

        Assert.False(r.IsValid);
        var issue = Assert.Single(r.Errors);
        Assert.Equal(TopologyRuleCode.PatchPanelLoop, issue.Code);
        Assert.Contains("PP-C", issue.Message);
    }

    [Fact]
    public void Rule3_SamePanelTwoPorts_IsLoop()
    {
        var t = new Topology();
        var r = t.Validator().ValidateConnection(PatchRequest(t.PanelPort("PP-A", 1), t.PanelPort("PP-A", 2)));
        Assert.True(r.Contains(TopologyRuleCode.PatchPanelLoop));
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Rule3_LoopClosedViaStructuredBackbone_IsRejected()
    {
        var t = new Topology();
        // Mismo vértice físico (PP-A#1 ↔ PP-B#1) ya unido por la trasera: un latiguillo frontal lo cerraría en bucle.
        t.Connection(TopologyConnectionKind.PatchCable, t.PanelPort("PP-A", 1), t.PanelPort("PP-B", 1), fromFace: RackFace.Back, toFace: RackFace.Back);

        var r = t.Validator().ValidateConnection(PatchRequest(t.PanelPort("PP-A", 1), t.PanelPort("PP-B", 1)));
        Assert.True(r.Contains(TopologyRuleCode.PatchPanelLoop));
    }

    [Fact]
    public void Rule3_ChainWithoutLoop_IsAllowedAndSnapshotLoopIsDetected()
    {
        var t = new Topology();
        t.Patch(t.PanelPort("PP-A", 1), t.PanelPort("PP-B", 1));
        Assert.True(t.Validator().ValidateConnection(PatchRequest(t.PanelPort("PP-B", 2), t.PanelPort("PP-C", 2))).IsValid);

        t.Patch(t.PanelPort("PP-B", 2), t.PanelPort("PP-C", 2));
        t.Patch(t.PanelPort("PP-C", 3), t.PanelPort("PP-A", 3));
        var snapshot = t.Validator().ValidateSnapshot();
        Assert.False(snapshot.IsValid);
        Assert.True(snapshot.Contains(TopologyRuleCode.PatchPanelLoop));
    }

    // =====================================================================================================
    // Bloqueante 4: roseta única por puerto y un equipo final por roseta
    // =====================================================================================================

    [Fact]
    public void Rule4_OutletAlreadyWiredToAnotherPanelPort_IsRejected()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-001");
        t.Structured(t.PanelPort("PP-A", 1), outlet);

        var r = t.Validator().ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.StructuredCabling, TopologyNodeRef.Port(new PortId(t.PanelPort("PP-A", 2))), TopologyNodeRef.Outlet(new OutletId(outlet))));

        Assert.False(r.IsValid);
        Assert.True(r.Contains(TopologyRuleCode.OutletAlreadyWired));
    }

    [Fact]
    public void Rule4_OutletWithEndpoint_RejectsSecondEndpoint()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-001");
        var e1 = t.Endpoint("PC-1");
        var e2 = t.Endpoint("PC-2");
        t.Drop(outlet, e1);
        var validator = t.Validator();

        var connection = validator.ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.UserDrop, TopologyNodeRef.Outlet(new OutletId(outlet)), TopologyNodeRef.Endpoint(new EndpointId(e2))));
        Assert.False(connection.IsValid);
        Assert.True(connection.Contains(TopologyRuleCode.OutletEndpointOccupied));

        var endpoint = validator.ValidateEndpoint(new EndpointValidationRequest(new EndpointId(e2), "PC-2", OutletId: new OutletId(outlet)));
        Assert.False(endpoint.IsValid);
        Assert.True(endpoint.Contains(TopologyRuleCode.OutletEndpointOccupied));

        // El propio ocupante puede revalidarse sobre su roseta.
        Assert.True(validator.ValidateEndpoint(new EndpointValidationRequest(new EndpointId(e1), "PC-1", OutletId: new OutletId(outlet))).IsValid);
    }

    [Fact]
    public void Rule4_EndpointAlreadyOnAnotherOutlet_IsRejected()
    {
        var t = new Topology();
        var o1 = t.Outlet("R-001");
        var o2 = t.Outlet("R-002");
        var pc = t.Endpoint("PC-1");
        t.Drop(o1, pc);

        var r = t.Validator().ValidateConnection(new ConnectionValidationRequest(
            TopologyConnectionKind.UserDrop, TopologyNodeRef.Endpoint(new EndpointId(pc)), TopologyNodeRef.Outlet(new OutletId(o2))));
        Assert.True(r.Contains(TopologyRuleCode.EndpointAlreadyConnected));
    }

    // =====================================================================================================
    // Bloqueante 5: U del rack
    // =====================================================================================================

    [Theory]
    [InlineData(40, 1, TopologyRuleCode.RackUOverlap)]     // SW-01 está en U40
    [InlineData(39, 2, TopologyRuleCode.RackUOverlap)]     // U39–U40
    [InlineData(42, 2, TopologyRuleCode.RackUOutOfBounds)] // U42–U43 en un rack de 42U
    [InlineData(0, 1, TopologyRuleCode.RackUOutOfBounds)]
    [InlineData(10, 0, TopologyRuleCode.RackUOutOfBounds)]
    public void Rule5_InvalidPlacement_IsRejected(int startU, int heightU, string code)
    {
        var t = new Topology();
        var r = t.Validator().ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), startU, heightU, "SRV-NEW"));
        Assert.False(r.IsValid);
        Assert.True(r.Contains(code), string.Join("; ", r.Issues.Select(i => i.Code)));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(41, 2)]  // U41–U42: último hueco libre del rack
    [InlineData(20, 10)]
    public void Rule5_ValidPlacement_IsAccepted(int startU, int heightU)
    {
        var t = new Topology();
        var r = t.Validator().ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), startU, heightU, "SRV-NEW"));
        Assert.True(r.IsValid, string.Join("; ", r.Errors.Select(e => e.Message)));
    }

    [Fact]
    public void Rule5_ExcludeDeviceId_AllowsMovingOrEditingInPlace()
    {
        var t = new Topology();
        var self = new DeviceId(t.DeviceId("SW-01"));

        Assert.True(t.Validator().ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), 40, 1, "SW-01", ExcludeDeviceId: self)).IsValid);
        // Mover SW-01 una U hacia abajo (U39) solapa con PP-A? No: PP-A está en U38. Debe aceptarse.
        Assert.True(t.Validator().ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), 39, 1, "SW-01", ExcludeDeviceId: self)).IsValid);
        // Mover sobre PP-A (U38) sí solapa.
        Assert.True(t.Validator().ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), 38, 1, "SW-01", ExcludeDeviceId: self))
            .Contains(TopologyRuleCode.RackUOverlap));
        // Sin ExcludeDeviceId el mismo equipo choca consigo mismo y con su nombre.
        var asNew = t.Validator().ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), 40, 1, "SW-01"));
        Assert.True(asNew.Contains(TopologyRuleCode.RackUOverlap));
        Assert.True(asNew.Contains(TopologyRuleCode.DuplicateDeviceName));
    }

    [Fact]
    public void Rule5_SnapshotWithOverlapAndOutOfBounds_IsInvalid()
    {
        var t = new Topology();
        t.Device("SRV-X", DeviceKind.Server, 40, 1); // solapa con SW-01
        t.Device("SRV-Y", DeviceKind.Server, 42, 3); // se sale del rack
        var r = t.Validator().ValidateSnapshot();
        Assert.True(r.Contains(TopologyRuleCode.RackUOverlap));
        Assert.True(r.Contains(TopologyRuleCode.RackUOutOfBounds));
    }

    // =====================================================================================================
    // Aviso 6: PoE
    // =====================================================================================================

    [Fact]
    public void Rule6_PoeEndpointOnNonPoePort_IsWarningOnly()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-005");
        var cam = t.Endpoint("CAM-05", poeWatts: 12);
        t.Structured(t.PanelPort("PP-A", 5), outlet);
        t.Drop(outlet, cam);

        var r = t.Validator().ValidateConnection(PatchRequest(t.Sw2Port(1), t.PanelPort("PP-A", 5)));

        Assert.True(r.IsValid);
        var warning = Assert.Single(r.Warnings);
        Assert.Equal(TopologyRuleCode.PoeUnsupported, warning.Code);
        Assert.Equal(TopologyIssueSeverity.Warning, warning.Severity);
        Assert.Equal(cam, warning.PrimaryEntityId);
    }

    [Fact]
    public void Rule6_PoeEndpointOnPoePort_HasNoWarning()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-005");
        var cam = t.Endpoint("CAM-05", poeWatts: 12);
        t.Structured(t.PanelPort("PP-A", 5), outlet);
        t.Drop(outlet, cam);

        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(5), t.PanelPort("PP-A", 5)));
        Assert.True(r.IsValid);
        Assert.Empty(r.Issues);
    }

    [Fact]
    public void Rule6_PoeBudgetExceeded_IsWarningOnly()
    {
        var t = new Topology(poeBudget: 30);
        for (var n = 1; n <= 2; n++)
        {
            var outlet = t.Outlet($"R-00{n}");
            t.Structured(t.PanelPort("PP-A", n), outlet);
            t.Drop(outlet, t.Endpoint($"CAM-0{n}", poeWatts: 20));
        }
        t.Patch(t.SwPort(1), t.PanelPort("PP-A", 1));

        var r = t.Validator().ValidateConnection(PatchRequest(t.SwPort(2), t.PanelPort("PP-A", 2)));

        Assert.True(r.IsValid);
        var warning = Assert.Single(r.Warnings);
        Assert.Equal(TopologyRuleCode.PoeBudgetExceeded, warning.Code);
        Assert.Contains("40 W", warning.Message);
        Assert.Contains("30 W", warning.Message);
        Assert.Equal(t.DeviceId("SW-01"), warning.PrimaryEntityId);
    }

    [Fact]
    public void Rule6_EndpointRequiringPoeOnNonPoeChain_WarnsInEndpointValidation()
    {
        var t = new Topology();
        var outlet = t.Outlet("R-007");
        t.Patch(t.Sw2Port(7), t.PanelPort("PP-A", 7));
        t.Structured(t.PanelPort("PP-A", 7), outlet);

        var r = t.Validator().ValidateEndpoint(new EndpointValidationRequest(null, "AP-07", RequiresPoe: true, OutletId: new OutletId(outlet)));
        Assert.True(r.IsValid);
        Assert.Equal(TopologyRuleCode.PoeUnsupported, Assert.Single(r.Warnings).Code);
    }

    // =====================================================================================================
    // Aviso 7: IP / MAC duplicadas
    // =====================================================================================================

    [Theory]
    [InlineData("10.1.20.14", null, TopologyRuleCode.DuplicateIpAddress)]
    [InlineData("  10.1.20.14 ", null, TopologyRuleCode.DuplicateIpAddress)]
    [InlineData(null, "02:4E:4D:00:00:2A", TopologyRuleCode.DuplicateMacAddress)]
    [InlineData(null, "02-4e-4d-00-00-2a", TopologyRuleCode.DuplicateMacAddress)]
    [InlineData(null, "024E4D00002A", TopologyRuleCode.DuplicateMacAddress)]
    [InlineData(null, "024e.4d00.002a", TopologyRuleCode.DuplicateMacAddress)]
    public void Rule7_DuplicateAddresses_AreNormalizedWarnings(string? ip, string? mac, string code)
    {
        var t = new Topology();
        t.Endpoint("PC-EXISTENTE", ip: "10.1.20.14", mac: "02:4e:4d:00:00:2a");

        var r = t.Validator().ValidateEndpoint(new EndpointValidationRequest(null, "PC-NUEVO", ip, mac));

        Assert.True(r.IsValid);
        var warning = Assert.Single(r.Warnings);
        Assert.Equal(code, warning.Code);
        Assert.Contains("PC-EXISTENTE", warning.Message);
    }

    [Fact]
    public void Rule7_DistinctAddressesAndSelf_HaveNoWarnings()
    {
        var t = new Topology();
        var existing = t.Endpoint("PC-EXISTENTE", ip: "10.1.20.14", mac: "02:4E:4D:00:00:2A");
        var validator = t.Validator();

        Assert.Empty(validator.ValidateEndpoint(new EndpointValidationRequest(null, "PC-NUEVO", "10.1.20.15", "02:4E:4D:00:00:2B")).Issues);
        Assert.Empty(validator.ValidateEndpoint(new EndpointValidationRequest(new EndpointId(existing), "PC-EXISTENTE", "10.1.20.14", "02-4E-4D-00-00-2A")).Issues);
    }

    [Fact]
    public void Rule7_DuplicateIpInSnapshotAndDevicePlacement_AreWarnings()
    {
        var t = new Topology();
        t.Endpoint("PC-A", ip: "10.0.0.5", mac: "AA:BB:CC:DD:EE:01");
        t.Endpoint("PC-B", ip: "10.0.0.5", mac: "aa-bb-cc-dd-ee-01");
        var validator = t.Validator();

        var snapshot = validator.ValidateSnapshot();
        Assert.True(snapshot.IsValid);
        Assert.True(snapshot.Contains(TopologyRuleCode.DuplicateIpAddress));
        Assert.True(snapshot.Contains(TopologyRuleCode.DuplicateMacAddress));

        var placement = validator.ValidateDevicePlacement(new DevicePlacementValidationRequest(new RackId(t.RackId), 1, 1, "SRV-01", Ip: "10.0.0.5"));
        Assert.True(placement.IsValid);
        Assert.True(placement.Contains(TopologyRuleCode.DuplicateIpAddress));
    }

    [Theory]
    [InlineData("02-4e-4d-00-00-2a", "02:4E:4D:00:00:2A")]
    [InlineData("024E.4D00.002A", "02:4E:4D:00:00:2A")]
    [InlineData(" 02:4e:4d:00:00:2a ", "02:4E:4D:00:00:2A")]
    [InlineData("", null)]
    public void NormalizeMac_CanonicalForm(string input, string? expected) => Assert.Equal(expected, TopologyValidator.NormalizeMac(input));

    [Theory]
    [InlineData(" 10.1.20.14 ", "10.1.20.14")]
    [InlineData("FE80::1", "fe80::1")]
    [InlineData(null, null)]
    public void NormalizeIp_CanonicalForm(string? input, string? expected) => Assert.Equal(expected, TopologyValidator.NormalizeIp(input));

    // =====================================================================================================
    // Servicio real sobre la semilla SQLite
    // =====================================================================================================

    [Fact]
    public async Task SeedSnapshot_IsTopologicallyValid()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var r = await fx.Get<ITopologyValidationService>().ValidateSnapshotAsync();
        Assert.True(r.IsValid, string.Join("; ", r.Errors.Select(e => $"{e.Code}: {e.Message}")));
    }

    [Fact]
    public async Task SeedService_RulesApplyOverRealData()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var service = fx.Get<ITopologyValidationService>();

        // SW-Core-01 p14 ya tiene latiguillo hacia PP-01 p14.
        var occupied = await service.ValidateConnectionAsync(PatchRequest((await fx.PortAsync("SW-Core-01", 14)).Value, (await fx.PortAsync("PP-02", 5)).Value));
        Assert.True(occupied.Contains(TopologyRuleCode.PortSideAlreadyOccupied));

        // SW-Core-01 p49 (SFP+) → PP-02 p5 (RJ45).
        var medium = await service.ValidateConnectionAsync(PatchRequest((await fx.PortAsync("SW-Core-01", 52)).Value, (await fx.PortAsync("PP-02", 5)).Value));
        Assert.True(medium.Contains(TopologyRuleCode.IncompatiblePortTypes));

        // RACK-CPD-01: SW-Core-01 está en U38.
        var rack = await fx.RackAsync("RACK-CPD-01");
        Assert.True((await service.ValidateDevicePlacementAsync(new DevicePlacementValidationRequest(rack, 38, 1, "SRV-X"))).Contains(TopologyRuleCode.RackUOverlap));
        Assert.True((await service.ValidateDevicePlacementAsync(new DevicePlacementValidationRequest(rack, 1, 1, "SRV-X"))).IsValid);

        // IP duplicada con un equipo final de la semilla.
        var ip = await service.ValidateEndpointAsync(new EndpointValidationRequest(null, "PC-NUEVO", Ip: "10.1.20.14"));
        Assert.True(ip.IsValid);
        Assert.True(ip.Contains(TopologyRuleCode.DuplicateIpAddress));

        // R-114 ya tiene PC-REC-002.
        var outlet = await service.ValidateEndpointAsync(new EndpointValidationRequest(null, "PC-NUEVO", OutletId: await fx.OutletAsync("R-114")));
        Assert.True(outlet.Contains(TopologyRuleCode.OutletEndpointOccupied));
    }

    private static ConnectionValidationRequest PatchRequest(Guid a, Guid b)
        => new(TopologyConnectionKind.PatchCable, TopologyNodeRef.Port(new PortId(a)), TopologyNodeRef.Port(new PortId(b)));

    /// <summary>Topología de prueba: rack 42U con SW-01 (PoE, U40), SW-02 (sin PoE, U39... ver ctor) y PP-A/B/C.</summary>
    private sealed class Topology
    {
        private readonly List<TopologyRack> _racks = new();
        private readonly List<TopologyDevice> _devices = new();
        private readonly List<TopologyPort> _ports = new();
        private readonly List<TopologyOutlet> _outlets = new();
        private readonly List<TopologyEndpoint> _endpoints = new();
        private readonly List<TopologyConnection> _connections = new();
        private readonly Dictionary<(string Device, int Number), Guid> _portIds = new();
        private readonly Dictionary<string, Guid> _deviceIds = new();

        public Topology(int? poeBudget = 370)
        {
            RackId = Guid.NewGuid();
            _racks.Add(new TopologyRack(RackId, "RACK-T", 42));
            Device("SW-01", DeviceKind.Switch, 40, 1, poeBudget, rj45: 24, sfp: 2, poe: true);
            Device("PP-A", DeviceKind.PatchPanel, 38, 1, rj45: 24);
            Device("PP-B", DeviceKind.PatchPanel, 37, 1, rj45: 24);
            Device("PP-C", DeviceKind.PatchPanel, 36, 1, rj45: 24);
            Device("SW-02", DeviceKind.Switch, 34, 1, rj45: 24, sfp: 2, poe: false);
        }

        public Guid RackId { get; }

        public Guid DeviceId(string name) => _deviceIds[name];

        public Guid SwPort(int n) => _portIds[("SW-01", n)];

        public Guid Sw2Port(int n) => _portIds[("SW-02", n)];

        public Guid PanelPort(string panel, int n) => _portIds[(panel, n)];

        public void Device(string name, DeviceKind kind, int startU, int heightU, int? poeBudget = null, int rj45 = 0, int sfp = 0, bool poe = false)
        {
            var id = Guid.NewGuid();
            _deviceIds[name] = id;
            _devices.Add(new TopologyDevice(id, RackId, name, kind, startU, heightU, poeBudget));
            for (var n = 1; n <= rj45 + sfp; n++)
            {
                var portId = Guid.NewGuid();
                _portIds[(name, n)] = portId;
                _ports.Add(new TopologyPort(portId, id, RackFace.Front, n, n > rj45 ? PortMedium.SfpPlus : PortMedium.Rj45, poe && n <= rj45));
            }
        }

        public Guid Outlet(string code)
        {
            var id = Guid.NewGuid();
            _outlets.Add(new TopologyOutlet(id, code));
            return id;
        }

        public Guid Endpoint(string name, string? ip = null, string? mac = null, double? poeWatts = null)
        {
            var id = Guid.NewGuid();
            _endpoints.Add(new TopologyEndpoint(id, name, ip, mac, poeWatts, poeWatts > 0));
            return id;
        }

        public Guid Patch(Guid a, Guid b) => Connection(TopologyConnectionKind.PatchCable, a, b);

        public Guid Connection(TopologyConnectionKind kind, Guid fromPort, Guid toPort, RackFace? fromFace = null, RackFace? toFace = null)
        {
            var id = Guid.NewGuid();
            _connections.Add(new TopologyConnection(id, kind, FromPortId: fromPort, ToPortId: toPort, FromFace: fromFace, ToFace: toFace));
            return id;
        }

        public Guid Structured(Guid panelPort, Guid outlet)
        {
            var id = Guid.NewGuid();
            _connections.Add(new TopologyConnection(id, TopologyConnectionKind.StructuredCabling, FromPortId: panelPort, ToOutletId: outlet));
            return id;
        }

        public Guid Drop(Guid outlet, Guid endpoint)
        {
            var id = Guid.NewGuid();
            _connections.Add(new TopologyConnection(id, TopologyConnectionKind.UserDrop, FromOutletId: outlet, ToEndpointId: endpoint));
            return id;
        }

        public TopologyValidator Validator() => new(new TopologyValidationSnapshot(
            _racks.ToArray(), _devices.ToArray(), _ports.ToArray(), _outlets.ToArray(), _endpoints.ToArray(), _connections.ToArray()));
    }
}
