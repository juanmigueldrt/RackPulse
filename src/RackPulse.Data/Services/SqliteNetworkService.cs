using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="INetworkService"/> sobre SQLite: redes LAN/VLAN, WLAN y asignación de puertos por planta.</summary>
public sealed class SqliteNetworkService : INetworkService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    /// <param name="activeOrg">Organización activa (ORC-259: ámbito de las etiquetas de red); nulo = organización por defecto.</param>
    public SqliteNetworkService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null, IActiveOrganizationContext? activeOrg = null)
    {
        _activeOrg = activeOrg;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<NetworkDto>> GetNetworksAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<NetworkDto>>(async (db, token) =>
        {
            var networks = await db.Networks.OrderBy(n => n.SortOrder).ToListAsync(token).ConfigureAwait(false);
            var wired = await db.PortAssignments.Where(a => !a.IsWireless)
                .GroupBy(a => a.NetworkId)
                .Select(g => new { NetworkId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.NetworkId, x => x.Count, token).ConfigureAwait(false);
            var tags = await TagLoader.ForNetworksAsync(db, scope.Id, token).ConfigureAwait(false); // ORC-259: una sola consulta
            return networks
                .Select(n => ToDto(n, wired.GetValueOrDefault(n.Id), TagLoader.Get(tags, n.Id)))
                .OrderBy(n => n.VlanTag ?? 0)
                .ToArray();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<NetworkDto> SaveNetworkAsync(NetworkDto network, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (network.Kind == NetworkKind.Vlan && network.VlanTag is not (>= 1 and <= 4094))
        {
            throw new ArgumentException("Una VLAN necesita un VLAN ID entre 1 y 4094.", nameof(network));
        }
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditNetworks, "gestionar redes", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var saved = network.Id.Value == Guid.Empty ? network with { Id = new NetworkId(Guid.NewGuid()) } : network;
            if (saved.VlanTag is { } tag
                && await db.Networks.AnyAsync(n => n.Id != saved.Id.Value && n.VlanTag == tag, token).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Ya existe una red con VLAN ID {saved.VlanTag}.");
            }

            var entity = await db.Networks.FirstOrDefaultAsync(n => n.Id == saved.Id.Value, token).ConfigureAwait(false);
            var isNew = entity is null;
            if (entity is null)
            {
                var order = await db.Networks.Select(n => (int?)n.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                entity = new NetworkEntity { Id = saved.Id.Value, SortOrder = order + 1 };
                db.Networks.Add(entity);
            }
            entity.Kind = saved.Kind;
            entity.Name = saved.Name;
            entity.VlanTag = saved.VlanTag;
            entity.Cidr = saved.Cidr;
            entity.Gateway = saved.Gateway;
            entity.ColorTokenKey = saved.ColorTokenKey;
            entity.Description = saved.Description;

            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
                $"{(isNew ? "Red creada" : "Red editada")}: subred {saved.Cidr}", NameOf(saved), ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);

            var assigned = await db.PortAssignments.CountAsync(a => !a.IsWireless && a.NetworkId == entity.Id, token).ConfigureAwait(false);
            return ToDto(entity, assigned);
        }, ct);
    }

    /// <inheritdoc />
    public Task DeleteNetworkAsync(NetworkId networkId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditNetworks, "eliminar redes", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var network = await db.Networks.FirstOrDefaultAsync(n => n.Id == networkId.Value, token).ConfigureAwait(false);
            if (network is null) return;
            var wlan = await db.Wlans.Where(w => w.NetworkId == networkId.Value).Select(w => w.Ssid).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (wlan is not null) throw new InvalidOperationException($"La red está vinculada a la WLAN {wlan}.");
            db.Networks.Remove(network); // las asignaciones caen en cascada (FK)
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Network, "Red eliminada", NameOf(network), ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<WlanDto>> GetWlansAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<WlanDto>>(async (db, token) =>
        {
            var wlans = await db.Wlans.OrderBy(w => w.SortOrder)
                .Select(w => new { Wlan = w, NetworkName = w.Network!.Name, w.Network.VlanTag })
                .ToListAsync(token).ConfigureAwait(false);
            var wireless = await db.PortAssignments.Where(a => a.IsWireless)
                .GroupBy(a => a.NetworkId)
                .Select(g => new { NetworkId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.NetworkId, x => x.Count, token).ConfigureAwait(false);
            return wlans
                .Select(x => ToDto(x.Wlan, NameOf(x.NetworkName, x.VlanTag), wireless.GetValueOrDefault(x.Wlan.NetworkId)))
                .ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<WlanDto> SaveWlanAsync(WlanDto wlan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(wlan);
        if (string.IsNullOrWhiteSpace(wlan.Ssid)) throw new ArgumentException("El SSID es obligatorio.", nameof(wlan));
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditNetworks, "gestionar redes WLAN", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var network = await db.Networks.AsNoTracking().FirstOrDefaultAsync(n => n.Id == wlan.NetworkId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("La red vinculada no existe.");
            var id = wlan.Id.Value == Guid.Empty ? Guid.NewGuid() : wlan.Id.Value;
            if (await db.Wlans.AnyAsync(w => w.Id != id && w.Ssid == wlan.Ssid, token).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Ya existe una WLAN con el SSID {wlan.Ssid}.");
            }

            var entity = await db.Wlans.FirstOrDefaultAsync(w => w.Id == id, token).ConfigureAwait(false);
            var isNew = entity is null;
            if (entity is null)
            {
                var order = await db.Wlans.Select(w => (int?)w.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                entity = new WlanEntity { Id = id, SortOrder = order + 1 };
                db.Wlans.Add(entity);
            }
            entity.Ssid = wlan.Ssid;
            entity.Security = wlan.Security;
            entity.Band = wlan.Band;
            entity.NetworkId = network.Id;
            entity.Hidden = wlan.Hidden;

            var networkName = NameOf(network);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
                $"{(isNew ? "WLAN creada" : "WLAN editada")} · {networkName}", entity.Ssid, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);

            var aps = await db.PortAssignments.CountAsync(a => a.IsWireless && a.NetworkId == network.Id, token).ConfigureAwait(false);
            return ToDto(entity, networkName, aps);
        }, ct);
    }

    /// <inheritdoc />
    public Task DeleteWlanAsync(WlanId wlanId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditNetworks, "eliminar redes WLAN", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var wlan = await db.Wlans.FirstOrDefaultAsync(w => w.Id == wlanId.Value, token).ConfigureAwait(false);
            if (wlan is null) return;
            db.Wlans.Remove(wlan);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Network, "WLAN eliminada", wlan.Ssid, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<PortAssignmentDto>> GetPortAssignmentsAsync(FloorId floorId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<PortAssignmentDto>>(async (db, token) =>
        {
            var rows = await db.PortAssignments.Where(a => a.FloorId == floorId.Value).OrderBy(a => a.SortOrder)
                .ToListAsync(token).ConfigureAwait(false);
            return rows.Select(ToDto).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task AssignAsync(FloorId floorId, PortAssignmentDto assignment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (assignment.PortId is null && assignment.OutletId is null)
        {
            throw new ArgumentException("La asignación necesita un puerto o una roseta.", nameof(assignment));
        }
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditNetworks, "asignar redes en esta planta", token, ResourceScopeTarget.Of(floorId), PermissionTargets.Of(assignment.PortId), PermissionTargets.Of(assignment.OutletId)).ConfigureAwait(false);
            if (!await db.Floors.AnyAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false))
            {
                throw new KeyNotFoundException("No existe la planta.");
            }
            var network = await db.Networks.AsNoTracking().FirstOrDefaultAsync(n => n.Id == assignment.NetworkId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("La red no existe.");

            var portId = assignment.PortId?.Value;
            var outletId = assignment.OutletId?.Value;
            var existing = await db.PortAssignments
                .Where(a => a.FloorId == floorId.Value && a.PortId == portId && a.OutletId == outletId && a.IsWireless == assignment.IsWireless)
                .ToListAsync(token).ConfigureAwait(false);
            db.PortAssignments.RemoveRange(existing.Where(a => !a.IsWireless || a.Label == assignment.Label));

            var order = await db.PortAssignments.Where(a => a.FloorId == floorId.Value).Select(a => (int?)a.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
            db.PortAssignments.Add(new PortAssignmentEntity
            {
                Id = Guid.NewGuid(),
                FloorId = floorId.Value,
                PortId = portId,
                OutletId = outletId,
                Label = assignment.Label,
                NetworkId = network.Id,
                PlanX = assignment.PlanPosition?.X,
                PlanY = assignment.PlanPosition?.Y,
                IsWireless = assignment.IsWireless,
                SortOrder = order + 1,
            });
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network, $"Asignado a {NameOf(network)}", assignment.Label, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task UnassignAsync(FloorId floorId, PortId? portId, OutletId? outletId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditNetworks, "retirar asignaciones de red en esta planta", token, ResourceScopeTarget.Of(floorId), PermissionTargets.Of(portId), PermissionTargets.Of(outletId)).ConfigureAwait(false);
            var p = portId?.Value;
            var o = outletId?.Value;
            var removed = await db.PortAssignments
                .Where(a => a.FloorId == floorId.Value && a.PortId == p && a.OutletId == o)
                .OrderBy(a => a.SortOrder)
                .ToListAsync(token).ConfigureAwait(false);
            if (removed.Count == 0) return;
            db.PortAssignments.RemoveRange(removed);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network, $"Asignación retirada ({removed.Count})", removed[0].Label, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    private static NetworkDto ToDto(NetworkEntity n, int assigned, IReadOnlyList<Contracts.Tags.TagRefDto>? tags = null)
        => new(new NetworkId(n.Id), n.Kind, n.Name, n.VlanTag, n.Cidr, n.Gateway, n.ColorTokenKey, assigned, n.Description, tags);

    private static WlanDto ToDto(WlanEntity w, string networkName, int accessPoints)
        => new(new WlanId(w.Id), w.Ssid, w.Security, w.Band, new NetworkId(w.NetworkId), networkName, w.Hidden, accessPoints);

    private static PortAssignmentDto ToDto(PortAssignmentEntity a) => new(
        a.PortId is { } p ? new PortId(p) : null,
        a.OutletId is { } o ? new OutletId(o) : null,
        a.Label,
        new NetworkId(a.NetworkId),
        a.PlanX is { } x && a.PlanY is { } y ? new PlanPoint(x, y) : null,
        a.IsWireless);

    private static string NameOf(NetworkDto n) => NameOf(n.Name, n.VlanTag);

    private static string NameOf(NetworkEntity n) => NameOf(n.Name, n.VlanTag);

    private static string NameOf(string name, int? vlanTag) => vlanTag is null ? name : $"VLAN {vlanTag} · {name}";
}
