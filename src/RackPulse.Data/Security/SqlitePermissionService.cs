using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Security;

/// <summary>
/// <see cref="IPermissionService"/> sobre SQLite (P1 · ORC-210). Resuelve la jerarquía real:
/// <c>Port → Device → Rack → Room → Floor → Site</c> y <c>Endpoint → Outlet → Room → Floor → Site</c>. La habitación de un
/// rack es su <see cref="RackEntity.RoomId"/> o, si falta, la deducida por geometría.
/// </summary>
public sealed class SqlitePermissionService : IPermissionService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ICurrentUserService _session;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="session">Sesión actual.</param>
    public SqlitePermissionService(IDbContextFactory<RackPulseDbContext> factory, ICurrentUserService session)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <inheritdoc />
    public async Task<bool> CanAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default)
        => (await EvaluateAsync(required, target, ct).ConfigureAwait(false)).Allowed;

    /// <inheritdoc />
    public async Task<CommandResult> EnsureAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default)
    {
        var (allowed, code, message) = await EvaluateAsync(required, target, ct).ConfigureAwait(false);
        return allowed ? CommandResult.Ok() : CommandResult.Fail(code!, message!, target?.Id);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ResourceScopeTarget>> ResolveAncestryAsync(ResourceScopeTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _factory.ReadAsync((db, token) => ResolveAsync(db, target, token), ct);
    }

    /// <summary>Evalúa la regla de cascada para un usuario concreto (puro salvo la resolución de la jerarquía).</summary>
    /// <param name="user">Usuario.</param>
    /// <param name="required">Permisos.</param>
    /// <param name="ancestry">Ancestros del objetivo (incluido él), o nulo si no hay objetivo.</param>
    /// <returns>Verdadero si puede.</returns>
    public static bool IsAllowed(UserDto user, Permission required, IReadOnlyList<ResourceScopeTarget>? ancestry)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!user.Active) return false;
        if (user.Role == UserRole.Owner) return true;
        if ((user.Permissions & required) != required) return false;
        var level = user.ScopeLevel ?? ScopeLevel.Global;
        if (level is ScopeLevel.Global or ScopeLevel.Organization) return true;
        if (ancestry is null) return true; // sin objetivo: solo flags
        if (user.ScopeResourceId is not { } root) return false;
        var kind = KindOf(level);
        return ancestry.Any(a => a.Kind == kind && a.Id == root);
    }

    private async Task<(bool Allowed, string? Code, string? Message)> EvaluateAsync(Permission required, ResourceScopeTarget? target, CancellationToken ct)
    {
        var user = _session.CurrentUser;
        if (user is null) return (false, PermissionErrorCode.NotAuthenticated, "No hay ninguna sesión abierta.");
        if (!user.Active) return (false, PermissionErrorCode.Forbidden, $"El usuario '{user.Name}' está desactivado.");
        if (user.Role != UserRole.Owner && (user.Permissions & required) != required)
            return (false, PermissionErrorCode.Forbidden, $"'{user.Name}' no tiene permiso para esta acción ({required & ~user.Permissions}).");

        IReadOnlyList<ResourceScopeTarget>? ancestry = null;
        var level = user.ScopeLevel ?? ScopeLevel.Global;
        if (target is not null && user.Role != UserRole.Owner && level is not (ScopeLevel.Global or ScopeLevel.Organization))
        {
            ancestry = target.Kind == ResourceScopeKind.Organization
                ? new[] { ResourceScopeTarget.Organization }
                : await ResolveAncestryAsync(target, ct).ConfigureAwait(false);
        }
        return IsAllowed(user, required, ancestry)
            ? (true, null, null)
            : (false, PermissionErrorCode.Forbidden, $"El recurso queda fuera del ámbito de '{user.Name}' ({user.Scope ?? level.ToString()}).");
    }

    private static ResourceScopeKind KindOf(ScopeLevel level) => level switch
    {
        ScopeLevel.Site => ResourceScopeKind.Site,
        ScopeLevel.Floor => ResourceScopeKind.Floor,
        ScopeLevel.Room => ResourceScopeKind.Room,
        ScopeLevel.Rack => ResourceScopeKind.Rack,
        ScopeLevel.Device => ResourceScopeKind.Device,
        _ => ResourceScopeKind.Organization,
    };

    private static async Task<IReadOnlyList<ResourceScopeTarget>> ResolveAsync(RackPulseDbContext db, ResourceScopeTarget target, CancellationToken ct)
    {
        var chain = new List<ResourceScopeTarget>();
        var kind = target.Kind;
        Guid? id = target.Id;

        // Baja de nivel en nivel hasta el local; cada paso añade el recurso actual y calcula su padre.
        while (id is { } current)
        {
            Guid? next = null;
            var nextKind = kind;
            switch (kind)
            {
                case ResourceScopeKind.Organization:
                    chain.Add(ResourceScopeTarget.Organization);
                    return chain;
                case ResourceScopeKind.Port:
                    next = await db.Ports.AsNoTracking().Where(p => p.Id == current).Select(p => (Guid?)p.DeviceId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (next is null) return chain;
                    nextKind = ResourceScopeKind.Device;
                    break;
                case ResourceScopeKind.Device:
                    next = await db.Devices.AsNoTracking().Where(d => d.Id == current).Select(d => (Guid?)d.RackId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (next is null) return chain;
                    nextKind = ResourceScopeKind.Rack;
                    break;
                case ResourceScopeKind.Rack:
                {
                    var rack = await db.Racks.AsNoTracking().Where(r => r.Id == current)
                        .Select(r => new { r.FloorId, r.RoomId, r.PlanX, r.PlanY }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (rack is null) return chain;
                    chain.Add(new ResourceScopeTarget(kind, current));
                    var room = rack.RoomId;
                    if (room is null && rack.FloorId is { } f && rack.PlanX is { } x && rack.PlanY is { } y)
                    {
                        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FloorId == f).OrderBy(r => r.SortOrder).ToListAsync(ct).ConfigureAwait(false);
                        room = RoomAssignment.RoomFor(rooms, x, y)?.Id;
                    }
                    if (room is not null) { kind = ResourceScopeKind.Room; id = room; }
                    else if (rack.FloorId is not null) { kind = ResourceScopeKind.Floor; id = rack.FloorId; }
                    else id = null;
                    continue;
                }
                case ResourceScopeKind.Endpoint:
                    next = await db.Connections.AsNoTracking()
                        .Where(c => c.Kind == ConnectionKind.UserDrop && c.ToEndpointId == current && c.FromOutletId != null)
                        .Select(c => c.FromOutletId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (!await db.Endpoints.AsNoTracking().AnyAsync(e => e.Id == current, ct).ConfigureAwait(false)) return chain;
                    chain.Add(new ResourceScopeTarget(kind, current));
                    kind = ResourceScopeKind.Outlet;
                    id = next;
                    continue;
                case ResourceScopeKind.Outlet:
                {
                    var outlet = await db.Outlets.AsNoTracking().Where(o => o.Id == current)
                        .Select(o => new { o.FloorId, o.RoomId }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (outlet is null) return chain;
                    chain.Add(new ResourceScopeTarget(kind, current));
                    if (outlet.RoomId is not null) { kind = ResourceScopeKind.Room; id = outlet.RoomId; }
                    else if (outlet.FloorId is not null) { kind = ResourceScopeKind.Floor; id = outlet.FloorId; }
                    else id = null;
                    continue;
                }
                case ResourceScopeKind.Room:
                    next = await db.Rooms.AsNoTracking().Where(r => r.Id == current).Select(r => (Guid?)r.FloorId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (next is null) return chain;
                    nextKind = ResourceScopeKind.Floor;
                    break;
                case ResourceScopeKind.Floor:
                    next = await db.Floors.AsNoTracking().Where(f => f.Id == current).Select(f => (Guid?)f.SiteId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                    if (next is null) return chain;
                    nextKind = ResourceScopeKind.Site;
                    break;
                case ResourceScopeKind.Site:
                    if (!await db.Sites.AsNoTracking().AnyAsync(s => s.Id == current, ct).ConfigureAwait(false)) return chain;
                    chain.Add(new ResourceScopeTarget(kind, current));
                    chain.Add(ResourceScopeTarget.Organization);
                    return chain;
            }
            chain.Add(new ResourceScopeTarget(kind, current));
            kind = nextKind;
            id = next;
        }
        if (chain.Count > 0) chain.Add(ResourceScopeTarget.Organization);
        return chain;
    }
}
