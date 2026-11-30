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
            if (kind == ResourceScopeKind.Organization)
            {
                chain.Add(ResourceScopeTarget.Organization);
                return chain;
            }

            // Recurso inexistente: la cadena se queda como está (sin organización).
            if (await ResolveParentAsync(db, kind, current, ct).ConfigureAwait(false) is not { } parent) return chain;

            chain.Add(new ResourceScopeTarget(kind, current));
            if (kind == ResourceScopeKind.Site)
            {
                chain.Add(ResourceScopeTarget.Organization);
                return chain;
            }

            (kind, id) = parent;
        }

        if (chain.Count > 0) chain.Add(ResourceScopeTarget.Organization);
        return chain;
    }

    /// <summary>
    /// Padre de un recurso en la jerarquía de ámbitos, o nulo si el recurso no existe. Un padre con id nulo termina la
    /// cadena (se añade la organización).
    /// </summary>
    private static Task<(ResourceScopeKind Kind, Guid? Id)?> ResolveParentAsync(RackPulseDbContext db, ResourceScopeKind kind, Guid id, CancellationToken ct)
        => kind switch
        {
            ResourceScopeKind.Port => ParentOfPortAsync(db, id, ct),
            ResourceScopeKind.Device => ParentOfDeviceAsync(db, id, ct),
            ResourceScopeKind.Rack => ParentOfRackAsync(db, id, ct),
            ResourceScopeKind.Endpoint => ParentOfEndpointAsync(db, id, ct),
            ResourceScopeKind.Outlet => ParentOfOutletAsync(db, id, ct),
            ResourceScopeKind.Room => ParentOfRoomAsync(db, id, ct),
            ResourceScopeKind.Floor => ParentOfFloorAsync(db, id, ct),
            ResourceScopeKind.Site => SiteExistsAsync(db, id, ct),
            _ => Task.FromResult<(ResourceScopeKind Kind, Guid? Id)?>((kind, null)),
        };

    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfPortAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var device = await db.Ports.AsNoTracking().Where(p => p.Id == id).Select(p => (Guid?)p.DeviceId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return device is null ? null : (ResourceScopeKind.Device, device);
    }

    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfDeviceAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var rack = await db.Devices.AsNoTracking().Where(d => d.Id == id).Select(d => (Guid?)d.RackId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return rack is null ? null : (ResourceScopeKind.Rack, rack);
    }

    /// <summary>Habitación del rack (la suya o, si falta, la deducida por geometría) o, en su defecto, su planta.</summary>
    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfRackAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var rack = await db.Racks.AsNoTracking().Where(r => r.Id == id)
            .Select(r => new { r.FloorId, r.RoomId, r.PlanX, r.PlanY }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (rack is null) return null;

        var room = rack.RoomId;
        if (room is null && rack.FloorId is { } f && rack.PlanX is { } x && rack.PlanY is { } y)
        {
            var rooms = await db.Rooms.AsNoTracking().Where(r => r.FloorId == f).OrderBy(r => r.SortOrder).ToListAsync(ct).ConfigureAwait(false);
            room = RoomAssignment.RoomFor(rooms, x, y)?.Id;
        }

        return RoomOrFloor(ResourceScopeKind.Rack, room, rack.FloorId);
    }

    /// <summary>Roseta de la conexión de usuario del equipo final (puede no tener: la cadena termina).</summary>
    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfEndpointAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var outlet = await db.Connections.AsNoTracking()
            .Where(c => c.Kind == ConnectionKind.UserDrop && c.ToEndpointId == id && c.FromOutletId != null)
            .Select(c => c.FromOutletId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (!await db.Endpoints.AsNoTracking().AnyAsync(e => e.Id == id, ct).ConfigureAwait(false)) return null;
        return (ResourceScopeKind.Outlet, outlet);
    }

    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfOutletAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var outlet = await db.Outlets.AsNoTracking().Where(o => o.Id == id)
            .Select(o => new { o.FloorId, o.RoomId }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return outlet is null ? null : RoomOrFloor(ResourceScopeKind.Outlet, outlet.RoomId, outlet.FloorId);
    }

    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfRoomAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var floor = await db.Rooms.AsNoTracking().Where(r => r.Id == id).Select(r => (Guid?)r.FloorId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return floor is null ? null : (ResourceScopeKind.Floor, floor);
    }

    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> ParentOfFloorAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var site = await db.Floors.AsNoTracking().Where(f => f.Id == id).Select(f => (Guid?)f.SiteId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return site is null ? null : (ResourceScopeKind.Site, site);
    }

    /// <summary>El local es la raíz: su «padre» es la organización (la añade quien recorre).</summary>
    private static async Task<(ResourceScopeKind Kind, Guid? Id)?> SiteExistsAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
        => await db.Sites.AsNoTracking().AnyAsync(s => s.Id == id, ct).ConfigureAwait(false)
            ? (ResourceScopeKind.Organization, null)
            : null;

    /// <summary>Habitación si la hay; si no, planta; si tampoco, fin de cadena (conserva el tipo actual con id nulo).</summary>
    private static (ResourceScopeKind Kind, Guid? Id) RoomOrFloor(ResourceScopeKind current, Guid? roomId, Guid? floorId)
    {
        if (roomId is not null) return (ResourceScopeKind.Room, roomId);
        if (floorId is not null) return (ResourceScopeKind.Floor, floorId);
        return (current, null);
    }
}
