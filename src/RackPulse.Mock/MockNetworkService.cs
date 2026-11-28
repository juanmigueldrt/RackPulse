using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Gestión en memoria de redes LAN/VLAN, WLAN y asignación de puertos. Cada cambio queda en Actividad.</summary>
public sealed class MockNetworkService : INetworkService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockNetworkService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<NetworkDto>> GetNetworksAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var wired = _store.PortAssignments.Values.SelectMany(l => l).Where(a => !a.IsWireless).ToArray();
            IReadOnlyList<NetworkDto> result = _store.Networks
                .Select(n => n with { AssignedPorts = wired.Count(a => a.NetworkId == n.Id) })
                .OrderBy(n => n.VlanTag ?? 0)
                .ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<NetworkDto> SaveNetworkAsync(NetworkDto network, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(network);
        lock (_store.Gate)
        {
            if (network.Kind == NetworkKind.Vlan && network.VlanTag is not (>= 1 and <= 4094))
            {
                throw new ArgumentException("Una VLAN necesita un VLAN ID entre 1 y 4094.", nameof(network));
            }
            var isNew = network.Id.Value == Guid.Empty;
            var saved = isNew ? network with { Id = new NetworkId(Guid.NewGuid()) } : network;
            if (_store.Networks.Any(n => n.Id != saved.Id && saved.VlanTag is not null && n.VlanTag == saved.VlanTag))
            {
                throw new InvalidOperationException($"Ya existe una red con VLAN ID {saved.VlanTag}.");
            }
            var index = _store.Networks.FindIndex(n => n.Id == saved.Id);
            if (index >= 0) _store.Networks[index] = saved;
            else _store.Networks.Add(saved);

            // Mantener resuelto el nombre de red en las WLAN vinculadas.
            for (var i = 0; i < _store.Wlans.Count; i++)
            {
                if (_store.Wlans[i].NetworkId == saved.Id) _store.Wlans[i] = _store.Wlans[i] with { NetworkName = NameOf(saved) };
            }

            _store.Log(ActivitySeverity.Info, ActivityCategory.Network,
                $"{(index >= 0 ? "Red editada" : "Red creada")}: subred {saved.Cidr}", NameOf(saved));
            return Task.FromResult(saved);
        }
    }

    /// <inheritdoc />
    public Task DeleteNetworkAsync(NetworkId networkId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var network = _store.Networks.FirstOrDefault(n => n.Id == networkId);
            if (network is null) return Task.CompletedTask;
            var wlan = _store.Wlans.FirstOrDefault(w => w.NetworkId == networkId);
            if (wlan is not null) throw new InvalidOperationException($"La red está vinculada a la WLAN {wlan.Ssid}.");
            _store.Networks.Remove(network);
            foreach (var list in _store.PortAssignments.Values) list.RemoveAll(a => a.NetworkId == networkId);
            _store.Log(ActivitySeverity.Warning, ActivityCategory.Network, "Red eliminada", NameOf(network));
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<WlanDto>> GetWlansAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var wireless = _store.PortAssignments.Values.SelectMany(l => l).Where(a => a.IsWireless).ToArray();
            IReadOnlyList<WlanDto> result = _store.Wlans
                .Select(w => w with { AccessPointCount = wireless.Count(a => a.NetworkId == w.NetworkId) })
                .ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<WlanDto> SaveWlanAsync(WlanDto wlan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(wlan);
        lock (_store.Gate)
        {
            if (string.IsNullOrWhiteSpace(wlan.Ssid)) throw new ArgumentException("El SSID es obligatorio.", nameof(wlan));
            var network = _store.Networks.FirstOrDefault(n => n.Id == wlan.NetworkId)
                ?? throw new KeyNotFoundException("La red vinculada no existe.");
            var saved = (wlan.Id.Value == Guid.Empty ? wlan with { Id = new WlanId(Guid.NewGuid()) } : wlan) with { NetworkName = NameOf(network) };
            var index = _store.Wlans.FindIndex(w => w.Id == saved.Id);
            if (index >= 0) _store.Wlans[index] = saved;
            else _store.Wlans.Add(saved);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Network,
                $"{(index >= 0 ? "WLAN editada" : "WLAN creada")} · {saved.NetworkName}", saved.Ssid);
            return Task.FromResult(saved);
        }
    }

    /// <inheritdoc />
    public Task DeleteWlanAsync(WlanId wlanId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var wlan = _store.Wlans.FirstOrDefault(w => w.Id == wlanId);
            if (wlan is not null)
            {
                _store.Wlans.Remove(wlan);
                _store.Log(ActivitySeverity.Warning, ActivityCategory.Network, "WLAN eliminada", wlan.Ssid);
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PortAssignmentDto>> GetPortAssignmentsAsync(FloorId floorId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            IReadOnlyList<PortAssignmentDto> result = (_store.PortAssignments.GetValueOrDefault(floorId) ?? new List<PortAssignmentDto>()).ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task AssignAsync(FloorId floorId, PortAssignmentDto assignment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (assignment.PortId is null && assignment.OutletId is null)
        {
            throw new ArgumentException("La asignación necesita un puerto o una roseta.", nameof(assignment));
        }
        lock (_store.Gate)
        {
            var network = _store.Networks.FirstOrDefault(n => n.Id == assignment.NetworkId)
                ?? throw new KeyNotFoundException("La red no existe.");
            var list = MockWorkspaceStore.ListFor(_store.PortAssignments, floorId);
            list.RemoveAll(a => a.PortId == assignment.PortId && a.OutletId == assignment.OutletId && a.IsWireless == assignment.IsWireless
                && (!a.IsWireless || a.Label == assignment.Label));
            list.Add(assignment);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Network, $"Asignado a {NameOf(network)}", assignment.Label);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task UnassignAsync(FloorId floorId, PortId? portId, OutletId? outletId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var list = MockWorkspaceStore.ListFor(_store.PortAssignments, floorId);
            var removed = list.Where(a => a.PortId == portId && a.OutletId == outletId).ToArray();
            foreach (var a in removed) list.Remove(a);
            if (removed.Length > 0)
            {
                _store.Log(ActivitySeverity.Info, ActivityCategory.Network, $"Asignación retirada ({removed.Length})", removed[0].Label);
            }
        }
        return Task.CompletedTask;
    }

    private static string NameOf(NetworkDto n) => n.VlanTag is null ? n.Name : $"VLAN {n.VlanTag} · {n.Name}";
}
