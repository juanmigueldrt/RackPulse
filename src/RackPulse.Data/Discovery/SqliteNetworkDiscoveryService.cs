using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Discovery;
using RackPulse.Core.Validation;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Discovery;

/// <summary>
/// Descubrimiento ICMP+ARP en segundo plano (ORC-257). Un único barrido a la vez (cola acotada de 4, un consumidor),
/// hasta 32 sondeos en paralelo, progreso limitado y persistencia final en una sola unidad de trabajo corta.
/// Nada se escribe sobre datos documentados sin que el usuario acepte una propuesta.
/// </summary>
public sealed class SqliteNetworkDiscoveryService : INetworkDiscoveryService, IAsyncDisposable
{
    private sealed record ScanRequest(Guid RunId, OrganizationScope Scope, Guid NetworkId, string Cidr, IReadOnlyList<IPAddress> Hosts, CancellationTokenSource Cts);

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IInfrastructureCommandService _commands;
    private readonly IArpPingProbe _probe;
    private readonly IOuiLookupService _oui;
    private readonly IActiveOrganizationContext? _activeOrg;
    private readonly PermissionGate _gate;
    private readonly Channel<ScanRequest> _queue = Channel.CreateBounded<ScanRequest>(
        new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _lock = new();
    private Task? _consumer;
    private int _active;
    private int _disposed;
    private Guid _currentRunId;
    private CancellationTokenSource? _currentCts;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="commands">Comandos de infraestructura (única vía de escritura de endpoints).</param>
    /// <param name="probe">Sonda de red.</param>
    /// <param name="oui">Búsqueda de fabricante.</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    /// <param name="activeOrg">Organización activa, o nula.</param>
    public SqliteNetworkDiscoveryService(
        IDbContextFactory<RackPulseDbContext> factory,
        IInfrastructureCommandService commands,
        IArpPingProbe probe,
        IOuiLookupService oui,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _oui = oui ?? throw new ArgumentNullException(nameof(oui));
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
    // Barrido
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<DiscoveryScanRunDto>> StartArpScanAsync(NetworkId networkId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<DiscoveryScanRunDto>(Permission.EditNetworks, "descubrir dispositivos en la red", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var net = await _factory.ReadAsync((db, t) => db.Networks.FirstOrDefaultAsync(n => n.Id == networkId.Value, t), ct).ConfigureAwait(false);
            if (net is null) return CommandResult<DiscoveryScanRunDto>.NotFound("La red no existe.", networkId.Value);
            if (!CidrExpander.TryExpand(net.Cidr, DiscoveryLimits.MaxHostsPerScan, out var hosts, out var error))
                return CommandResult<DiscoveryScanRunDto>.Fail(CommandErrorCode.InvalidInput, error ?? "Subred no válida.", networkId.Value);
            if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
                return CommandResult<DiscoveryScanRunDto>.Fail(CommandErrorCode.Conflict, "Ya hay un escaneo en curso.");

            CancellationTokenSource? cts = null;
            try
            {
                var startedBy = (await _gate.CurrentUserAsync(ct).ConfigureAwait(false))?.Name ?? ActivityRecorder.SystemUserName;
                var run = new DiscoveryScanRunEntity
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = scope.Id,
                    Source = DiscoverySource.ArpPing,
                    NetworkId = net.Id,
                    Target = net.Cidr.Trim(),
                    StartedAt = DateTimeOffset.UtcNow,
                    Status = DiscoveryRunStatus.Running,
                    HostsPlanned = hosts.Count,
                    StartedBy = startedBy,
                };
                await _factory.WriteAsync(async (db, t) =>
                {
                    db.DiscoveryScanRuns.Add(run);
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
                        $"Descubrimiento iniciado: {run.Target}", net.Name, ct: t).ConfigureAwait(false);
                    await db.SaveChangesAsync(t).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);

                cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                var request = new ScanRequest(run.Id, scope, net.Id, run.Target, hosts, cts);
                lock (_lock)
                {
                    _currentRunId = run.Id;
                    _currentCts = cts;
                    if (!_queue.Writer.TryWrite(request)) throw new InvalidOperationException("La cola de descubrimiento está llena.");
                    _consumer ??= Task.Run(ConsumeAsync);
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

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var request in _queue.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
                await RunScanAsync(request).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* cierre de la app */ }
    }

    private async Task RunScanAsync(ScanRequest req)
    {
        var token = req.Cts.Token;
        var total = req.Hosts.Count;
        var results = new ConcurrentBag<HostProbeResult>();
        int done = 0, found = 0;
        long lastRaise = Stopwatch.GetTimestamp();
        DiscoveryScanRunDto final;
        try
        {
            await Parallel.ForEachAsync(req.Hosts,
                new ParallelOptions { MaxDegreeOfParallelism = DiscoveryLimits.MaxParallelism, CancellationToken = token },
                async (ip, t) =>
                {
                    HostProbeResult r;
                    try { r = await _probe.ProbeAsync(ip, TimeSpan.FromMilliseconds(DiscoveryLimits.ProbeTimeoutMs), t).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { r = new HostProbeResult(ip, false, null); }
                    results.Add(r);
                    var d = Interlocked.Increment(ref done);
                    var f = r.Responded ? Interlocked.Increment(ref found) : Volatile.Read(ref found);
                    var prev = Interlocked.Read(ref lastRaise);
                    var now = Stopwatch.GetTimestamp();
                    var due = d % 16 == 0 || d == total || Stopwatch.GetElapsedTime(prev, now).TotalMilliseconds >= 250;
                    if (due && (d == total || Interlocked.CompareExchange(ref lastRaise, now, prev) == prev))
                        Raise(() => ProgressChanged?.Invoke(this, new DiscoveryProgress(d, total, f)));
                }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            final = await FinishCompletedAsync(req, results.ToList()).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            final = await FinishWithoutProposalsAsync(req, DiscoveryRunStatus.Cancelled, null, found, $"Descubrimiento cancelado: {req.Cidr}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var msg = ex.Message.Length <= 512 ? ex.Message : ex.Message[..512];
            final = await FinishWithoutProposalsAsync(req, DiscoveryRunStatus.Failed, msg, found, $"Descubrimiento fallido: {req.Cidr}").ConfigureAwait(false);
        }

        lock (_lock)
        {
            if (_currentRunId == req.RunId) { _currentRunId = Guid.Empty; _currentCts = null; }
        }
        req.Cts.Dispose();
        Interlocked.Exchange(ref _active, 0);
        Raise(() => RunCompleted?.Invoke(this, final));
        Raise(() => ProposalsChanged?.Invoke(this, EventArgs.Empty));
    }

    private static void Raise(Action handler)
    {
        try { handler(); }
        catch (Exception ex) { Debug.WriteLine($"[Discovery] manejador de evento falló: {ex.GetType().Name}"); }
    }

    private async Task<DiscoveryScanRunDto> FinishCompletedAsync(ScanRequest req, List<HostProbeResult> results)
    {
        try
        {
            return await _factory.WriteAsync(async (db, t) =>
            {
                var scope = req.Scope;
                var run = await db.DiscoveryScanRuns.FirstAsync(r => r.Id == req.RunId, t).ConfigureAwait(false);
                var known = (await db.Endpoints.ForOrganization(db, scope)
                        .Select(e => new { e.Id, e.Name, e.Ip, e.Mac }).ToListAsync(t).ConfigureAwait(false))
                    .Select(e => new KnownEndpoint(e.Id, e.Name, e.Ip, e.Mac)).ToList();
                var all = (await db.Endpoints.Select(e => new { e.Id, e.Name, e.Ip, e.Mac }).ToListAsync(t).ConfigureAwait(false))
                    .Select(e => new TopologyEndpoint(e.Id, e.Name, e.Ip, e.Mac)).ToList();
                var validator = new TopologyValidator(TopologyValidationSnapshot.Empty with { Endpoints = all });

                var planned = DiscoveryProposalPlanner.Plan(results, req.NetworkId, known, validator, _oui);
                var now = DateTimeOffset.UtcNow;
                var fps = planned.Select(p => p.Fingerprint).ToList();
                var existing = (await db.DiscoveryProposals
                        .Where(p => p.OrganizationId == scope.Id && fps.Contains(p.Fingerprint)).ToListAsync(t).ConfigureAwait(false))
                    .GroupBy(p => p.Fingerprint).ToDictionary(g => g.Key, g => g.ToList());

                var created = 0;
                foreach (var p in planned)
                {
                    existing.TryGetValue(p.Fingerprint, out var prior);
                    if (prior?.FirstOrDefault(x => x.Status == DiscoveryProposalStatus.Pending) is { } pending)
                    {
                        pending.LastSeenAt = now;
                        pending.ScanRunId = run.Id;
                        pending.Vendor = p.Vendor;
                        pending.Detail = p.Detail;
                        pending.PayloadJson = p.PayloadJson;
                        pending.TargetEndpointId = p.TargetEndpointId;
                        continue;
                    }
                    if (prior?.Any(x => x.Status is DiscoveryProposalStatus.Ignored or DiscoveryProposalStatus.Rejected) == true) continue;
                    db.DiscoveryProposals.Add(new DiscoveryProposalEntity
                    {
                        Id = Guid.NewGuid(),
                        ScanRunId = run.Id,
                        OrganizationId = scope.Id,
                        Kind = p.Kind,
                        Status = DiscoveryProposalStatus.Pending,
                        Fingerprint = p.Fingerprint,
                        NetworkId = req.NetworkId,
                        Ip = p.Ip,
                        Mac = p.Mac,
                        Vendor = p.Vendor,
                        TargetEndpointId = p.TargetEndpointId,
                        PayloadJson = p.PayloadJson,
                        Detail = p.Detail,
                        FirstSeenAt = now,
                        LastSeenAt = now,
                    });
                    created++;
                }

                // Pendientes de esta red cuyo host respondió y ya no genera esa propuesta: caducan.
                var respondedIps = results.Where(r => r.Responded).Select(r => TopologyValidator.NormalizeIp(r.Ip.ToString())).ToHashSet();
                var fpSet = fps.ToHashSet(StringComparer.Ordinal);
                var stale = await db.DiscoveryProposals.Where(p => p.OrganizationId == scope.Id && p.NetworkId == req.NetworkId
                        && p.Status == DiscoveryProposalStatus.Pending && p.Ip != null).ToListAsync(t).ConfigureAwait(false);
                foreach (var s in stale.Where(s => respondedIps.Contains(TopologyValidator.NormalizeIp(s.Ip)) && !fpSet.Contains(s.Fingerprint)))
                {
                    s.Status = DiscoveryProposalStatus.Superseded;
                    s.ResolvedAt = now;
                    s.ResolvedBy = ActivityRecorder.SystemUserName;
                }

                var responded = results.Count(r => r.Responded);
                run.Status = DiscoveryRunStatus.Completed;
                run.FinishedAt = now;
                run.HostsResponded = responded;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
                    $"Descubrimiento terminado: {responded} respuestas, {created} propuestas nuevas", run.Target, run.StartedBy, t).ConfigureAwait(false);
                await db.SaveChangesAsync(t).ConfigureAwait(false);
                return ToRunDto(run, created);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var msg = ex.Message.Length <= 512 ? ex.Message : ex.Message[..512];
            return await FinishWithoutProposalsAsync(req, DiscoveryRunStatus.Failed, msg, results.Count(r => r.Responded), $"Descubrimiento fallido: {req.Cidr}").ConfigureAwait(false);
        }
    }

    private async Task<DiscoveryScanRunDto> FinishWithoutProposalsAsync(ScanRequest req, DiscoveryRunStatus status, string? error, int responded, string activity)
    {
        try
        {
            return await _factory.WriteAsync(async (db, t) =>
            {
                var run = await db.DiscoveryScanRuns.FirstAsync(r => r.Id == req.RunId, t).ConfigureAwait(false);
                run.Status = status;
                run.FinishedAt = DateTimeOffset.UtcNow;
                run.HostsResponded = responded;
                run.ErrorMessage = error;
                await ActivityRecorder.Add(db, status == DiscoveryRunStatus.Failed ? ActivitySeverity.Warning : ActivitySeverity.Info,
                    ActivityCategory.Network, activity, run.Target, run.StartedBy, t).ConfigureAwait(false);
                await db.SaveChangesAsync(t).ConfigureAwait(false);
                return ToRunDto(run);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Discovery] no se pudo cerrar la ejecución: {ex.GetType().Name}");
            return new DiscoveryScanRunDto(new DiscoveryScanRunId(req.RunId), DiscoverySource.ArpPing, new NetworkId(req.NetworkId), req.Cidr,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, status, req.Hosts.Count, responded, error);
        }
    }

    // =================================================================================================
    // Propuestas
    // =================================================================================================

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiscoveryProposalDto>> GetProposalsAsync(DiscoveryProposalStatus? status = DiscoveryProposalStatus.Pending, CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<DiscoveryProposalDto>>(async (db, t) =>
        {
            var query = db.DiscoveryProposals.Where(p => p.OrganizationId == scope.Id);
            if (status is { } s) query = query.Where(p => p.Status == s);
            var rows = (await query.ToListAsync(t).ConfigureAwait(false)).OrderByDescending(p => p.LastSeenAt).ToList(); // SQLite no ordena DateTimeOffset
            var nets = await db.Networks.Select(n => new { n.Id, n.Name }).ToDictionaryAsync(n => n.Id, n => n.Name, t).ConfigureAwait(false);
            var targetIds = rows.Where(r => r.TargetEndpointId != null).Select(r => r.TargetEndpointId!.Value).Distinct().ToList();
            var targets = await db.Endpoints.Where(e => targetIds.Contains(e.Id)).Select(e => new { e.Id, e.Name }).ToDictionaryAsync(e => e.Id, e => e.Name, t).ConfigureAwait(false);
            return rows.Select(r => ToDto(r, r.NetworkId is { } n ? nets.GetValueOrDefault(n) : null,
                r.TargetEndpointId is { } e ? targets.GetValueOrDefault(e) : null)).ToArray();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> CountPendingAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync((db, t) => db.DiscoveryProposals
            .CountAsync(p => p.OrganizationId == scope.Id && p.Status == DiscoveryProposalStatus.Pending, t), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<CommandResult> AcceptAsync(DiscoveryProposalId id, DiscoveryAcceptOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditNetworks, "aceptar propuestas de descubrimiento", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var p = await _factory.ReadAsync((db, t) => db.DiscoveryProposals.FirstOrDefaultAsync(x => x.Id == id.Value && x.OrganizationId == scope.Id, t), ct).ConfigureAwait(false);
            if (p is null) return CommandResult.NotFound("La propuesta no existe.", id.Value);
            if (p.Status != DiscoveryProposalStatus.Pending) return CommandResult.Fail(CommandErrorCode.Conflict, "La propuesta ya está resuelta.", id.Value);
            var payload = ReadPayload(p.PayloadJson);

            CommandResult applied;
            switch (p.Kind)
            {
                case DiscoveryProposalKind kind when DiscoveryProposalDto.IsSnmpKind(kind):
                    return CommandResult.Fail(CommandErrorCode.InvalidInput, "Las propuestas SNMP se aceptan con la importación SNMP.", id.Value);

                case DiscoveryProposalKind.AddressConflict:
                    return CommandResult.Fail(CommandErrorCode.InvalidInput, "Un conflicto solo se puede revisar, ignorar o rechazar.", id.Value);

                case DiscoveryProposalKind.NewEndpoint:
                {
                    var name = CommandGuard.Clean(options.Name) ?? payload?.SuggestedName ?? DiscoveryProposalPlanner.SuggestName(p.Vendor, p.Ip ?? string.Empty);
                    var r = await _commands.CreateEndpointAsync(new EndpointDraft(name, options.Kind ?? EndpointKind.Other, p.Ip, p.Mac, Vendor: p.Vendor), null, ct).ConfigureAwait(false);
                    applied = r.Succeeded ? CommandResult.Ok(r.Validation) : CommandResult.Fail(r.Validation);
                    break;
                }

                default:
                {
                    var fields = options.Fields;
                    if (fields is null || fields.Count == 0)
                        return CommandResult.Fail(CommandErrorCode.InvalidInput, "Confirma al menos un campo que actualizar.", id.Value);
                    var ep = p.TargetEndpointId is { } tid
                        ? await _factory.ReadAsync((db, t) => db.Endpoints.FirstOrDefaultAsync(e => e.Id == tid, t), ct).ConfigureAwait(false)
                        : null;
                    if (ep is null)
                    {
                        await ResolveAsync(p.Id, DiscoveryProposalStatus.Superseded, null, ct).ConfigureAwait(false);
                        return CommandResult.NotFound("El equipo documentado ya no existe; la propuesta ha caducado.", id.Value);
                    }
                    if (TopologyValidator.NormalizeIp(ep.Ip) != TopologyValidator.NormalizeIp(payload?.CurrentIp)
                        || TopologyValidator.NormalizeMac(ep.Mac) != TopologyValidator.NormalizeMac(payload?.CurrentMac))
                    {
                        await ResolveAsync(p.Id, DiscoveryProposalStatus.Superseded, null, ct).ConfigureAwait(false);
                        return CommandResult.Fail(CommandErrorCode.Conflict, "El equipo documentado ha cambiado desde el descubrimiento; la propuesta ha caducado.", ep.Id);
                    }
                    var draft = new EndpointDraft(ep.Name, ep.Kind,
                        fields.Contains(DiscoveryField.Ip) ? p.Ip ?? ep.Ip : ep.Ip,
                        fields.Contains(DiscoveryField.Mac) ? p.Mac ?? ep.Mac : ep.Mac,
                        ep.AssignedTo, ep.PoeDrawWatts, ep.Status,
                        fields.Contains(DiscoveryField.Vendor) ? p.Vendor : null);
                    var r = await _commands.UpdateEndpointAsync(new EndpointId(ep.Id), draft, EndpointOutletChange.Keep, null, ct).ConfigureAwait(false);
                    applied = r.Succeeded ? CommandResult.Ok(r.Validation) : CommandResult.Fail(r.Validation);
                    break;
                }
            }

            if (applied.Failed)
            {
                if (applied.Errors.Any(e => e.Code is TopologyRuleCode.DuplicateIpAddress or TopologyRuleCode.DuplicateMacAddress))
                    await ResolveAsync(p.Id, DiscoveryProposalStatus.Superseded, null, ct).ConfigureAwait(false);
                return applied;
            }
            await ResolveAsync(p.Id, DiscoveryProposalStatus.Accepted, "aceptada", ct).ConfigureAwait(false);
            Raise(() => ProposalsChanged?.Invoke(this, EventArgs.Empty));
            return applied;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> RejectAsync(DiscoveryProposalId id, CancellationToken ct = default)
        => ResolveByUserAsync(id, DiscoveryProposalStatus.Rejected, "rechazada", ct);

    /// <inheritdoc />
    public Task<CommandResult> IgnoreAsync(DiscoveryProposalId id, CancellationToken ct = default)
        => ResolveByUserAsync(id, DiscoveryProposalStatus.Ignored, "ignorada", ct);

    /// <inheritdoc />
    public Task<CommandResult<DiscoveryBatchResult>> AcceptManyAsync(IReadOnlyCollection<DiscoveryProposalId> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<DiscoveryBatchResult>(Permission.EditNetworks, "aceptar propuestas de descubrimiento", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var guids = ids.Select(i => i.Value).ToList();
            var newOnes = await _factory.ReadAsync((db, t) => db.DiscoveryProposals
                .Where(p => p.OrganizationId == scope.Id && guids.Contains(p.Id) && p.Kind == DiscoveryProposalKind.NewEndpoint && p.Status == DiscoveryProposalStatus.Pending)
                .Select(p => p.Id).ToListAsync(t), ct).ConfigureAwait(false);
            int ok = 0, failed = ids.Count - newOnes.Count;
            foreach (var pid in newOnes)
            {
                var r = await AcceptAsync(new DiscoveryProposalId(pid), new DiscoveryAcceptOptions(), ct).ConfigureAwait(false);
                if (r.Succeeded) ok++; else failed++;
            }
            return CommandResult.Ok(new DiscoveryBatchResult(ok, failed));
        });
    }

    private Task<CommandResult> ResolveByUserAsync(DiscoveryProposalId id, DiscoveryProposalStatus status, string verb, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditNetworks, "resolver propuestas de descubrimiento", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            var found = await _factory.ReadAsync((db, t) => db.DiscoveryProposals
                .Where(x => x.Id == id.Value && x.OrganizationId == scope.Id).Select(x => (DiscoveryProposalStatus?)x.Status).FirstOrDefaultAsync(t), ct).ConfigureAwait(false);
            if (found is null) return CommandResult.NotFound("La propuesta no existe.", id.Value);
            if (found != DiscoveryProposalStatus.Pending) return CommandResult.Fail(CommandErrorCode.Conflict, "La propuesta ya está resuelta.", id.Value);
            await ResolveAsync(id.Value, status, verb, ct).ConfigureAwait(false);
            Raise(() => ProposalsChanged?.Invoke(this, EventArgs.Empty));
            return CommandResult.Ok();
        });

    /// <summary>Marca la propuesta como resuelta; con <paramref name="verb"/> registra una entrada de Actividad.</summary>
    private async Task ResolveAsync(Guid proposalId, DiscoveryProposalStatus status, string? verb, CancellationToken ct)
    {
        var user = (await _gate.CurrentUserAsync(ct).ConfigureAwait(false))?.Name ?? ActivityRecorder.SystemUserName;
        await _factory.WriteAsync(async (db, t) =>
        {
            var p = await db.DiscoveryProposals.FirstOrDefaultAsync(x => x.Id == proposalId, t).ConfigureAwait(false);
            if (p is null || p.Status != DiscoveryProposalStatus.Pending) return;
            p.Status = status;
            p.ResolvedAt = DateTimeOffset.UtcNow;
            p.ResolvedBy = user;
            if (verb is not null)
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
                    $"Propuesta {verb}: {p.Ip} {p.Mac}".TrimEnd(), p.Ip, user, t).ConfigureAwait(false);
            await db.SaveChangesAsync(t).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    // =================================================================================================
    // Utilidades
    // =================================================================================================

    private static DiscoveryPayload? ReadPayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<DiscoveryPayload>(json); }
        catch (JsonException) { return null; }
    }

    private static DiscoveryScanRunDto ToRunDto(DiscoveryScanRunEntity r, int newProposals = 0)
        => new(new DiscoveryScanRunId(r.Id), r.Source, r.NetworkId is { } n ? new NetworkId(n) : null, r.Target, r.StartedAt, r.FinishedAt,
            r.Status, r.HostsPlanned, r.HostsResponded, r.ErrorMessage, newProposals);

    private static DiscoveryProposalDto ToDto(DiscoveryProposalEntity p, string? networkName, string? targetName)
    {
        var payload = ReadPayload(p.PayloadJson);
        var snmp = DiscoveryProposalDto.IsSnmpKind(p.Kind) ? ReadSnmpPayload(p.PayloadJson) : null;
        return new DiscoveryProposalDto(new DiscoveryProposalId(p.Id), new DiscoveryScanRunId(p.ScanRunId), p.Kind, p.Status,
            p.NetworkId is { } n ? new NetworkId(n) : null, networkName, p.Ip, p.Mac, p.Vendor,
            p.TargetEndpointId is { } e ? new EndpointId(e) : null, targetName, payload?.SuggestedName, payload?.CurrentIp, payload?.CurrentMac,
            payload?.LocallyAdministered ?? false, p.Detail, p.FirstSeenAt, p.LastSeenAt,
            DiscoveryProposalDto.IsSnmpKind(p.Kind) ? DiscoverySource.Snmp : DiscoverySource.ArpPing, snmp?.ObservedVlan, snmp?.DocumentedVlan);
    }

    private static SnmpProposalPayload? ReadSnmpPayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<SnmpProposalPayload>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Cancela el barrido en curso y espera (hasta 3 s) a que el consumidor termine.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _shutdown.Cancel();
        _queue.Writer.TryComplete();
        Task? consumer;
        lock (_lock) consumer = _consumer;
        if (consumer is not null) await Task.WhenAny(consumer, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
