using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Filas planas de Recursos calculadas en memoria sobre <see cref="MockWorkspaceStore"/>.</summary>
public sealed class MockResourceQueryService : IResourceQueryService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockResourceQueryService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<FloorRowDto>> GetFloorRowsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            IReadOnlyList<FloorRowDto> result = _store.Floors.Select(f =>
            {
                var site = _store.Sites.First(s => s.Id == f.SiteId);
                var rooms = _store.Rooms.Where(r => r.FloorId == f.Id).ToArray();
                return new FloorRowDto(
                    f.Id, f.SiteId, site.Name, f.Name, f.Level, rooms.Length,
                    _store.RackPlacements.GetValueOrDefault(f.Id)?.Count ?? 0,
                    _store.OutletPlacements.GetValueOrDefault(f.Id)?.Count ?? 0,
                    Math.Round(rooms.Sum(_store.AreaM2), 1),
                    ResponsiblePersonResolver.Normalize(f.ResponsiblePerson));
            }).ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RoomRowDto>> GetRoomRowsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            IReadOnlyList<RoomRowDto> result = _store.Rooms.Select(r =>
            {
                var floor = _store.Floors.First(f => f.Id == r.FloorId);
                var site = _store.Sites.First(s => s.Id == floor.SiteId);
                var outlets = _store.OutletPlacements.GetValueOrDefault(r.FloorId)?.Count(o => o.RoomId == r.Id) ?? 0;
                var racks = _store.RackPlacements.GetValueOrDefault(r.FloorId)?.Count(p => _store.RoomAt(r.FloorId, p.Position)?.Id == r.Id) ?? 0;
                var responsible = ResponsiblePersonResolver.Resolve(r.ResponsiblePerson, floor.ResponsiblePerson);
                return new RoomRowDto(r.Id, r.FloorId, site.Name, floor.Name, r.Name, r.Category, _store.AreaM2(r), outlets, racks,
                    responsible.Own, responsible.Effective);
            }).ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DeviceRowDto>> GetDeviceRowsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var counters = new Dictionary<string, int>();
            var rows = new List<DeviceRowDto>();
            foreach (var rack in _store.Racks)
            {
                var (siteName, floorName, roomName) = LocationOf(rack);
                // P3 · ORC-228: el equipo hereda el responsable de la planta de su rack.
                var floorResponsible = _store.FloorOfRack(rack.Id) is { } rackFloor ? _store.Floors.FirstOrDefault(f => f.Id == rackFloor)?.ResponsiblePerson : null;
                foreach (var d in rack.Front.OrderByDescending(d => d.PositionU))
                {
                    var prefix = CodePrefix(d.Kind);
                    var n = counters.GetValueOrDefault(prefix) + 1;
                    counters[prefix] = n;
                    var responsible = ResponsiblePersonResolver.Resolve(d.ResponsiblePerson, floorResponsible);
                    rows.Add(new DeviceRowDto(
                        d.Id, $"{prefix}{n:00}", d.Name, d.Kind, d.Model, siteName, floorName, roomName, rack.Id, rack.Name,
                        d.PositionU, d.HeightU, d.Ports.Count, d.Ports.Count(p => p.State != PortLinkState.Free),
                        ResponsiblePerson: responsible.Own, EffectiveResponsiblePerson: responsible.Effective));
                }
            }
            return Task.FromResult<IReadOnlyList<DeviceRowDto>>(rows);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PortRowDto>> GetPortRowsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var rows = new List<PortRowDto>();
            foreach (var rack in _store.Racks)
            {
                foreach (var d in rack.Front.OrderByDescending(d => d.PositionU))
                {
                    foreach (var p in d.Ports)
                    {
                        rows.Add(new PortRowDto(p.Id, d.Id, d.Name, rack.Name, p.Number, p.Medium, p.State, p.SpeedLabel, p.VlanLabel, p.PoE, ConnectedTo(p.Id)));
                    }
                }
            }
            return Task.FromResult<IReadOnlyList<PortRowDto>>(rows);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ConnectionRowDto>> GetConnectionRowsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var rows = new List<ConnectionRowDto>();
            foreach (var rack in _store.Racks)
            {
                foreach (var d in rack.Front.Where(d => d.Kind is DeviceKind.Switch or DeviceKind.Router).OrderByDescending(d => d.PositionU))
                {
                    foreach (var p in d.Ports)
                    {
                        if (!_store.Traces.TryGetValue(p.Id, out var trace) || trace.Completeness == TraceCompleteness.Free) continue;
                        var panel = trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.PatchPanel)?.Title;
                        var outlet = trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.WallOutlet)?.Title;
                        var destination = trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.Endpoint)?.Title
                            ?? (trace.PatchedDevicePortId is { } other ? _store.PortLabel(other) : null);
                        var speed = p.SpeedLabel is null ? null : p.PoE ? $"{p.SpeedLabel} · PoE" : p.SpeedLabel;
                        rows.Add(new ConnectionRowDto(
                            p.Id, $"{d.Name} · Puerto {p.Number}", panel, outlet, destination, trace.Completeness,
                            StatusLabel(trace.Completeness), p.VlanLabel?.Replace("VLAN ", string.Empty, StringComparison.Ordinal), speed));
                    }
                }
            }
            return Task.FromResult<IReadOnlyList<ConnectionRowDto>>(rows);
        }
    }

    private string? ConnectedTo(PortId id)
    {
        if (!_store.Traces.TryGetValue(id, out var trace)) return null;
        if (trace.PatchPanelPortId is { } panel) return _store.PortLabel(panel);
        if (trace.PatchedDevicePortId is { } device) return _store.PortLabel(device);
        return trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.WallOutlet)?.Title;
    }

    private (string Site, string Floor, string Room) LocationOf(MockWorkspaceStore.RackState rack)
    {
        var floorId = _store.FloorOfRack(rack.Id);
        if (floorId is null) return ("—", "—", rack.Location);
        var floor = _store.Floors.First(f => f.Id == floorId.Value);
        var site = _store.Sites.First(s => s.Id == floor.SiteId);
        var placement = _store.RackPlacements[floorId.Value].First(p => p.RackId == rack.Id);
        return (site.Name, floor.Name, _store.RoomAt(floor.Id, placement.Position)?.Name ?? "—");
    }

    private static string CodePrefix(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "SW",
        DeviceKind.Router => "RT",
        DeviceKind.PatchPanel => "PP",
        DeviceKind.Server => "SRV",
        DeviceKind.Ups => "UPS",
        DeviceKind.Firewall => "FW",
        _ => "ACC",
    };

    private static string StatusLabel(TraceCompleteness c) => c switch
    {
        TraceCompleteness.Complete => "Completa",
        TraceCompleteness.MissingPatchCord => "Sin latiguillo",
        TraceCompleteness.NoWallOutlet => "Sin roseta",
        TraceCompleteness.NoEndpoint => "Sin equipo",
        _ => "Libre",
    };
}
