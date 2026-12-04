using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Core.Discovery;
using RackPulse.Core.Snmp;
using RackPulse.Core.Traceability;
using RackPulse.Core.Validation;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Snmp;

/// <summary>
/// Importación de topología SNMP + LLDP en segundo plano (ORC-258): consulta de solo lectura (v1/v2c), hasta 4 equipos a la vez,
/// una importación a la vez y persistencia final en una unidad de trabajo corta. El contraste con lo documentado nunca escribe:
/// cada diferencia entra como propuesta revisable de <see cref="DiscoverySource.Snmp"/>. La community no aparece en actividad,
/// propuestas, mensajes de error ni trazas.
/// </summary>
public sealed class SqliteSnmpTopologyImportService : ISnmpTopologyImportService, IAsyncDisposable
{
    /// <summary>Equipos consultados a la vez.</summary>
    public const int MaxParallelDevices = 4;

    /// <summary>Tiempo máximo por equipo.</summary>
    public static readonly TimeSpan DeviceTimeout = TimeSpan.FromSeconds(60);

    private sealed record Target(Guid DeviceId, string Name, string IpText, int Version, int Port, int TimeoutMs, int Retries, string ProtectedCommunity)
    {
        public override string ToString() => $"Target {Name} {IpText} community=[REDACTED]";
    }

    private sealed record Observation(ObservedDevice Device, IReadOnlyList<ObservedLink> Links, IReadOnlyList<ObservedPortVlan> Vlans, IReadOnlyList<ObservedFdbEntry> Fdb);

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IInfrastructureCommandService _commands;
    private readonly ITraceabilityGraphService _graph;
    private readonly ISnmpTransport _transport;
    private readonly SnmpProfileStore _profiles;
    private readonly IActiveOrganizationContext? _activeOrg;
    private readonly PermissionGate _gate;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _lock = new();
    private int _active;
    private int _disposed;
    private Guid _currentRunId;
    private CancellationTokenSource? _currentCts;
    private Task? _currentTask;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="commands">Comandos de infraestructura (única vía de escritura de cables y puertos).</param>
    /// <param name="graph">Grafo de trazabilidad (conexiones documentadas).</param>
    /// <param name="transport">Transporte SNMP.</param>
    /// <param name="protector">Protección de la community en reposo.</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    /// <param name="activeOrg">Organización activa, o nula.</param>
    public SqliteSnmpTopologyImportService(
        IDbContextFactory<RackPulseDbContext> factory,
        IInfrastructureCommandService commands,
        ITraceabilityGraphService graph,
        ISnmpTransport transport,
        ISecretProtector protector,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _profiles = new SnmpProfileStore(protector);
        _activeOrg = activeOrg;
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public bool IsRunning => Volatile.Read(ref _active) != 0;

    /// <inheritdoc />
    public event EventHandler<DiscoveryProgress>? ProgressChanged;

    /// <inheritdoc />
    public event EventHandler<DiscoveryScanRunDto>? RunCompleted;

    /// <inheritdoc />
    public event EventHandler? ProposalsChanged;

    // =================================================================================================
    // Perfiles
    // =================================================================================================

    /// <inheritdoc />
    public async Task<IReadOnlyList<SnmpProfileDto>> GetProfilesAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync((db, t) => _profiles.ListAsync(db, scope.Id, t), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<CommandResult<SnmpProfileDto>> SaveProfileAsync(SnmpProfileDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<SnmpProfileDto>(Permission.EditNetworks, "guardar perfiles SNMP", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            return await _factory.WriteAsync((db, t) => _profiles.SaveAsync(db, scope.Id, draft, t), ct).ConfigureAwait(false);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteProfileAsync(SnmpProfileId id, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditNetworks, "borrar perfiles SNMP", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var result = await _factory.WriteAsync(async (db, t) =>
            {
                var p = await db.SnmpProfiles.FirstOrDefaultAsync(x => x.Id == id.Value && x.OrganizationId == scope.Id, t).ConfigureAwait(false);
                if (p is null) return CommandResult.NotFound("El perfil SNMP no existe.", id.Value);
                await db.Devices.Where(d => d.SnmpProfileId == p.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.SnmpProfileId, (Guid?)null), t).ConfigureAwait(false);
                db.SnmpProfiles.Remove(p);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network, $"Perfil SNMP borrado: {p.Name}", p.Name, ct: t).ConfigureAwait(false);
                await db.SaveChangesAsync(t).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded)
            {
                WorkspaceDataVersion.Bump();
                _graph.Invalidate();
            }
            return result;
        });

    /// <inheritdoc />
    public async Task<int> CountConfiguredDevicesAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync((db, t) => db.Devices.ForOrganization(scope)
            .CountAsync(d => d.ManagementIp != null && d.SnmpProfileId != null, t), ct).ConfigureAwait(false);
    }

    // =================================================================================================
    // Importación
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<DiscoveryScanRunDto>> StartImportAsync(DeviceId? deviceId = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<DiscoveryScanRunDto>(Permission.EditNetworks, "importar la topología SNMP", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var targets = await _factory.ReadAsync<List<Target>>(async (db, t) =>
            {
                var q = db.Devices.ForOrganization(scope).Where(d => d.ManagementIp != null && d.SnmpProfileId != null);
                if (deviceId is { } id) q = q.Where(d => d.Id == id.Value);
                var rows = await q.Select(d => new { d.Id, d.Name, d.ManagementIp, d.SnmpProfileId }).ToListAsync(t).ConfigureAwait(false);
                var ids = rows.Select(r => r.SnmpProfileId!.Value).Distinct().ToList();
                var profs = await db.SnmpProfiles.Where(p => ids.Contains(p.Id) && p.OrganizationId == scope.Id).ToDictionaryAsync(p => p.Id, t).ConfigureAwait(false);
                return rows.Where(r => profs.ContainsKey(r.SnmpProfileId!.Value))
                    .Select(r =>
                    {
                        var p = profs[r.SnmpProfileId!.Value];
                        return new Target(r.Id, r.Name, r.ManagementIp!, p.Version, p.Port, p.TimeoutMs, p.Retries, p.CommunityProtected);
                    })
                    .OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            }, ct).ConfigureAwait(false);
            if (targets.Count == 0)
                return CommandResult<DiscoveryScanRunDto>.Fail(CommandErrorCode.InvalidInput,
                    deviceId is null ? "No hay equipos con IP de gestión y perfil SNMP." : "El equipo no tiene IP de gestión y perfil SNMP.", deviceId?.Value);
            if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
                return CommandResult<DiscoveryScanRunDto>.Fail(CommandErrorCode.Conflict, "Ya hay una importación SNMP en curso.");

            CancellationTokenSource? cts = null;
            try
            {
                var startedBy = (await _gate.CurrentUserAsync(ct).ConfigureAwait(false))?.Name ?? ActivityRecorder.SystemUserName;
                var run = new DiscoveryScanRunEntity
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = scope.Id,
                    Source = DiscoverySource.Snmp,
                    Target = targets.Count == 1 ? targets[0].IpText : $"{targets.Count} equipos",
                    StartedAt = DateTimeOffset.UtcNow,
                    Status = DiscoveryRunStatus.Running,
                    HostsPlanned = targets.Count,
                    StartedBy = startedBy,
                };
                await _factory.WriteAsync(async (db, t) =>
                {
                    db.DiscoveryScanRuns.Add(run);
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
                        $"Importación SNMP iniciada: {run.Target}", run.Target, ct: t).ConfigureAwait(false);
                    await db.SaveChangesAsync(t).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);

                cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                var linked = cts;
                lock (_lock)
                {
                    _currentRunId = run.Id;
                    _currentCts = linked;
                    _currentTask = Task.Run(() => RunAsync(run.Id, scope, targets, linked));
                }
                return CommandResult<DiscoveryScanRunDto>.Ok(ToRunDto(run));
            }
            catch
            {
                cts?.Dispose();
                Interlocked.Exchange(ref _active, 0);
                throw;
            }
        });

    /// <inheritdoc />
    public Task CancelAsync(DiscoveryScanRunId id)
    {
        lock (_lock)
        {
            if (_currentRunId == id.Value) _currentCts?.Cancel();
        }
        return Task.CompletedTask;
    }

    private async Task RunAsync(Guid runId, OrganizationScope scope, List<Target> targets, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var results = new List<(Target Target, Observation? Obs)>();
        var gate = new object();
        int done = 0, ok = 0;
        var lastRaise = Stopwatch.GetTimestamp();
        DiscoveryScanRunDto final;
        try
        {
            await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelDevices, CancellationToken = token }, async (target, t) =>
            {
                Observation? obs = null;
                try
                {
                    using var per = CancellationTokenSource.CreateLinkedTokenSource(t);
                    per.CancelAfter(DeviceTimeout);
                    obs = await QueryDeviceAsync(target, per.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!t.IsCancellationRequested) { /* tiempo por equipo agotado */ }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is SnmpRequestException or SnmpProtocolException or InvalidOperationException or PlatformNotSupportedException or FormatException)
                {
                    Debug.WriteLine($"[SnmpImport] consulta fallida ({ex.GetType().Name})");
                }

                bool raise;
                int d, o;
                lock (gate)
                {
                    results.Add((target, obs));
                    d = ++done;
                    if (obs is not null) ok++;
                    o = ok;
                    var now = Stopwatch.GetTimestamp();
                    raise = d == targets.Count || Stopwatch.GetElapsedTime(lastRaise, now).TotalMilliseconds >= 250;
                    if (raise) lastRaise = now;
                }
                if (raise) Raise(() => ProgressChanged?.Invoke(this, new DiscoveryProgress(d, targets.Count, o)));
            }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            final = await FinishCompletedAsync(runId, scope, results).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            final = await FinishWithoutProposalsAsync(runId, DiscoveryRunStatus.Cancelled, null, ok, "Importación SNMP cancelada").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            final = await FinishWithoutProposalsAsync(runId, DiscoveryRunStatus.Failed, Trim(Safe(ex)), ok, "Importación SNMP fallida").ConfigureAwait(false);
        }

        lock (_lock)
        {
            if (_currentRunId == runId)
            {
                _currentRunId = Guid.Empty;
                _currentCts = null;
            }
        }
        cts.Dispose();
        Interlocked.Exchange(ref _active, 0);
        Raise(() => RunCompleted?.Invoke(this, final));
        Raise(() => ProposalsChanged?.Invoke(this, EventArgs.Empty));
    }

    private static string Safe(Exception ex) => ex is SnmpRequestException or SnmpProtocolException or InvalidOperationException ? ex.Message : ex.GetType().Name;

    private static string Trim(string s) => s.Length <= 512 ? s : s[..512];

    private static void Raise(Action handler)
    {
        try { handler(); }
        catch (Exception ex) { Debug.WriteLine($"[SnmpImport] manejador de evento falló: {ex.GetType().Name}"); }
    }

    // =================================================================================================
    // Consulta de un equipo
    // =================================================================================================

    private async Task<Observation> QueryDeviceAsync(Target target, CancellationToken ct)
    {
        if (!IPAddress.TryParse(target.IpText, out var ip)) throw new InvalidOperationException("IP de gestión no válida.");
        var community = _profiles.ReadCommunity(new SnmpProfileEntity { CommunityProtected = target.ProtectedCommunity });
        var client = new SnmpClient(_transport, new IPEndPoint(ip, target.Port), target.Version == 1 ? SnmpVersion.V1 : SnmpVersion.V2c,
            community, TimeSpan.FromMilliseconds(target.TimeoutMs), target.Retries);
        var deviceId = new DeviceId(target.DeviceId);

        var sys = await client.GetAsync(new[] { SnmpOids.SysName, SnmpOids.SysDescr, SnmpOids.SysObjectId }, ct).ConfigureAwait(false);
        var sysName = sys.FirstOrDefault(v => v.Oid.Equals(SnmpOids.SysName))?.Value is { IsException: false } sn ? sn.AsText() : null;

        async Task<IReadOnlyList<SnmpVarbind>> Walk(SnmpOid oid)
        {
            try { return (await SnmpWalker.WalkAsync(client, oid, ct).ConfigureAwait(false)).Rows; }
            catch (SnmpRequestException) { return Array.Empty<SnmpVarbind>(); } // tabla no soportada o sin respuesta: se trata como vacía
        }

        static Dictionary<long, T> ByIndex<T>(IReadOnlyList<SnmpVarbind> rows, SnmpOid root, Func<SnmpValue, T> value)
        {
            var map = new Dictionary<long, T>();
            foreach (var v in rows) map[v.Oid.IndexAfter(root)[0]] = value(v.Value);
            return map;
        }

        var ifNames = ByIndex(await Walk(SnmpOids.IfName).ConfigureAwait(false), SnmpOids.IfName, v => v.AsText());
        var ifDescrs = ByIndex(await Walk(SnmpOids.IfDescr).ConfigureAwait(false), SnmpOids.IfDescr, v => v.AsText());
        var bridgeToIf = ByIndex(await Walk(SnmpOids.Dot1dBasePortIfIndex).ConfigureAwait(false), SnmpOids.Dot1dBasePortIfIndex, v => v.Number);

        (string Name, string? Descr) NamesOf(long portNumber, bool bridge)
        {
            var idx = bridge ? bridgeToIf.GetValueOrDefault(portNumber, portNumber) : portNumber;
            var n = ifNames.GetValueOrDefault(idx);
            var d = ifDescrs.GetValueOrDefault(idx);
            return (string.IsNullOrWhiteSpace(n) ? (string.IsNullOrWhiteSpace(d) ? $"if{idx}" : d) : n, string.IsNullOrWhiteSpace(d) ? null : d);
        }

        // LLDP.
        var locId = ByIndex(await Walk(SnmpOids.LldpLocPortId).ConfigureAwait(false), SnmpOids.LldpLocPortId, PrintableOrHex);
        var locDesc = ByIndex(await Walk(SnmpOids.LldpLocPortDesc).ConfigureAwait(false), SnmpOids.LldpLocPortDesc, v => v.AsText());
        var rem = new Dictionary<(long Port, long Idx), Dictionary<uint, SnmpValue>>();
        foreach (var v in await Walk(SnmpOids.LldpRemTable).ConfigureAwait(false))
        {
            var ix = v.Oid.IndexAfter(SnmpOids.LldpRemTable);
            if (ix.Length < 4) continue;
            var key = (Port: (long)ix[2], Idx: (long)ix[3]);
            if (!rem.TryGetValue(key, out var cols)) rem[key] = cols = new Dictionary<uint, SnmpValue>();
            cols[ix[0]] = v.Value;
        }

        var links = new List<ObservedLink>();
        foreach (var entry in rem.OrderBy(k => k.Key.Port).ThenBy(k => k.Key.Idx))
        {
            var cols = entry.Value;
            var fallback = NamesOf(entry.Key.Port, bridge: false);
            var name = locId.GetValueOrDefault(entry.Key.Port) is { Length: > 0 } li ? li : fallback.Name;
            var descr = locDesc.GetValueOrDefault(entry.Key.Port) is { Length: > 0 } ld ? ld : fallback.Descr;
            string? Col(uint c) => cols.TryGetValue(c, out var val) && !val.IsException ? val.AsText() : null;
            int Sub(uint c) => cols.TryGetValue(c, out var val) ? (int)val.Number : 0;
            links.Add(new ObservedLink(deviceId, name, descr,
                cols.TryGetValue(5, out var ch) ? FormatLldpId(Sub(4), ch, macSubtype: 4) : null,
                cols.TryGetValue(7, out var pid) ? FormatLldpId(Sub(6), pid, macSubtype: 3) : null,
                Col(8), Col(9)));
        }

        // VLAN de acceso: PVID por puerto de puente o, si no existe, los puertos sin etiquetar de cada VLAN.
        var pvidByPort = ByIndex(await Walk(SnmpOids.Dot1qPvid).ConfigureAwait(false), SnmpOids.Dot1qPvid, v => (int)v.Number);
        if (pvidByPort.Count == 0)
        {
            var seen = new Dictionary<long, int>();
            var conflict = new HashSet<long>();
            foreach (var v in await Walk(SnmpOids.Dot1qVlanCurrentUntaggedPorts).ConfigureAwait(false))
            {
                var ix = v.Oid.IndexAfter(SnmpOids.Dot1qVlanCurrentUntaggedPorts);
                if (ix.Length < 2 || v.Value.Bytes is null) continue;
                foreach (var p in SnmpOids.ParsePortList(v.Value.Bytes))
                    if (!seen.TryAdd(p, (int)ix[1])) conflict.Add(p);
            }
            foreach (var kv in seen.Where(kv => !conflict.Contains(kv.Key))) pvidByPort[kv.Key] = kv.Value;
        }
        var vlans = new List<ObservedPortVlan>();
        foreach (var kv in pvidByPort.OrderBy(k => k.Key))
        {
            var n = NamesOf(kv.Key, bridge: true);
            vlans.Add(new ObservedPortVlan(deviceId, n.Name, n.Descr, kv.Value));
        }

        // FDB (Q-BRIDGE con alternativa BRIDGE). Se descartan las MACs propias del conmutador (self = 4, mgmt = 5).
        var fdb = new List<ObservedFdbEntry>();
        var q = await Walk(SnmpOids.Dot1qTpFdbPort).ConfigureAwait(false);
        var ownKeys = new HashSet<string>(StringComparer.Ordinal);
        if (q.Count > 0)
        {
            foreach (var v in await Walk(SnmpOids.Dot1qTpFdbStatus).ConfigureAwait(false))
                if (v.Value.Number is SnmpOids.FdbStatusSelf or 5) ownKeys.Add(string.Join('.', v.Oid.IndexAfter(SnmpOids.Dot1qTpFdbStatus)));
            foreach (var v in q)
            {
                var ix = v.Oid.IndexAfter(SnmpOids.Dot1qTpFdbPort);
                if (ix.Length != 7 || v.Value.Number <= 0 || ownKeys.Contains(string.Join('.', ix))) continue;
                var n = NamesOf(v.Value.Number, bridge: true);
                fdb.Add(new ObservedFdbEntry(deviceId, n.Name, n.Descr, MacOf(ix.AsSpan(1)), (int)ix[0]));
            }
        }
        else
        {
            foreach (var v in await Walk(SnmpOids.Dot1dTpFdbStatus).ConfigureAwait(false))
                if (v.Value.Number is SnmpOids.FdbStatusSelf or 5) ownKeys.Add(string.Join('.', v.Oid.IndexAfter(SnmpOids.Dot1dTpFdbStatus)));
            foreach (var v in await Walk(SnmpOids.Dot1dTpFdbPort).ConfigureAwait(false))
            {
                var ix = v.Oid.IndexAfter(SnmpOids.Dot1dTpFdbPort);
                if (ix.Length != 6 || v.Value.Number <= 0 || ownKeys.Contains(string.Join('.', ix))) continue;
                var n = NamesOf(v.Value.Number, bridge: true);
                fdb.Add(new ObservedFdbEntry(deviceId, n.Name, n.Descr, MacOf(ix), null));
            }
        }

        return new Observation(new ObservedDevice(deviceId, true, rem.Count, sysName), links, vlans, fdb);
    }

    private static string MacOf(ReadOnlySpan<uint> octets)
    {
        var sb = new StringBuilder(17);
        for (var i = 0; i < octets.Length; i++)
        {
            if (i > 0) sb.Append(':');
            sb.Append((octets[i] & 0xFF).ToString("X2"));
        }
        return sb.ToString();
    }

    private static string PrintableOrHex(SnmpValue v)
    {
        if (v.Kind != SnmpValueKind.OctetString || v.Bytes is null) return v.AsText();
        return v.Bytes.All(b => b is >= 0x20 and < 0x7F) ? Encoding.ASCII.GetString(v.Bytes) : "0x" + Convert.ToHexString(v.Bytes);
    }

    private static string FormatLldpId(int subtype, SnmpValue v, int macSubtype)
        => subtype == macSubtype && v.AsMac() is { } mac ? mac : PrintableOrHex(v);

    // =================================================================================================
    // Resultado: contraste y propuestas
    // =================================================================================================

    private async Task<DiscoveryScanRunDto> FinishCompletedAsync(Guid runId, OrganizationScope scope, List<(Target Target, Observation? Obs)> results)
    {
        try
        {
            var index = await _graph.GetIndexAsync().ConfigureAwait(false);
            var context = await _factory.ReadAsync(async (db, t) =>
            {
                var devs = await db.Devices.ForOrganization(scope).AsNoTracking().Include(d => d.Ports).ToListAsync(t).ConfigureAwait(false);
                var eps = await db.Endpoints.ForOrganization(db, scope).Select(e => new { e.Id, e.Name, e.Mac }).ToListAsync(t).ConfigureAwait(false);
                var nets = await db.Networks.Where(n => n.VlanTag != null).Select(n => new { n.VlanTag, n.Name }).ToListAsync(t).ConfigureAwait(false);
                return new DocumentedContext(
                    devs.Select(d => new DocumentedDevice(new DeviceId(d.Id), d.Name, d.Kind,
                        d.Ports.Select(p => new DocumentedPort(new PortId(p.Id), new DeviceId(d.Id), p.Number, p.Label, p.Face == RackFace.Front, p.VlanLabel)).ToList())).ToList(),
                    eps.Select(e => new DocumentedEndpoint(new EndpointId(e.Id), e.Name, string.IsNullOrWhiteSpace(e.Mac) ? null : TopologyValidator.NormalizeMac(e.Mac))).ToList(),
                    nets.Select(n => new DocumentedVlan(n.VlanTag!.Value, n.Name)).ToList());
            }).ConfigureAwait(false);

            var devices = results.Select(r => r.Obs?.Device ?? new ObservedDevice(new DeviceId(r.Target.DeviceId), false, 0)).ToList();
            var withObs = results.Where(r => r.Obs is not null).Select(r => r.Obs!).ToList();
            var observed = new ObservedTopology(devices,
                withObs.SelectMany(o => o.Links).ToList(),
                withObs.SelectMany(o => o.Vlans).ToList(),
                withObs.SelectMany(o => o.Fdb).ToList());
            var discrepancies = TopologyDiffEngine.Diff(index, context, observed);
            var ipByDevice = results.ToDictionary(r => r.Target.DeviceId, r => r.Target.IpText);
            var queriedOk = results.Where(r => r.Obs is not null).Select(r => r.Target.DeviceId).ToHashSet();
            var failed = results.Where(r => r.Obs is null).Select(r => r.Target.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

            return await _factory.WriteAsync(async (db, t) =>
            {
                var run = await db.DiscoveryScanRuns.FirstAsync(r => r.Id == runId, t).ConfigureAwait(false);
                var now = DateTimeOffset.UtcNow;
                var planned = discrepancies.Select(d => (D: d, Fp: Shorten(d.Fingerprint))).ToList();
                var fps = planned.Select(p => p.Fp).ToList();
                var existing = (await db.DiscoveryProposals.Where(p => p.OrganizationId == scope.Id && fps.Contains(p.Fingerprint)).ToListAsync(t).ConfigureAwait(false))
                    .GroupBy(p => p.Fingerprint).ToDictionary(g => g.Key, g => g.ToList());

                var created = 0;
                foreach (var (d, fp) in planned)
                {
                    var payload = JsonSerializer.Serialize(SnmpProposalPayload.From(d));
                    var detail = Trim(d.Summary);
                    existing.TryGetValue(fp, out var prior);
                    if (prior?.FirstOrDefault(x => x.Status == DiscoveryProposalStatus.Pending) is { } pending)
                    {
                        pending.LastSeenAt = now;
                        pending.ScanRunId = run.Id;
                        pending.Detail = detail;
                        pending.PayloadJson = payload;
                        continue;
                    }
                    if (prior?.Any(x => x.Status is DiscoveryProposalStatus.Ignored or DiscoveryProposalStatus.Rejected) == true) continue;
                    db.DiscoveryProposals.Add(new DiscoveryProposalEntity
                    {
                        Id = Guid.NewGuid(),
                        ScanRunId = run.Id,
                        OrganizationId = scope.Id,
                        Kind = d.Kind,
                        Status = DiscoveryProposalStatus.Pending,
                        Fingerprint = fp,
                        Ip = ipByDevice.GetValueOrDefault(d.LocalDeviceId.Value),
                        Mac = d.Mac,
                        TargetEndpointId = d.EndpointId?.Value,
                        PayloadJson = payload,
                        Detail = detail,
                        FirstSeenAt = now,
                        LastSeenAt = now,
                    });
                    created++;
                }

                // Pendientes SNMP de equipos consultados con éxito que ya no se reproducen: caducan (el enlace se documentó o desapareció).
                var fpSet = fps.ToHashSet(StringComparer.Ordinal);
                var snmpKinds = new[]
                {
                    DiscoveryProposalKind.NewLink, DiscoveryProposalKind.PortMismatch, DiscoveryProposalKind.VlanMismatch,
                    DiscoveryProposalKind.UndocumentedNeighbor, DiscoveryProposalKind.DocumentedLinkNotObserved, DiscoveryProposalKind.EndpointLocated,
                };
                var stale = await db.DiscoveryProposals.Where(p => p.OrganizationId == scope.Id && p.Status == DiscoveryProposalStatus.Pending && snmpKinds.Contains(p.Kind))
                    .ToListAsync(t).ConfigureAwait(false);
                foreach (var s in stale.Where(s => !fpSet.Contains(s.Fingerprint)))
                {
                    var pl = ReadPayload(s.PayloadJson);
                    if (pl is null || !queriedOk.Contains(pl.LocalDeviceId)) continue;
                    if (s.Kind == DiscoveryProposalKind.DocumentedLinkNotObserved && (pl.RemoteDeviceId is not { } rd || !queriedOk.Contains(rd))) continue;
                    s.Status = DiscoveryProposalStatus.Superseded;
                    s.ResolvedAt = now;
                    s.ResolvedBy = ActivityRecorder.SystemUserName;
                }

                var okCount = results.Count - failed.Count;
                run.Status = okCount == 0 ? DiscoveryRunStatus.Failed : DiscoveryRunStatus.Completed;
                run.FinishedAt = now;
                run.HostsResponded = okCount;
                if (failed.Count > 0) run.ErrorMessage = Trim($"{failed.Count} de {results.Count} equipos no respondieron: {string.Join(", ", failed)}");
                await ActivityRecorder.Add(db, okCount == 0 ? ActivitySeverity.Warning : ActivitySeverity.Info, ActivityCategory.Network,
                    $"Importación SNMP terminada: {okCount} equipos consultados, {created} propuestas nuevas", run.Target, run.StartedBy, t).ConfigureAwait(false);
                await db.SaveChangesAsync(t).ConfigureAwait(false);
                return ToRunDto(run, created);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await FinishWithoutProposalsAsync(runId, DiscoveryRunStatus.Failed, Trim(Safe(ex)), results.Count(r => r.Obs is not null), "Importación SNMP fallida").ConfigureAwait(false);
        }
    }

    private async Task<DiscoveryScanRunDto> FinishWithoutProposalsAsync(Guid runId, DiscoveryRunStatus status, string? error, int responded, string activity)
    {
        try
        {
            return await _factory.WriteAsync(async (db, t) =>
            {
                var run = await db.DiscoveryScanRuns.FirstAsync(r => r.Id == runId, t).ConfigureAwait(false);
                run.Status = status;
                run.FinishedAt = DateTimeOffset.UtcNow;
                run.HostsResponded = responded;
                run.ErrorMessage = error;
                await ActivityRecorder.Add(db, status == DiscoveryRunStatus.Failed ? ActivitySeverity.Warning : ActivitySeverity.Info,
                    ActivityCategory.Network, $"{activity}: {run.Target}", run.Target, run.StartedBy, t).ConfigureAwait(false);
                await db.SaveChangesAsync(t).ConfigureAwait(false);
                return ToRunDto(run);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SnmpImport] no se pudo cerrar la ejecución: {ex.GetType().Name}");
            return new DiscoveryScanRunDto(new DiscoveryScanRunId(runId), DiscoverySource.Snmp, null, string.Empty, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, status, 0, responded, error);
        }
    }

    // =================================================================================================
    // Aceptar propuestas SNMP
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult> AcceptAsync(DiscoveryProposalId id, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditNetworks, "aceptar propuestas SNMP", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var p = await _factory.ReadAsync((db, t) => db.DiscoveryProposals.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id.Value && x.OrganizationId == scope.Id, t), ct).ConfigureAwait(false);
            if (p is null) return CommandResult.NotFound("La propuesta no existe.", id.Value);
            if (p.Status != DiscoveryProposalStatus.Pending) return CommandResult.Fail(CommandErrorCode.Conflict, "La propuesta ya está resuelta.", id.Value);
            var payload = ReadPayload(p.PayloadJson);

            CommandResult applied;
            switch (p.Kind)
            {
                case DiscoveryProposalKind.NewLink:
                {
                    if (payload?.LocalPortId is not { } a || payload.RemotePortId is not { } b)
                        return CommandResult.Fail(CommandErrorCode.InvalidInput, "La propuesta no identifica los dos puertos.", id.Value);
                    var ownsPorts = await _factory.ReadAsync(async (db, t) =>
                        await db.Ports.ForOrganization(scope).CountAsync(x => x.Id == a || x.Id == b, t).ConfigureAwait(false) == 2, ct).ConfigureAwait(false);
                    if (!ownsPorts)
                    {
                        await ResolveAsync(p.Id, DiscoveryProposalStatus.Superseded, null, ct).ConfigureAwait(false);
                        return CommandResult.NotFound("Los puertos ya no existen; la propuesta ha caducado.", id.Value);
                    }
                    var r = await _commands.ConnectSwitchToPatchPanelAsync(new PortId(a), new PortId(b), null, ct).ConfigureAwait(false);
                    applied = r.Succeeded ? CommandResult.Ok(r.Validation) : CommandResult.Fail(r.Validation);
                    break;
                }

                case DiscoveryProposalKind.VlanMismatch:
                {
                    if (payload?.LocalPortId is not { } portId || payload.ObservedVlan is not { } vlan)
                        return CommandResult.Fail(CommandErrorCode.InvalidInput, "La propuesta no identifica el puerto o la VLAN.", id.Value);
                    var port = await _factory.ReadAsync((db, t) => db.Ports.ForOrganization(scope).AsNoTracking().FirstOrDefaultAsync(x => x.Id == portId, t), ct).ConfigureAwait(false);
                    if (port is null)
                    {
                        await ResolveAsync(p.Id, DiscoveryProposalStatus.Superseded, null, ct).ConfigureAwait(false);
                        return CommandResult.NotFound("El puerto ya no existe; la propuesta ha caducado.", id.Value);
                    }
                    if (!string.Equals(CommandGuard.Clean(port.VlanLabel), CommandGuard.Clean(payload.DocumentedVlan), StringComparison.Ordinal))
                    {
                        await ResolveAsync(p.Id, DiscoveryProposalStatus.Superseded, null, ct).ConfigureAwait(false);
                        return CommandResult.Fail(CommandErrorCode.Conflict, "La VLAN documentada ha cambiado desde la importación; la propuesta ha caducado.", port.Id);
                    }
                    var r = await _commands.UpdatePortAsync(new UpdatePortCommand(new PortId(port.Id), port.Label, $"VLAN {vlan}", port.PoE, port.SpeedLabel), ct).ConfigureAwait(false);
                    applied = r.Succeeded ? CommandResult.Ok(r.Validation) : CommandResult.Fail(r.Validation);
                    break;
                }

                default:
                    return CommandResult.Fail(CommandErrorCode.InvalidInput, "Esta propuesta solo se puede revisar, ignorar o rechazar.", id.Value);
            }

            if (applied.Failed) return applied;
            await ResolveAsync(p.Id, DiscoveryProposalStatus.Accepted, $"aceptada: {p.Detail}", ct).ConfigureAwait(false);
            Raise(() => ProposalsChanged?.Invoke(this, EventArgs.Empty));
            return applied;
        });

    private async Task ResolveAsync(Guid proposalId, DiscoveryProposalStatus status, string? note, CancellationToken ct)
    {
        var user = (await _gate.CurrentUserAsync(ct).ConfigureAwait(false))?.Name ?? ActivityRecorder.SystemUserName;
        await _factory.WriteAsync(async (db, t) =>
        {
            var p = await db.DiscoveryProposals.FirstOrDefaultAsync(x => x.Id == proposalId, t).ConfigureAwait(false);
            if (p is null || p.Status != DiscoveryProposalStatus.Pending) return;
            p.Status = status;
            p.ResolvedAt = DateTimeOffset.UtcNow;
            p.ResolvedBy = user;
            if (note is not null)
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network, Trim($"Propuesta SNMP {note}"), p.Ip, user, t).ConfigureAwait(false);
            await db.SaveChangesAsync(t).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    // =================================================================================================
    // Utilidades
    // =================================================================================================

    private static SnmpProposalPayload? ReadPayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<SnmpProposalPayload>(json); }
        catch (JsonException) { return null; }
    }

    private static string Shorten(string fingerprint)
        => fingerprint.Length <= 120 ? fingerprint : "snmp|h|" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)))[..40];

    private static DiscoveryScanRunDto ToRunDto(DiscoveryScanRunEntity r, int newProposals = 0)
        => new(new DiscoveryScanRunId(r.Id), r.Source, null, r.Target, r.StartedAt, r.FinishedAt, r.Status, r.HostsPlanned, r.HostsResponded, r.ErrorMessage, newProposals);

    /// <summary>Cancela la importación en curso y espera (hasta 3 s) a que termine.</summary>
    /// <returns>Tarea completada al terminar.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.Cancel();
        Task? task;
        lock (_lock) task = _currentTask;
        if (task is not null) await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
