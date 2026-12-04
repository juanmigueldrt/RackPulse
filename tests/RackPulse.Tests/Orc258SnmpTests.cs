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
using RackPulse.Core.Snmp;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Snmp;

namespace RackPulse.Tests;

/// <summary>ORC-258: cliente SNMP puro (BER), walker, importación en segundo plano, seguridad y migración. Cero red real.</summary>
public sealed class Orc258SnmpTests
{
    private const string Secret = "s3cr3t-COMMUNITY-xyz";
    private static byte[] Hex(string h) => Convert.FromHexString(h.Replace(" ", string.Empty));

    // ------------------------------------------------------------------ BER

    [Fact]
    public void Ber_GetRequestV2c_MatchesFixedVector()
    {
        var msg = SnmpMessage.Request(SnmpVersion.V2c, "public"u8.ToArray(), SnmpPduType.Get, 1, new[] { SnmpOids.SysName });
        Assert.Equal(Hex("30 26 02 01 01 04 06 70 75 62 6c 69 63 a0 19 02 01 01 02 01 00 02 01 00 30 0e 30 0c 06 08 2b 06 01 02 01 01 05 00 05 00"), msg.Encode());
    }

    [Fact]
    public void Ber_ResponseWithOctetString_Decodes()
    {
        var bytes = Hex("30 29 02 01 01 04 06 70 75 62 6c 69 63 a2 1c 02 01 01 02 01 00 02 01 00 30 11 30 0f 06 08 2b 06 01 02 01 01 05 00 04 03 73 77 31");
        var m = SnmpMessage.Decode(bytes);
        Assert.Equal(SnmpVersion.V2c, m.Version);
        Assert.Equal(SnmpPduType.Response, m.PduType);
        Assert.Equal(1, m.RequestId);
        var vb = Assert.Single(m.Varbinds);
        Assert.Equal(SnmpOids.SysName, vb.Oid);
        Assert.Equal("sw1", vb.Value.AsText());
        Assert.Equal(bytes, m.Encode());
    }

    [Theory]
    [InlineData(0, "02 01 00")]
    [InlineData(127, "02 01 7f")]
    [InlineData(128, "02 02 00 80")]
    [InlineData(256, "02 02 01 00")]
    [InlineData(-1, "02 01 ff")]
    [InlineData(-128, "02 01 80")]
    [InlineData(-129, "02 02 ff 7f")]
    public void Ber_Integers_IncludingNegative_RoundTrip(long value, string hex)
    {
        var w = new BerWriter();
        w.WriteInteger(value);
        Assert.Equal(Hex(hex), w.ToArray());
        Assert.Equal(value, new BerReader(w.ToArray()).ReadInteger());
    }

    [Fact]
    public void Ber_Counter32_Gauge32_TimeTicks_AndExceptions_RoundTrip()
    {
        var vbs = new[]
        {
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.2.2.1.10.1"), new SnmpValue(SnmpValueKind.Counter32, 4294967295)),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.2.2.1.5.1"), new SnmpValue(SnmpValueKind.Gauge32, 1_000_000_000)),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.1.3.0"), new SnmpValue(SnmpValueKind.TimeTicks, 100)),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.1.9.0"), new SnmpValue(SnmpValueKind.NoSuchObject)),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.1.9.1"), new SnmpValue(SnmpValueKind.NoSuchInstance)),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.99.0"), new SnmpValue(SnmpValueKind.EndOfMibView)),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.1.2.0"), new SnmpValue(SnmpValueKind.ObjectId, Oid: SnmpOid.Parse("1.3.6.1.4.1.9.1.1208"))),
            new SnmpVarbind(SnmpOid.Parse("1.3.6.1.2.1.1.1.1"), new SnmpValue(SnmpValueKind.Integer, -5)),
        };
        var encoded = new SnmpMessage { Version = SnmpVersion.V1, Community = "c"u8.ToArray(), PduType = SnmpPduType.Response, RequestId = 77, Varbinds = vbs }.Encode();
        var back = SnmpMessage.Decode(encoded);
        Assert.Equal(SnmpVersion.V1, back.Version);
        Assert.Equal(77, back.RequestId);
        Assert.Equal(4294967295, back.Varbinds[0].Value.Number);
        Assert.Equal(SnmpValueKind.Gauge32, back.Varbinds[1].Value.Kind);
        Assert.Equal(100, back.Varbinds[2].Value.Number);
        Assert.Equal(SnmpValueKind.NoSuchObject, back.Varbinds[3].Value.Kind);
        Assert.Equal(SnmpValueKind.NoSuchInstance, back.Varbinds[4].Value.Kind);
        Assert.Equal(SnmpValueKind.EndOfMibView, back.Varbinds[5].Value.Kind);
        Assert.True(back.Varbinds[5].Value.IsException);
        Assert.Equal("1.3.6.1.4.1.9.1.1208", back.Varbinds[6].Value.Oid!.ToString());
        Assert.Equal(-5, back.Varbinds[7].Value.Number);
        Assert.Equal(encoded, back.Encode());
    }

    [Theory]
    [InlineData(200, "04 81 c8")]
    [InlineData(300, "04 82 01 2c")]
    public void Ber_LongForms_0x81_And_0x82(int length, string header)
    {
        var w = new BerWriter();
        w.WriteOctetString(new byte[length]);
        var bytes = w.ToArray();
        Assert.Equal(Hex(header), bytes[..Hex(header).Length]);
        Assert.Equal(length, new BerReader(bytes).ReadOctetString().Length);
    }

    [Fact]
    public void Ber_Oid_WithLldpRootAndLargeArcs_RoundTrips()
    {
        var oid = SnmpOid.Parse("1.0.8802.1.1.2.1.4.1.1.9.0.5.1");
        var w = new BerWriter();
        w.WriteOid(oid);
        Assert.Equal(oid, new BerReader(w.ToArray()).ReadOid());
        Assert.True(SnmpOid.Parse("1.3.6.1.2.1.2.2.1.2.10").StartsWith(SnmpOids.IfDescr));
        Assert.False(SnmpOids.IfDescr.StartsWith(SnmpOid.Parse("1.3.6.1.2.1.2.2.1.2.10")));
        Assert.True(SnmpOid.Parse("1.3.6.1.2.1.2.2.1.2.9").CompareTo(SnmpOid.Parse("1.3.6.1.2.1.2.2.1.2.10")) < 0);
        Assert.Equal(new uint[] { 1, 7 }, SnmpOid.Parse("1.3.6.1.2.1.2.2.1.2.1.7").IndexAfter(SnmpOids.IfDescr));
    }

    [Fact]
    public void Ber_RejectsTruncatedAndBadData()
    {
        Assert.Throws<SnmpProtocolException>(() => SnmpMessage.Decode(Hex("30 26 02 01")));
        Assert.Throws<SnmpProtocolException>(() => SnmpMessage.Decode(Hex("04 01 00")));
        Assert.Throws<SnmpProtocolException>(() => SnmpMessage.Decode(new byte[] { 0x30, 0x84, 1, 2, 3, 4 }));
        Assert.False(SnmpOid.TryParse("1.x.3", out _));
        Assert.False(SnmpOid.TryParse("3.1", out _));
    }

    [Fact]
    public void Message_ToString_NeverShowsCommunity()
    {
        var m = SnmpMessage.Request(SnmpVersion.V2c, System.Text.Encoding.UTF8.GetBytes(Secret), SnmpPduType.Get, 1, new[] { SnmpOids.SysName });
        Assert.DoesNotContain(Secret, m.ToString());
        var client = new SnmpClient(new FakeSnmpTransport(), new IPEndPoint(IPAddress.Loopback, 161), SnmpVersion.V2c, Secret, TimeSpan.FromSeconds(1), 0);
        Assert.DoesNotContain(Secret, client.ToString());
        Assert.DoesNotContain(Secret, new SnmpProfileDraft(null, "p", Community: Secret).ToString());
        Assert.Contains("[REDACTED]", new SnmpProfileDraft(null, "p", Community: Secret).ToString());
    }

    [Fact]
    public void PortList_Bitmap_MsbIsPort1()
    {
        Assert.Equal(new[] { 1, 3, 8, 9, 16 }, SnmpOids.ParsePortList(new byte[] { 0b1010_0001, 0b1000_0001 }));
        Assert.Empty(SnmpOids.ParsePortList(new byte[] { 0, 0 }));
        Assert.Empty(SnmpOids.ParsePortList(ReadOnlySpan<byte>.Empty));
    }

    // ------------------------------------------------------------------ Transporte falso

    internal sealed class FakeSnmpTransport : ISnmpTransport
    {
        public readonly SortedDictionary<SnmpOid, SnmpValue> Mib = new();
        public string Community = Secret;
        public bool Silent;
        public int Calls;
        public int WrongRequestIdEvery;
        public Func<SnmpOid, SnmpOid>? NextHook;
        public readonly List<IPEndPoint> Endpoints = new();

        public void Set(string oid, SnmpValue v) => Mib[SnmpOid.Parse(oid)] = v;
        public void Text(string oid, string text) => Set(oid, new SnmpValue(SnmpValueKind.OctetString, Bytes: System.Text.Encoding.UTF8.GetBytes(text)));
        public void Int(string oid, long n) => Set(oid, new SnmpValue(SnmpValueKind.Integer, n));
        public void Gauge(string oid, long n) => Set(oid, new SnmpValue(SnmpValueKind.Gauge32, n));

        public Task<ReadOnlyMemory<byte>> SendAsync(IPEndPoint endpoint, ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var n = Interlocked.Increment(ref Calls);
            lock (Endpoints) Endpoints.Add(endpoint);
            if (Silent) throw new TimeoutException();
            var req = SnmpMessage.Decode(request);
            if (!req.Community.AsSpan().SequenceEqual(System.Text.Encoding.UTF8.GetBytes(Community))) throw new TimeoutException();
            var vbs = new List<SnmpVarbind>();
            switch (req.PduType)
            {
                case SnmpPduType.Get:
                    foreach (var vb in req.Varbinds)
                        vbs.Add(new SnmpVarbind(vb.Oid, Mib.TryGetValue(vb.Oid, out var v) ? v : new SnmpValue(SnmpValueKind.NoSuchObject)));
                    break;
                case SnmpPduType.GetNext:
                    AddNext(vbs, req.Varbinds[0].Oid, 1, req.Version);
                    if (vbs.Count == 0 && req.Version == SnmpVersion.V1)
                        return Task.FromResult<ReadOnlyMemory<byte>>(new SnmpMessage { Version = req.Version, Community = req.Community, PduType = SnmpPduType.Response, RequestId = req.RequestId, ErrorStatus = 2, ErrorIndex = 1, Varbinds = req.Varbinds }.Encode());
                    break;
                case SnmpPduType.GetBulk:
                    AddNext(vbs, req.Varbinds[0].Oid, Math.Max(1, req.ErrorIndex), req.Version);
                    break;
            }
            var id = WrongRequestIdEvery > 0 && n % WrongRequestIdEvery == 0 ? req.RequestId + 1000 : req.RequestId;
            var resp = new SnmpMessage { Version = req.Version, Community = req.Community, PduType = SnmpPduType.Response, RequestId = id, Varbinds = vbs };
            return Task.FromResult<ReadOnlyMemory<byte>>(resp.Encode());
        }

        private void AddNext(List<SnmpVarbind> into, SnmpOid from, int count, SnmpVersion version)
        {
            var cursor = from;
            for (var i = 0; i < count; i++)
            {
                var next = Mib.Keys.FirstOrDefault(k => k.CompareTo(cursor) > 0);
                if (next is null)
                {
                    if (version == SnmpVersion.V2c) into.Add(new SnmpVarbind(cursor, new SnmpValue(SnmpValueKind.EndOfMibView)));
                    return;
                }
                into.Add(new SnmpVarbind(NextHook?.Invoke(next) ?? next, Mib[next]));
                cursor = next;
            }
        }
    }

    private static SnmpClient Client(FakeSnmpTransport t, SnmpVersion v = SnmpVersion.V2c, int retries = 0)
        => new(t, new IPEndPoint(IPAddress.Parse("10.0.0.1"), 161), v, Secret, TimeSpan.FromMilliseconds(100), retries);

    // ------------------------------------------------------------------ Cliente y walker

    [Theory]
    [InlineData(SnmpVersion.V2c)]
    [InlineData(SnmpVersion.V1)]
    public async Task Walker_WalksOnlyTheSubtree_WithBulkOrGetNext(SnmpVersion version)
    {
        var t = new FakeSnmpTransport();
        for (var i = 1; i <= 45; i++) t.Text($"1.3.6.1.2.1.31.1.1.1.1.{i}", $"Gi0/{i}");
        t.Text("1.3.6.1.2.1.31.1.1.1.18.1", "alias");
        t.Text("1.3.6.1.2.1.99.1.0", "fuera");
        var result = await SnmpWalker.WalkAsync(Client(t, version), SnmpOids.IfName, default);
        Assert.Equal(45, result.Rows.Count);
        Assert.False(result.Truncated);
        Assert.All(result.Rows, r => Assert.True(r.Oid.StartsWith(SnmpOids.IfName)));
        if (version == SnmpVersion.V2c) Assert.True(t.Calls < 45); // GETBULK agrupa filas
        else Assert.True(t.Calls >= 45);
    }

    [Fact]
    public async Task Walker_StopsAtEndOfMibView_AndOnEmptyTable()
    {
        var t = new FakeSnmpTransport();
        t.Text("1.3.6.1.2.1.31.1.1.1.1.1", "a");
        Assert.Single((await SnmpWalker.WalkAsync(Client(t), SnmpOids.IfName, default)).Rows);
        Assert.Empty((await SnmpWalker.WalkAsync(Client(t), SnmpOids.IfDescr, default)).Rows);
    }

    [Fact]
    public async Task Walker_AbortsOnNonIncreasingOid()
    {
        var t = new FakeSnmpTransport { NextHook = _ => SnmpOids.IfName.Append(1) };
        t.Text("1.3.6.1.2.1.31.1.1.1.1.1", "a");
        t.Text("1.3.6.1.2.1.31.1.1.1.1.2", "b");
        await Assert.ThrowsAsync<SnmpRequestException>(() => SnmpWalker.WalkAsync(Client(t, SnmpVersion.V1), SnmpOids.IfName, default));
    }

    [Fact]
    public async Task Walker_CapsRowsPerTable()
    {
        var t = new FakeSnmpTransport();
        for (var i = 1; i <= 30; i++) t.Text($"1.3.6.1.2.1.31.1.1.1.1.{i}", "x");
        var r = await SnmpWalker.WalkAsync(Client(t), SnmpOids.IfName, default, maxRows: 10);
        Assert.Equal(10, r.Rows.Count);
        Assert.True(r.Truncated);
        Assert.Equal(10_000, SnmpWalker.MaxRowsPerTable);
    }

    [Fact]
    public async Task Client_RejectsWrongRequestId_RetriesOnTimeout_AndNeverLeaksCommunity()
    {
        var t = new FakeSnmpTransport { WrongRequestIdEvery = 1 };
        t.Text("1.3.6.1.2.1.1.5.0", "sw");
        var ex = await Assert.ThrowsAsync<SnmpRequestException>(() => Client(t, retries: 2).GetAsync(new[] { SnmpOids.SysName }, default));
        Assert.Equal(3, t.Calls); // 1 intento + 2 reintentos
        Assert.DoesNotContain(Secret, ex.Message);
        Assert.DoesNotContain(Secret, ex.ToString());

        var silent = new FakeSnmpTransport { Silent = true };
        var ex2 = await Assert.ThrowsAsync<SnmpRequestException>(() => Client(silent, retries: 1).GetAsync(new[] { SnmpOids.SysName }, default));
        Assert.Equal(2, silent.Calls);
        Assert.DoesNotContain(Secret, ex2.ToString());
    }

    // ------------------------------------------------------------------ Servicio de importación

    private sealed class ReversibleProtector : ISecretProtector
    {
        public string Protect(string plain) => "P:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new string(plain.Reverse().ToArray())));
        public string Unprotect(string protectedText) => new(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[2..])).Reverse().ToArray());
    }

    private static SqliteSnmpTopologyImportService Service(SqliteTestFixture fx, ISnmpTransport transport)
        => new(fx.Get<IDbContextFactory<RackPulseDbContext>>(), fx.Get<IInfrastructureCommandService>(), fx.Get<ITraceabilityGraphService>(),
            transport, new ReversibleProtector(), fx.Get<IPermissionService>(), fx.Get<ICurrentUserService>(), fx.Get<IActiveOrganizationContext>());

    private static async Task<DiscoveryScanRunDto> ImportAsync(SqliteSnmpTopologyImportService svc, DeviceId? device = null)
    {
        var tcs = new TaskCompletionSource<DiscoveryScanRunDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, DiscoveryScanRunDto r) => tcs.TrySetResult(r);
        svc.RunCompleted += Handler;
        try
        {
            var start = await svc.StartImportAsync(device);
            Assert.True(start.Succeeded, start.ToString());
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally { svc.RunCompleted -= Handler; }
    }

    /// <summary>Dos switches con SNMP: A (10.9.0.1) y B (10.9.0.2), perfil común, sin cables entre ellos.</summary>
    private static async Task<(DeviceId A, DeviceId B, FakeSnmpTransport T, SnmpProfileDto Profile)> ArrangeAsync(SqliteTestFixture fx, SqliteSnmpTopologyImportService svc)
    {
        var rack = await fx.RackAsync("RACK-CPD-01");
        var racks = fx.Get<IInfrastructureCommandService>();
        var prof = await svc.SaveProfileAsync(new SnmpProfileDraft(null, "Lectura", Community: Secret));
        Assert.True(prof.Succeeded, prof.ToString());
        var a = await racks.CreateDeviceAsync(new CreateDeviceCommand(rack, DeviceKind.Switch, 20, 1, "SW-SNMP-A", "x", PortProfile: DevicePortProfile.Switch24,
            ManagementIp: "10.9.0.1", SnmpProfileId: prof.Value!.Id.Value));
        var b = await racks.CreateDeviceAsync(new CreateDeviceCommand(rack, DeviceKind.Switch, 22, 1, "SW-SNMP-B", "x", PortProfile: DevicePortProfile.Switch24,
            ManagementIp: "10.9.0.2", SnmpProfileId: prof.Value!.Id.Value));
        Assert.True(a.Succeeded, a.ToString());
        Assert.True(b.Succeeded, b.ToString());
        Assert.Equal("10.9.0.1", a.Value!.ManagementIp);
        Assert.Equal(prof.Value.Id.Value, a.Value.SnmpProfileId);

        var t = new FakeSnmpTransport();
        t.Text("1.3.6.1.2.1.1.5.0", "SW-SNMP-A");
        t.Text("1.3.6.1.2.1.1.1.0", "Fake switch");
        for (var i = 1; i <= 24; i++)
        {
            t.Text($"1.3.6.1.2.1.31.1.1.1.1.{i}", $"Gi1/0/{i}");
            t.Int($"1.3.6.1.2.1.17.1.4.1.2.{i}", i);
        }
        // Puerto 3: PVID 20 (lo documentado está vacío) → VlanMismatch aceptable.
        t.Gauge("1.3.6.1.2.1.17.7.1.4.5.1.1.3", 20);
        // LLDP: el puerto 1 de A ve a SW-SNMP-B por su puerto Gi1/0/2 → NewLink (no hay cable documentado).
        var rem = "1.0.8802.1.1.2.1.4.1.1";
        t.Text($"{rem}.7.0.1.1", "Gi1/0/2");
        t.Text($"{rem}.9.0.1.1", "SW-SNMP-B");
        // Un vecino desconocido por el puerto 5.
        t.Text($"{rem}.7.0.5.1", "eth0");
        t.Text($"{rem}.9.0.5.1", "AP-NUEVO");
        return (new DeviceId(a.Value!.Id.Value), new DeviceId(b.Value!.Id.Value), t, prof.Value!);
    }

    [Fact]
    public async Task Import_RunsInBackground_CreatesSnmpProposals_AndNeverLeaksCommunity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var fake = new FakeSnmpTransport();
        await using var svc = Service(fx, fake);
        var (a, b, t, _) = await ArrangeAsync(fx, svc);
        // Solo A responde: B queda sin MIB (silencio por IP no simulado → usa la misma MIB; B responde con sysName de A, no importa).
        await using var svc2 = Service(fx, t);

        var run = await ImportAsync(svc2);

        Assert.Equal(DiscoveryRunStatus.Completed, run.Status);
        Assert.Equal(DiscoverySource.Snmp, run.Source);
        Assert.Equal(2, run.HostsPlanned);
        Assert.False(svc2.IsRunning);
        var proposals = await fx.Get<INetworkDiscoveryService>().GetProposalsAsync();
        Assert.All(proposals, p => Assert.Equal(DiscoverySource.Snmp, p.Source));
        Assert.Contains(proposals, p => p.Kind == DiscoveryProposalKind.NewLink);
        Assert.Contains(proposals, p => p.Kind == DiscoveryProposalKind.UndocumentedNeighbor);
        var vlan = proposals.Where(p => p.Kind == DiscoveryProposalKind.VlanMismatch).ToList();
        Assert.NotEmpty(vlan);
        Assert.All(t.Endpoints, e => Assert.Equal(161, e.Port));

        // Seguridad: el literal de la community no aparece en NINGUNA tabla ni columna de la base.
        await using var db = fx.CreateDbContext();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        var tables = new List<string>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) tables.Add(r.GetString(0));
        }
        foreach (var table in tables)
        {
            var cols = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) cols.Add(r.GetString(0));
            }
            var where = string.Join(" OR ", cols.Select(c => $"CAST(\"{c}\" AS TEXT) LIKE '%' || $s || '%'"));
            await using var q = conn.CreateCommand();
            q.CommandText = $"SELECT COUNT(*) FROM \"{table}\" WHERE {where}";
            q.Parameters.Add(new SqliteParameter("$s", Secret));
            Assert.Equal(0L, (long)(await q.ExecuteScalarAsync())!);
        }
        Assert.Contains(await db.SnmpProfiles.AsNoTracking().ToListAsync(), p => p.CommunityProtected.StartsWith("P:", StringComparison.Ordinal));
        var dto = (await svc2.GetProfilesAsync()).Single();
        Assert.True(dto.HasCommunity);
        Assert.Equal(2, dto.DeviceCount);
        Assert.DoesNotContain(Secret, dto.ToString());
        _ = (a, b);
    }

    [Fact]
    public async Task Import_DoesNotOverwriteDocumentedData_UntilUserAccepts_ThenAppliesNewLinkAndVlan()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var seedSvc = Service(fx, new FakeSnmpTransport());
        var (a, b, t, _) = await ArrangeAsync(fx, seedSvc);
        await using var svc = Service(fx, t);
        var portA3 = await PortOfAsync(fx, a, 3);
        int connectionsBefore;
        await using (var c0 = fx.CreateDbContext()) connectionsBefore = await c0.Connections.CountAsync();
        await ImportAsync(svc);

        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(0, await db.Connections.CountAsync(c => c.FromPortId == portA3));
            Assert.Null((await db.Ports.AsNoTracking().SingleAsync(p => p.Id == portA3)).VlanLabel);
        }

        var proposals = await fx.Get<INetworkDiscoveryService>().GetProposalsAsync();
        var vlan = proposals.First(p => p.Kind == DiscoveryProposalKind.VlanMismatch && p.Detail!.Contains("SW-SNMP-A"));
        var link = proposals.First(p => p.Kind == DiscoveryProposalKind.NewLink);
        Assert.True((await svc.AcceptAsync(vlan.Id)).Succeeded);
        Assert.True((await svc.AcceptAsync(link.Id)).Succeeded);
        var review = proposals.First(p => p.Kind == DiscoveryProposalKind.UndocumentedNeighbor);
        Assert.True((await svc.AcceptAsync(review.Id)).Failed); // solo revisión

        await using var after = fx.CreateDbContext();
        Assert.Equal(connectionsBefore + 1, await after.Connections.CountAsync());
        Assert.Equal("VLAN 20", (await after.Ports.AsNoTracking().SingleAsync(p => p.Id == portA3)).VlanLabel);
        Assert.Equal(DiscoveryProposalStatus.Accepted, (await after.DiscoveryProposals.AsNoTracking().SingleAsync(p => p.Id == vlan.Id.Value)).Status);
        Assert.Equal(DiscoveryProposalStatus.Pending, (await after.DiscoveryProposals.AsNoTracking().SingleAsync(p => p.Id == review.Id.Value)).Status);

        // Un segundo run ya no repropone lo aceptado (el enlace y la VLAN ya están documentados).
        await ImportAsync(svc);
        var again = await fx.Get<INetworkDiscoveryService>().GetProposalsAsync();
        Assert.DoesNotContain(again, p => p.Kind == DiscoveryProposalKind.NewLink || (p.Kind == DiscoveryProposalKind.VlanMismatch && p.Detail!.Contains("SW-SNMP-A")));
    }

    private static async Task<Guid> PortOfAsync(SqliteTestFixture fx, DeviceId device, int number)
    {
        await using var db = fx.CreateDbContext();
        return await db.Ports.AsNoTracking().Where(p => p.DeviceId == device.Value && p.Number == number && p.Face == RackFace.Front).Select(p => p.Id).SingleAsync();
    }

    [Fact]
    public async Task Import_DeviceThatDoesNotAnswer_IsReported_AndInfersNothing()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var seedSvc = Service(fx, new FakeSnmpTransport());
        await ArrangeAsync(fx, seedSvc);
        var silent = new FakeSnmpTransport { Silent = true };
        await using var svc = Service(fx, silent);

        var run = await ImportAsync(svc);

        Assert.Equal(DiscoveryRunStatus.Failed, run.Status);
        Assert.Contains("SW-SNMP", run.ErrorMessage);
        Assert.DoesNotContain(Secret, run.ErrorMessage);
        Assert.Empty(await fx.Get<INetworkDiscoveryService>().GetProposalsAsync(null));
    }

    [Fact]
    public async Task Import_ConcurrentSecondStart_IsRejected_AndCancelWorks()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var seedSvc = Service(fx, new FakeSnmpTransport());
        await ArrangeAsync(fx, seedSvc);
        var gate = new SlowTransport();
        await using var svc = Service(fx, gate);
        var tcs = new TaskCompletionSource<DiscoveryScanRunDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.RunCompleted += (_, r) => tcs.TrySetResult(r);

        var first = await svc.StartImportAsync();
        Assert.True(first.Succeeded, first.ToString());
        Assert.True(svc.IsRunning);
        var second = await svc.StartImportAsync();
        Assert.True(second.Failed);
        await svc.CancelAsync(first.Value!.Id);
        Assert.Equal(DiscoveryRunStatus.Cancelled, (await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30))).Status);
    }

    private sealed class SlowTransport : ISnmpTransport
    {
        public async Task<ReadOnlyMemory<byte>> SendAsync(IPEndPoint endpoint, ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return default;
        }
    }

    [Fact]
    public async Task Viewer_IsDenied_ForProfilesImportAndAccept()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeSnmpTransport());
        var (_, _, t, _) = await ArrangeAsync(fx, svc);
        await using var run = Service(fx, t);
        await ImportAsync(run);
        var proposal = (await fx.Get<INetworkDiscoveryService>().GetProposalsAsync()).First();
        await fx.SwitchToAsync("Sara Benítez"); // Viewer
        var calls = t.Calls;

        P1TestHelpers.AssertDenied(await run.StartImportAsync());
        P1TestHelpers.AssertDenied(await run.AcceptAsync(proposal.Id));
        P1TestHelpers.AssertDenied(await run.SaveProfileAsync(new SnmpProfileDraft(null, "otro", Community: "abc")));
        P1TestHelpers.AssertDenied(await run.DeleteProfileAsync((await run.GetProfilesAsync()).First().Id));
        Assert.Equal(calls, t.Calls);
        Assert.False(run.IsRunning);
    }

    [Fact]
    public async Task Profiles_AreIsolatedByOrganization_AndValidated()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeSnmpTransport());
        Assert.True((await svc.SaveProfileAsync(new SnmpProfileDraft(null, "Uno", Community: Secret))).Succeeded);
        Assert.True((await svc.SaveProfileAsync(new SnmpProfileDraft(null, "uno", Community: Secret))).Failed);       // nombre repetido
        Assert.True((await svc.SaveProfileAsync(new SnmpProfileDraft(null, "Dos"))).Failed);                              // sin community al crear
        Assert.True((await svc.SaveProfileAsync(new SnmpProfileDraft(null, "Tres", Port: 0, Community: "a"))).Failed);    // puerto inválido
        var one = (await svc.GetProfilesAsync()).Single();

        var edit = await svc.SaveProfileAsync(new SnmpProfileDraft(one.Id, "Uno renombrado")); // community nula = conservar
        Assert.True(edit.Succeeded, edit.ToString());
        await using (var db = fx.CreateDbContext())
            Assert.NotEmpty((await db.SnmpProfiles.AsNoTracking().SingleAsync()).CommunityProtected);

        var beta = await fx.Get<IOrganizationService>().CreateOrganizationAsync(new CreateOrganizationRequest("Beta SNMP"));
        Assert.True((await fx.Get<IActiveOrganizationContext>().SwitchAsync(beta.Value!.Id)).Succeeded);
        Assert.Empty(await svc.GetProfilesAsync());
        Assert.True((await svc.DeleteProfileAsync(one.Id)).Failed);
        Assert.Equal(0, await svc.CountConfiguredDevicesAsync());
    }

    [Fact]
    public async Task DeleteProfile_ClearsDevices_AndExportDoesNotIncludeSnmpData()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeSnmpTransport());
        var (a, _, _, prof) = await ArrangeAsync(fx, svc);
        var json = await fx.Get<RackPulse.Contracts.Export.IInfrastructureJsonPortService>().ExportAllToJsonAsync();
        Assert.DoesNotContain(Secret, json);
        Assert.DoesNotContain("SnmpProfile", json);
        Assert.DoesNotContain("CommunityProtected", json);

        Assert.True((await svc.DeleteProfileAsync(prof.Id)).Succeeded);
        await using var db = fx.CreateDbContext();
        Assert.Null((await db.Devices.AsNoTracking().SingleAsync(d => d.Id == a.Value)).SnmpProfileId);
        Assert.Equal(0, await svc.CountConfiguredDevicesAsync());
    }

    [Fact]
    public async Task UpdateDevice_ManagementIp_Validates_Keeps_AndClears()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var svc = Service(fx, new FakeSnmpTransport());
        var (a, _, _, _) = await ArrangeAsync(fx, svc);
        var racks = fx.Get<IInfrastructureCommandService>();
        await using var db = fx.CreateDbContext();
        var d = await db.Devices.AsNoTracking().SingleAsync(x => x.Id == a.Value);
        UpdateDeviceCommand Cmd(string? ip, bool clear = false) => new(a, d.Name, d.Model, d.PositionU, d.HeightU, ManagementIp: ip, ClearSnmpProfile: clear);

        Assert.True((await racks.UpdateDeviceAsync(Cmd("no-es-ip"))).Failed);
        var keep = await racks.UpdateDeviceAsync(Cmd(null));
        Assert.Equal("10.9.0.1", keep.Value!.ManagementIp);
        var changed = await racks.UpdateDeviceAsync(Cmd("10.9.0.99"));
        Assert.Equal("10.9.0.99", changed.Value!.ManagementIp);
        var cleared = await racks.UpdateDeviceAsync(Cmd("", clear: true));
        Assert.Null(cleared.Value!.ManagementIp);
        Assert.Null(cleared.Value.SnmpProfileId);
    }

    // ------------------------------------------------------------------ DPAPI y migración

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string Unprotect(DpapiSecretProtector p, string text) => p.Unprotect(text);

    [Fact]
    public void Dpapi_RoundTrips_AndBlobDoesNotContainSecret()
    {
        if (!OperatingSystem.IsWindows()) return;
        var p = new DpapiSecretProtector();
        var blob = p.Protect(Secret);
        Assert.DoesNotContain(Secret, blob);
        Assert.Equal(Secret, Unprotect(p, blob));
        Assert.Throws<InvalidOperationException>(() => ((ISecretProtector)p).Unprotect("AAAA"));
    }

    /// <summary>Inserta una fila rellenando con valores neutros el resto de columnas obligatorias sin valor por defecto.</summary>
    private static async Task InsertAsync(System.Data.Common.DbConnection connection, string table, params (string Column, object Value)[] values)
    {
        var given = values.ToDictionary(v => v.Column, v => v.Value);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = $"SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('{table}')";
            await using var r = await info.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var name = r.GetString(0);
                if (given.ContainsKey(name) || r.GetInt32(2) == 0 || !r.IsDBNull(3)) continue;
                given[name] = r.GetString(1).ToUpperInvariant() is "INTEGER" or "REAL" ? 0 : "x";
            }
        }
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"INSERT INTO {table} ({string.Join(", ", given.Keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", given.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var v in given.Values) cmd.Parameters.Add(new SqliteParameter($"$p{n++}", v));
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Migration_UpgradeFromOrc257_KeepsData_AndIsHealthy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"orc258-snmp-{Guid.NewGuid():N}.db");
        const string previous = "20261204100653_Orc257NetworkDiscovery";
        static string G() => Guid.NewGuid().ToString().ToUpperInvariant(); // EF guarda los GUID en mayúsculas
        string rack = G(), dev = G(), p1 = G(), p2 = G(), conn = G();
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                Assert.EndsWith("_Orc258SnmpTopology", (await db.Database.GetPendingMigrationsAsync()).First()); // ORC-259 añade otra después
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await InsertAsync(connection, "Racks", ("Id", rack), ("Name", "R-UP"), ("HeightU", 42));
                await InsertAsync(connection, "Devices", ("Id", dev), ("RackId", rack), ("Name", "SW-UP"), ("Kind", "Switch"), ("PositionU", 1), ("HeightU", 1));
                await InsertAsync(connection, "Ports", ("Id", p1), ("DeviceId", dev), ("Face", "Front"), ("Number", 1), ("Medium", "Rj45"), ("State", "Free"));
                await InsertAsync(connection, "Ports", ("Id", p2), ("DeviceId", dev), ("Face", "Front"), ("Number", 2), ("Medium", "Rj45"), ("State", "Free"));
                await InsertAsync(connection, "Connections", ("Id", conn), ("Kind", "PatchCable"), ("FromPortId", p1), ("ToPortId", p2));
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                var d = await db.Devices.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == Guid.Parse(dev));
                Assert.Equal("SW-UP", d.Name);
                Assert.Null(d.ManagementIp);
                Assert.Null(d.SnmpProfileId);
                Assert.Equal(2, await db.Ports.CountAsync(p => p.DeviceId == d.Id)); // la reconstrucción de Devices no borra puertos en cascada
                Assert.Equal(1, await db.Connections.CountAsync());
                Assert.Equal(0, await db.SnmpProfiles.CountAsync());

                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var integrity = connection.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check";
                Assert.Equal("ok", (string)(await integrity.ExecuteScalarAsync())!);
                await using var fk = connection.CreateCommand();
                fk.CommandText = "PRAGMA foreign_key_check";
                await using var reader = await fk.ExecuteReaderAsync();
                Assert.False(await reader.ReadAsync(), "foreign_key_check debe estar vacío");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
