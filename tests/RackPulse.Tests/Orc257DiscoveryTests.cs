using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Discovery;
using RackPulse.Core.Validation;
using RackPulse.Data.Discovery;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Tests;

/// <summary>ORC-257: descubrimiento ARP/ping con propuestas revisables. Sin red real: toda sonda es falsa.</summary>
public sealed class Orc257DiscoveryTests
{
    private const string Vmware1 = "00:50:56:AA:BB:01";
    private const string Vmware2 = "00:50:56:AA:BB:02";

    // ------------------------------------------------------------------ CidrExpander

    [Theory]
    [InlineData("192.168.1.0/24", 254)]
    [InlineData("192.168.1.0/30", 2)]
    [InlineData("192.168.1.4/31", 2)]
    [InlineData("192.168.1.9/32", 1)]
    [InlineData("10.0.0.0/22", 1022)]
    public void Cidr_Expands_WithoutNetworkAndBroadcast(string cidr, int expected)
    {
        Assert.True(CidrExpander.TryExpand(cidr, DiscoveryLimits.MaxHostsPerScan, out var hosts, out var error), error);
        Assert.Equal(expected, hosts.Count);
        if (expected > 2)
        {
            Assert.DoesNotContain(hosts, h => h.ToString().EndsWith(".0", StringComparison.Ordinal) && cidr.EndsWith("/24", StringComparison.Ordinal));
            Assert.DoesNotContain(hosts, h => h.ToString() == "192.168.1.255");
        }
    }

    [Theory]
    [InlineData("10.0.0.0/21")]
    [InlineData("10.0.0.0/16")]
    [InlineData("10.0.0.0/8")]
    [InlineData("fe80::/64")]
    [InlineData("texto")]
    [InlineData("10.0.0.0")]
    [InlineData("10.0.0.0/33")]
    [InlineData("")]
    public void Cidr_Rejects_TooBigOrInvalid_WithClearError(string cidr)
    {
        Assert.False(CidrExpander.TryExpand(cidr, DiscoveryLimits.MaxHostsPerScan, out var hosts, out var error));
        Assert.Empty(hosts);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Cidr_Contains_ChecksMembership()
    {
        Assert.True(CidrExpander.Contains("10.1.20.0/24", "10.1.20.77"));
        Assert.False(CidrExpander.Contains("10.1.20.0/24", "10.1.21.77"));
        Assert.False(CidrExpander.Contains("10.1.20.0/24", "::1"));
        Assert.False(CidrExpander.Contains("basura", "10.1.20.77"));
    }

    // ------------------------------------------------------------------ OUI

    [Fact]
    public void Oui_KnownUnknownSeparatorsAndLocallyAdministered()
    {
        var oui = new StaticOuiLookupService();
        Assert.True(StaticOuiLookupService.KnownPrefixCount >= 200);
        Assert.Equal("VMware", oui.Lookup("00:50:56:12:34:56").Vendor);
        Assert.Equal("VMware", oui.Lookup("00-50-56-12-34-56").Vendor);
        Assert.Equal("VMware", oui.Lookup("005056123456").Vendor);
        Assert.Equal("VMware", oui.Lookup("00.50.56.12.34.56").Vendor);
        Assert.Equal("Raspberry Pi", oui.Lookup("b8:27:eb:00:00:01").Vendor);
        Assert.Null(oui.Lookup("FC:FF:FF:00:00:01").Vendor);
        Assert.Null(oui.Lookup("zz").Vendor);
        Assert.Null(oui.Lookup(null).Vendor);
        var local = oui.Lookup("02:50:56:12:34:56");
        Assert.True(local.IsLocallyAdministered);
        Assert.Null(local.Vendor);
        Assert.False(oui.Lookup("00:50:56:12:34:56").IsLocallyAdministered);
    }

    // ------------------------------------------------------------------ Planner (7 reglas)

    private static IReadOnlyList<PlannedProposal> Plan(IEnumerable<HostProbeResult> results, params KnownEndpoint[] known)
    {
        var all = known.Select(k => new TopologyEndpoint(k.Id, k.Name, k.Ip, k.Mac)).ToList();
        var validator = new TopologyValidator(TopologyValidationSnapshot.Empty with { Endpoints = all });
        return DiscoveryProposalPlanner.Plan(results, Guid.NewGuid(), known, validator, new StaticOuiLookupService());
    }

    private static HostProbeResult Host(string ip, string? mac, bool responded = true)
        => new(IPAddress.Parse(ip), responded, mac);

    [Fact]
    public void Planner_Rule1_And2_NormalizesAndSkipsWhenIpAndMacMatch()
    {
        var known = new KnownEndpoint(Guid.NewGuid(), "PC", "10.0.0.5", "00:50:56:aa:bb:01");
        Assert.Empty(Plan(new[] { Host("10.0.0.5", "00-50-56-AA-BB-01") }, known));
    }

    [Fact]
    public void Planner_Rule3_MacKnown_IpDifferentOrEmpty_ProposesUpdate()
    {
        var withIp = new KnownEndpoint(Guid.NewGuid(), "A", "10.0.0.5", Vmware1);
        var p = Assert.Single(Plan(new[] { Host("10.0.0.9", Vmware1) }, withIp));
        Assert.Equal(DiscoveryProposalKind.EndpointAddressUpdate, p.Kind);
        Assert.Equal(withIp.Id, p.TargetEndpointId);

        var noIp = new KnownEndpoint(Guid.NewGuid(), "B", null, Vmware2);
        var q = Assert.Single(Plan(new[] { Host("10.0.0.10", Vmware2) }, noIp));
        Assert.Equal(DiscoveryProposalKind.EndpointAddressUpdate, q.Kind);
        Assert.Equal(noIp.Id, q.TargetEndpointId);
    }

    [Fact]
    public void Planner_Rule4_IpKnown_MacEmpty_ProposesUpdate_MacDifferent_IsConflict()
    {
        var noMac = new KnownEndpoint(Guid.NewGuid(), "A", "10.0.0.5", null);
        Assert.Equal(DiscoveryProposalKind.EndpointAddressUpdate, Assert.Single(Plan(new[] { Host("10.0.0.5", Vmware1) }, noMac)).Kind);

        var other = new KnownEndpoint(Guid.NewGuid(), "B", "10.0.0.6", Vmware2);
        var c = Assert.Single(Plan(new[] { Host("10.0.0.6", Vmware1) }, other));
        Assert.Equal(DiscoveryProposalKind.AddressConflict, c.Kind);
        Assert.Equal(other.Id, c.TargetEndpointId);
    }

    [Fact]
    public void Planner_Rule5_UnknownHost_IsNewEndpoint_WithSuggestedName_OrConflictIfValidatorFails()
    {
        var p = Assert.Single(Plan(new[] { Host("10.0.0.77", Vmware1) }));
        Assert.Equal(DiscoveryProposalKind.NewEndpoint, p.Kind);
        Assert.Equal("VMware", p.Vendor);
        Assert.Contains("VMware-77", p.PayloadJson);

        var generic = Assert.Single(Plan(new[] { Host("10.0.0.78", "FC:FF:FF:00:00:01") }));
        Assert.Contains("Host-78", generic.PayloadJson);

        // Nombre sugerido ya usado por otro endpoint: el validador lo marca como error de nombre, no de dirección → sigue siendo alta.
        var taken = new KnownEndpoint(Guid.NewGuid(), "VMware-77", "10.0.0.1", "00:11:22:33:44:55");
        Assert.Equal(DiscoveryProposalKind.NewEndpoint, Assert.Single(Plan(new[] { Host("10.0.0.77", Vmware1) }, taken)).Kind);
    }

    [Fact]
    public void Planner_Rule6_HostWithoutMac_UsesIpFingerprint()
    {
        var p = Assert.Single(Plan(new[] { Host("10.0.0.80", null) }));
        Assert.Equal(DiscoveryProposalKind.NewEndpoint, p.Kind);
        Assert.Null(p.Mac);
        Assert.Contains("ip:10.0.0.80", p.Fingerprint);

        // Documentado por IP y sin MAC observada: nada que proponer.
        var known = new KnownEndpoint(Guid.NewGuid(), "X", "10.0.0.80", null);
        Assert.Empty(Plan(new[] { Host("10.0.0.80", null) }, known));
    }

    [Fact]
    public void Planner_Rule7_NonResponders_GenerateNothing()
    {
        var known = new KnownEndpoint(Guid.NewGuid(), "Apagado", "10.0.0.5", Vmware1);
        Assert.Empty(Plan(new[] { Host("10.0.0.5", null, responded: false), Host("10.0.0.6", null, responded: false) }, known));
    }

    // ------------------------------------------------------------------ Servicio

    private sealed class FakeArpPingProbe : IArpPingProbe
    {
        private readonly Dictionary<string, string?> _alive;
        public FakeArpPingProbe(params (string Ip, string? Mac)[] alive) => _alive = alive.ToDictionary(a => a.Ip, a => a.Mac);
        public int Calls;
        public bool Block;
        public Task<HostProbeResult> ProbeAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct) => Run(ip, ct);

        private async Task<HostProbeResult> Run(IPAddress ip, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (Block) await Task.Delay(Timeout.Infinite, ct);
            return _alive.TryGetValue(ip.ToString(), out var mac) ? new HostProbeResult(ip, true, mac) : new HostProbeResult(ip, false, null);
        }

        public void Set(string ip, string? mac) => _alive[ip] = mac;
    }

    private static SqliteNetworkDiscoveryService Service(SqliteTestFixture fx, IArpPingProbe probe)
        => new(fx.Get<Microsoft.EntityFrameworkCore.IDbContextFactory<RackPulseDbContext>>(), fx.Get<IInfrastructureCommandService>(), probe,
            new StaticOuiLookupService(), fx.Get<IPermissionService>(), fx.Get<ICurrentUserService>(), fx.Get<IActiveOrganizationContext>());

    private static async Task<NetworkId> NetworkAsync(SqliteTestFixture fx, string name = "IoT VLAN")
    {
        await using var db = fx.CreateDbContext();
        return new NetworkId(await db.Networks.AsNoTracking().Where(n => n.Name == name).Select(n => n.Id).SingleAsync());
    }

    private static async Task<DiscoveryScanRunDto> ScanAsync(SqliteNetworkDiscoveryService svc, NetworkId net)
    {
        var tcs = new TaskCompletionSource<DiscoveryScanRunDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, DiscoveryScanRunDto r) => tcs.TrySetResult(r);
        svc.RunCompleted += Handler;
        try
        {
            var start = await svc.StartArpScanAsync(net);
            Assert.True(start.Succeeded, start.ToString());
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally { svc.RunCompleted -= Handler; }
    }

    [Fact]
    public async Task Run_Completes_CreatesProposals_AndLogsOneActivityPerRunStartAndEnd()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var probe = new FakeArpPingProbe(("10.2.0.201", Vmware1), ("10.2.0.202", null));
        await using var svc = Service(fx, probe);
        var net = await NetworkAsync(fx);

        var run = await ScanAsync(svc, net);

        Assert.Equal(DiscoveryRunStatus.Completed, run.Status);
        Assert.Equal(254, run.HostsPlanned);
        Assert.Equal(2, run.HostsResponded);
        Assert.Equal(2, run.NewProposals);
        Assert.False(svc.IsRunning);
        Assert.Equal(254, probe.Calls);
        var pending = await svc.GetProposalsAsync();
        Assert.Equal(2, pending.Count);
        Assert.Equal(2, await svc.CountPendingAsync());
        Assert.All(pending, p => Assert.Equal(DiscoveryProposalKind.NewEndpoint, p.Kind));

        await using var db = fx.CreateDbContext();
        var entries = await db.ActivityEntries.AsNoTracking().Where(a => a.Category == ActivityCategory.Network && a.Message.StartsWith("Descubrimiento")).ToListAsync();
        Assert.Equal(2, entries.Count); // inicio + fin, nunca por host
    }

    [Fact]
    public async Task Rescan_DoesNotDuplicate_AndRefreshesLastSeen()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.201", Vmware1)));
        var net = await NetworkAsync(fx);

        await ScanAsync(svc, net);
        var first = Assert.Single(await svc.GetProposalsAsync());
        await Task.Delay(20);
        var second = await ScanAsync(svc, net);

        Assert.Equal(0, second.NewProposals);
        var again = Assert.Single(await svc.GetProposalsAsync(null));
        Assert.Equal(first.Id, again.Id);
        Assert.True(again.LastSeenAt > first.LastSeenAt);
        Assert.Equal(first.FirstSeenAt, again.FirstSeenAt);
    }

    [Fact]
    public async Task Ignored_And_Rejected_DoNotReappear()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.201", Vmware1), ("10.2.0.202", Vmware2)));
        var net = await NetworkAsync(fx);
        await ScanAsync(svc, net);
        var list = await svc.GetProposalsAsync();
        Assert.True((await svc.IgnoreAsync(list[0].Id)).Succeeded);
        Assert.True((await svc.RejectAsync(list[1].Id)).Succeeded);

        await ScanAsync(svc, net);

        Assert.Empty(await svc.GetProposalsAsync());
        Assert.Equal(2, (await svc.GetProposalsAsync(null)).Count);
        Assert.Single(await svc.GetProposalsAsync(DiscoveryProposalStatus.Ignored));
        Assert.Single(await svc.GetProposalsAsync(DiscoveryProposalStatus.Rejected));
    }

    [Fact]
    public async Task Cancel_LeavesRunCancelled_WithoutProposals_AndSecondStartIsRejectedWhileRunning()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var probe = new FakeArpPingProbe(("10.2.0.201", Vmware1)) { Block = true };
        await using var svc = Service(fx, probe);
        var net = await NetworkAsync(fx);

        var tcs = new TaskCompletionSource<DiscoveryScanRunDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.RunCompleted += (_, r) => tcs.TrySetResult(r);
        var start = await svc.StartArpScanAsync(net);
        Assert.True(start.Succeeded, start.ToString());
        Assert.True(svc.IsRunning);

        var second = await svc.StartArpScanAsync(net);
        Assert.True(second.Failed);
        Assert.Equal(CommandErrorCode.Conflict, second.ErrorCode);

        await svc.CancelAsync(start.Value!.Id);
        var done = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(DiscoveryRunStatus.Cancelled, done.Status);
        Assert.False(svc.IsRunning);
        Assert.Empty(await svc.GetProposalsAsync(null));
        await using var db = fx.CreateDbContext();
        Assert.Equal(DiscoveryRunStatus.Cancelled, (await db.DiscoveryScanRuns.AsNoTracking().SingleAsync()).Status);

        // Tras cancelar se puede volver a lanzar.
        probe.Block = false;
        Assert.Equal(DiscoveryRunStatus.Completed, (await ScanAsync(svc, net)).Status);
    }

    [Fact]
    public async Task Viewer_IsDenied_AndNothingIsQueuedOrWritten()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var probe = new FakeArpPingProbe(("10.2.0.201", Vmware1));
        await using var svc = Service(fx, probe);
        var net = await NetworkAsync(fx);
        await ScanAsync(svc, net);
        var proposal = Assert.Single(await svc.GetProposalsAsync());
        probe.Calls = 0;
        await fx.SwitchToAsync("Sara Benítez"); // Viewer

        P1TestHelpers.AssertDenied(await svc.StartArpScanAsync(net));
        P1TestHelpers.AssertDenied(await svc.AcceptAsync(proposal.Id, new DiscoveryAcceptOptions()));
        P1TestHelpers.AssertDenied(await svc.RejectAsync(proposal.Id));
        P1TestHelpers.AssertDenied(await svc.IgnoreAsync(proposal.Id));

        Assert.Equal(0, probe.Calls);
        Assert.False(svc.IsRunning);
        await using var db = fx.CreateDbContext();
        Assert.Equal(1, await db.DiscoveryScanRuns.CountAsync());
        Assert.Equal(DiscoveryProposalStatus.Pending, (await db.DiscoveryProposals.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Accept_NewEndpoint_CreatesEndpointWithIpMacVendor_AndLogsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.201", Vmware1)));
        await ScanAsync(svc, await NetworkAsync(fx));
        var p = Assert.Single(await svc.GetProposalsAsync());
        Assert.Equal("VMware-201", p.SuggestedName);

        var r = await svc.AcceptAsync(p.Id, new DiscoveryAcceptOptions(Name: "Servidor demo", Kind: EndpointKind.Other));

        Assert.True(r.Succeeded, r.ToString());
        await using var db = fx.CreateDbContext();
        var ep = await db.Endpoints.AsNoTracking().SingleAsync(e => e.Name == "Servidor demo");
        Assert.Equal("10.2.0.201", ep.Ip);
        Assert.Equal(Vmware1, ep.Mac);
        Assert.Equal("VMware", ep.Vendor);
        Assert.Equal(DiscoveryProposalStatus.Accepted, (await db.DiscoveryProposals.AsNoTracking().SingleAsync()).Status);
        Assert.Contains(await db.ActivityEntries.AsNoTracking().Select(a => a.Message).ToListAsync(), m => m.StartsWith("Propuesta aceptada", StringComparison.Ordinal));
        Assert.Empty(await svc.GetProposalsAsync());
    }

    [Fact]
    public async Task Accept_Update_OnlyTouchesConfirmedFields()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        var created = await commands.CreateEndpointAsync(new EndpointDraft("EP-UPD", EndpointKind.Printer, "10.2.0.210", Vmware1, "Recepción", Status: "Online", Vendor: "Antiguo"));
        Assert.True(created.Succeeded, created.ToString());
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.211", Vmware1)));
        await ScanAsync(svc, await NetworkAsync(fx));
        var p = Assert.Single(await svc.GetProposalsAsync());
        Assert.Equal(DiscoveryProposalKind.EndpointAddressUpdate, p.Kind);

        Assert.True((await svc.AcceptAsync(p.Id, new DiscoveryAcceptOptions())).Failed); // sin campos confirmados no se escribe nada
        var r = await svc.AcceptAsync(p.Id, new DiscoveryAcceptOptions(Fields: new[] { DiscoveryField.Ip }));

        Assert.True(r.Succeeded, r.ToString());
        await using var db = fx.CreateDbContext();
        var ep = await db.Endpoints.AsNoTracking().SingleAsync(e => e.Name == "EP-UPD");
        Assert.Equal("10.2.0.211", ep.Ip);
        Assert.Equal(Vmware1, ep.Mac);
        Assert.Equal("Recepción", ep.AssignedTo);
        Assert.Equal("Online", ep.Status);
        Assert.Equal(EndpointKind.Printer, ep.Kind);
        Assert.Equal("Antiguo", ep.Vendor); // el fabricante no estaba confirmado
    }

    [Fact]
    public async Task Accept_Update_FillsMacAndVendor_WhenConfirmed()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        Assert.True((await commands.CreateEndpointAsync(new EndpointDraft("EP-NOMAC", EndpointKind.Other, "10.2.0.212"))).Succeeded);
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.212", Vmware2)));
        await ScanAsync(svc, await NetworkAsync(fx));
        var p = Assert.Single(await svc.GetProposalsAsync());

        Assert.True((await svc.AcceptAsync(p.Id, new DiscoveryAcceptOptions(Fields: new[] { DiscoveryField.Mac, DiscoveryField.Vendor }))).Succeeded);

        await using var db = fx.CreateDbContext();
        var ep = await db.Endpoints.AsNoTracking().SingleAsync(e => e.Name == "EP-NOMAC");
        Assert.Equal(Vmware2, ep.Mac);
        Assert.Equal("VMware", ep.Vendor);
        Assert.Equal("10.2.0.212", ep.Ip);
    }

    [Fact]
    public async Task Accept_Update_WhenEndpointChanged_ReturnsConflict_AndSupersedes()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        var created = await commands.CreateEndpointAsync(new EndpointDraft("EP-CHG", EndpointKind.Other, "10.2.0.220"));
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.220", Vmware1)));
        await ScanAsync(svc, await NetworkAsync(fx));
        var p = Assert.Single(await svc.GetProposalsAsync());

        Assert.True((await commands.UpdateEndpointAsync(created.Value!.Id, new EndpointDraft("EP-CHG", EndpointKind.Other, "10.2.0.221"))).Succeeded);
        var r = await svc.AcceptAsync(p.Id, new DiscoveryAcceptOptions(Fields: new[] { DiscoveryField.Mac }));

        Assert.True(r.Failed);
        Assert.Equal(CommandErrorCode.Conflict, r.ErrorCode);
        await using var db = fx.CreateDbContext();
        var ep = await db.Endpoints.AsNoTracking().SingleAsync(e => e.Name == "EP-CHG");
        Assert.Equal("10.2.0.221", ep.Ip);
        Assert.Null(ep.Mac);
        Assert.Equal(DiscoveryProposalStatus.Superseded, (await db.DiscoveryProposals.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Conflict_ProposalCannotBeAccepted_AndAcceptManyOnlyTakesNewEndpoints()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        Assert.True((await commands.CreateEndpointAsync(new EndpointDraft("EP-CNF", EndpointKind.Other, "10.2.0.230", Vmware2))).Succeeded);
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.230", Vmware1), ("10.2.0.231", Vmware1.Replace("01", "03"))));
        await ScanAsync(svc, await NetworkAsync(fx));
        var all = await svc.GetProposalsAsync();
        var conflict = Assert.Single(all, p => p.Kind == DiscoveryProposalKind.AddressConflict);
        var fresh = Assert.Single(all, p => p.Kind == DiscoveryProposalKind.NewEndpoint);

        Assert.True((await svc.AcceptAsync(conflict.Id, new DiscoveryAcceptOptions())).Failed);
        var batch = await svc.AcceptManyAsync(new[] { conflict.Id, fresh.Id });

        Assert.True(batch.Succeeded);
        Assert.Equal(1, batch.Value!.Accepted);
        Assert.Equal(1, batch.Value.Failed);
        Assert.Single(await svc.GetProposalsAsync(), p => p.Id == conflict.Id);
    }

    [Fact]
    public async Task Pending_BecomesSuperseded_WhenHostIsNowDocumented()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.240", Vmware1)));
        var net = await NetworkAsync(fx);
        await ScanAsync(svc, net);
        Assert.Single(await svc.GetProposalsAsync());

        Assert.True((await commands.CreateEndpointAsync(new EndpointDraft("EP-MANUAL", EndpointKind.Other, "10.2.0.240", Vmware1))).Succeeded);
        await ScanAsync(svc, net);

        Assert.Empty(await svc.GetProposalsAsync());
        Assert.Single(await svc.GetProposalsAsync(DiscoveryProposalStatus.Superseded));
    }

    [Fact]
    public async Task Proposals_AreIsolatedBetweenOrganizations()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeArpPingProbe(("10.2.0.201", Vmware1)));
        await ScanAsync(svc, await NetworkAsync(fx));
        Assert.Equal(1, await svc.CountPendingAsync());

        var beta = await fx.Get<IOrganizationService>().CreateOrganizationAsync(new CreateOrganizationRequest("Beta Discovery"));
        Assert.True(beta.Succeeded, beta.ToString());
        Assert.True((await fx.Get<IActiveOrganizationContext>().SwitchAsync(beta.Value!.Id)).Succeeded);

        Assert.Equal(0, await svc.CountPendingAsync());
        Assert.Empty(await svc.GetProposalsAsync(null));
    }

    // ------------------------------------------------------------------ Migración

    [Fact]
    public async Task Migration_UpgradeFromFloorSettings_KeepsData_AndSetNullOnEndpointDelete()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"orc257-discovery-{Guid.NewGuid():N}.db");
        const string previous = "20261202223644_FloorSettings";
        const string site = "11111111-1111-1111-1111-111111111111";
        const string endpoint = "33333333-3333-3333-3333-333333333333";
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                Assert.EndsWith("_Orc257NetworkDiscovery", pending[0]);
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $"INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{site}', 'Sede', 'Calle 1', 'Madrid', 'Operativo', 40.4, -3.7, 'nota', 0);"
                    + $"INSERT INTO Endpoints (Id, Name, Kind, Ip, Mac) VALUES ('{endpoint}', 'EP-OLD', 'Other', '10.9.9.9', 'AA:BB:CC:DD:EE:FF');";
                await cmd.ExecuteNonQueryAsync();
            }

            Guid orgId;
            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                Assert.Equal("Sede", (await db.Sites.IgnoreQueryFilters().AsNoTracking().SingleAsync()).Name);
                var ep = await db.Endpoints.AsNoTracking().SingleAsync();
                Assert.Equal("EP-OLD", ep.Name);
                Assert.Null(ep.Vendor);
                orgId = await db.Organizations.Select(o => o.Id).FirstAsync();

                var runId = Guid.NewGuid();
                db.DiscoveryScanRuns.Add(new DiscoveryScanRunEntity { Id = runId, OrganizationId = orgId, Target = "10.9.9.0/24", StartedAt = DateTimeOffset.UtcNow, StartedBy = "t" });
                db.DiscoveryProposals.Add(new DiscoveryProposalEntity
                {
                    Id = Guid.NewGuid(), ScanRunId = runId, OrganizationId = orgId, Fingerprint = "fp", TargetEndpointId = ep.Id,
                    FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();
                db.DiscoveryProposals.Add(new DiscoveryProposalEntity
                {
                    Id = Guid.NewGuid(), ScanRunId = runId, OrganizationId = orgId, Fingerprint = "fp",
                    FirstSeenAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow,
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync()); // índice único filtrado (Pending)
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Endpoints.ExecuteDeleteAsync();
                Assert.Null((await db.DiscoveryProposals.AsNoTracking().SingleAsync()).TargetEndpointId);
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "PRAGMA integrity_check;";
                Assert.Equal("ok", (string?)await cmd.ExecuteScalarAsync());
                cmd.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await cmd.ExecuteReaderAsync();
                Assert.False(await reader.ReadAsync());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in Directory.GetFiles(dir, Path.GetFileName(path) + "*")) File.Delete(f);
        }
    }
}
