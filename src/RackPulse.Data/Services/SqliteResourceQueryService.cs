using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Repositories;

namespace RackPulse.Data.Services;

/// <summary>
/// <see cref="IResourceQueryService"/> sobre SQLite. Las columnas de cadena física («Conectado a», Conexiones) salen
/// del índice en memoria de <see cref="ITraceabilityGraphService"/>, nunca de consultas recursivas.
/// </summary>
public sealed class SqliteResourceQueryService : IResourceQueryService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IRackRepository _racks;
    private readonly IPortRepository _ports;
    private readonly ITraceabilityGraphService _graph;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="racks">Repositorio de racks.</param>
    /// <param name="ports">Repositorio de puertos.</param>
    /// <param name="graph">Motor de trazabilidad.</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    public SqliteResourceQueryService(IDbContextFactory<RackPulseDbContext> factory, IRackRepository racks, IPortRepository ports, ITraceabilityGraphService graph,
        IActiveOrganizationContext? activeOrg = null)
    {
        _activeOrg = activeOrg;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FloorRowDto>> GetFloorRowsAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<FloorRowDto>>(async (db, token) =>
        {
            var layout = await LoadLayoutAsync(db, scope, token).ConfigureAwait(false);
            return layout.Floors.Select(f =>
            {
                var rooms = layout.RoomsOf(f.Id);
                return new FloorRowDto(
                    new FloorId(f.Id), new SiteId(f.SiteId), layout.SiteName(f.SiteId), f.Name, f.Level, rooms.Count,
                    layout.Racks.Count(r => r.FloorId == f.Id),
                    layout.Outlets.Count(o => o.FloorId == f.Id),
                    Math.Round(rooms.Sum(r => PlanGeometry.AreaM2(r.Outline, f.PxPerMeter)), 1),
                    ResponsiblePersonResolver.Normalize(f.ResponsiblePerson));
            }).ToArray();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RoomRowDto>> GetRoomRowsAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<RoomRowDto>>(async (db, token) =>
        {
            var layout = await LoadLayoutAsync(db, scope, token).ConfigureAwait(false);
            var rows = new List<RoomRowDto>();
            foreach (var f in layout.Floors)
            {
                var rooms = layout.RoomsOf(f.Id);
                var rackRooms = layout.Racks.Where(r => r.FloorId == f.Id)
                    .Select(r => PlanGeometry.RoomAt(rooms, r.PlanX, r.PlanY)?.Id)
                    .ToArray();
                foreach (var r in rooms)
                {
                    // P3 · ORC-228: la habitación hereda el responsable de su planta si no tiene uno propio.
                    var responsible = ResponsiblePersonResolver.Resolve(r.ResponsiblePerson, f.ResponsiblePerson);
                    rows.Add(new RoomRowDto(
                        new RoomId(r.Id), new FloorId(f.Id), layout.SiteName(f.SiteId), f.Name, r.Name, r.Category,
                        PlanGeometry.AreaM2(r.Outline, f.PxPerMeter),
                        layout.Outlets.Count(o => o.FloorId == f.Id && o.RoomId == r.Id),
                        rackRooms.Count(id => id == r.Id),
                        responsible.Own,
                        responsible.Effective));
                }
            }
            return rows;
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DeviceRowDto>> GetDeviceRowsAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        var racksTask = _racks.ListAsync(ct);
        var locationsTask = _factory.ReadAsync((db, token) => LoadLayoutAsync(db, scope, token), ct);
        var portsTask = _ports.ListDetailedAsync(RackFace.Front, ct);
        var devicesTask = _factory.ReadAsync((db, token) => db.Devices.ForOrganization(scope).ToListAsync(token), ct);
        var allowedRacksTask = _factory.ReadAsync((db, token) => db.Racks.ForOrganization(scope).Select(r => r.Id).ToListAsync(token), ct);
        var tagsTask = _factory.ReadAsync((db, token) => TagLoader.ForDevicesAsync(db, scope.Id, token), ct); // ORC-259: una sola consulta
        await Task.WhenAll(racksTask, locationsTask, portsTask, devicesTask, allowedRacksTask, tagsTask).ConfigureAwait(false);
        var deviceTags = tagsTask.Result;
        var allowedRacks = allowedRacksTask.Result.ToHashSet();

        var layout = locationsTask.Result;
        var portsByDevice = portsTask.Result.ToLookup(p => p.Port.DeviceId);
        var devicesByRack = devicesTask.Result.ToLookup(d => d.RackId);
        var counters = new Dictionary<string, int>();
        var rows = new List<DeviceRowDto>();
        foreach (var rack in racksTask.Result.Where(r => allowedRacks.Contains(r.Id)))
        {
            var (siteName, floorName, roomName) = layout.LocationOf(rack);
            // P3 · ORC-228: el equipo hereda el responsable de la planta de su rack (Rack.FloorId), no de la sala.
            var floorResponsible = layout.FloorResponsible(rack.FloorId);
            foreach (var d in devicesByRack[rack.Id].OrderByDescending(d => d.PositionU).ThenBy(d => d.Name, StringComparer.Ordinal))
            {
                var prefix = SqliteRackLayoutEditService.CodePrefix(d.Kind);
                var n = counters.GetValueOrDefault(prefix) + 1;
                counters[prefix] = n;
                var ports = portsByDevice[d.Id].ToArray();
                var responsible = ResponsiblePersonResolver.Resolve(d.ResponsiblePerson, floorResponsible);
                rows.Add(new DeviceRowDto(
                    new DeviceId(d.Id), $"{prefix}{n:00}", d.Name, d.Kind, d.Model, siteName, floorName, roomName, new RackId(rack.Id), rack.Name,
                    d.PositionU, d.HeightU, ports.Length, ports.Count(p => p.Port.State != PortLinkState.Free),
                    d.Manufacturer, d.SerialNumber, d.PurchaseDate, d.CommissionDate, responsible.Own, responsible.Effective,
                    TagLoader.Get(deviceTags, d.Id)));
            }
        }
        return rows;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PortRowDto>> GetPortRowsAsync(CancellationToken ct = default)
    {
        var portsTask = _ports.ListDetailedAsync(RackFace.Front, ct);
        var labelsTask = _ports.GetLabelsAsync(ct);
        var indexTask = _graph.GetIndexAsync(ct).AsTask();
        var allowedTask = ScopedPortIdsAsync(ct);
        await Task.WhenAll(portsTask, labelsTask, indexTask, allowedTask).ConfigureAwait(false);

        var index = indexTask.Result;
        var labels = labelsTask.Result;
        var allowed = allowedTask.Result;
        return Ordered(portsTask.Result.Where(p => allowed.Contains(p.Port.Id)))
            .Select(p => new PortRowDto(
                new PortId(p.Port.Id), new DeviceId(p.Port.DeviceId), p.DeviceName, p.RackName, p.Port.Number, p.Port.Medium, p.Port.State,
                p.Port.SpeedLabel, p.Port.VlanLabel, p.Port.PoE, ConnectedTo(index.GetPortTrace(new PortId(p.Port.Id)), labels)))
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConnectionRowDto>> GetConnectionRowsAsync(CancellationToken ct = default)
    {
        var portsTask = _ports.ListDetailedAsync(RackFace.Front, ct);
        var labelsTask = _ports.GetLabelsAsync(ct);
        var indexTask = _graph.GetIndexAsync(ct).AsTask();
        var allowedTask = ScopedPortIdsAsync(ct);
        await Task.WhenAll(portsTask, labelsTask, indexTask, allowedTask).ConfigureAwait(false);

        var index = indexTask.Result;
        var labels = labelsTask.Result;
        var allowed = allowedTask.Result;
        var rows = new List<ConnectionRowDto>();
        foreach (var p in Ordered(portsTask.Result.Where(p => allowed.Contains(p.Port.Id))).Where(p => p.DeviceKind is DeviceKind.Switch or DeviceKind.Router))
        {
            var trace = index.GetPortTrace(new PortId(p.Port.Id));
            if (trace.Completeness == TraceCompleteness.Free) continue;
            var panel = trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.PatchPanel)?.Title;
            var outlet = trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.WallOutlet)?.Title;
            var destination = trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.Endpoint)?.Title
                ?? (trace.PatchedDevicePortId is { } other ? labels.GetValueOrDefault(other.Value) : null);
            var speed = p.Port.SpeedLabel is null ? null : p.Port.PoE ? $"{p.Port.SpeedLabel} · PoE" : p.Port.SpeedLabel;
            rows.Add(new ConnectionRowDto(
                new PortId(p.Port.Id), $"{p.DeviceName} · Puerto {p.Port.Number}", panel, outlet, destination, trace.Completeness,
                StatusLabel(trace.Completeness), p.Port.VlanLabel?.Replace("VLAN ", string.Empty, StringComparison.Ordinal), speed));
        }
        return rows;
    }

    /// <summary>Puertos visibles en la organización activa (P3 · ORC-229).</summary>
    private async Task<HashSet<Guid>> ScopedPortIdsAsync(CancellationToken ct)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        var ids = await _factory.ReadAsync((db, token) => db.Ports.ForOrganization(scope).Select(p => p.Id).ToListAsync(token), ct).ConfigureAwait(false);
        return ids.ToHashSet();
    }

    /// <summary>Orden del mock: rack por nombre, equipo de mayor a menor U, puerto por número.</summary>
    private static IEnumerable<PortDetail> Ordered(IEnumerable<PortDetail> ports) => ports
        .OrderBy(p => p.RackName, StringComparer.Ordinal)
        .ThenByDescending(p => p.DevicePositionU)
        .ThenBy(p => p.DeviceName, StringComparer.Ordinal)
        .ThenBy(p => p.Port.Number);

    private static string? ConnectedTo(PortTraceDto trace, IReadOnlyDictionary<Guid, string> labels)
    {
        if (trace.PatchPanelPortId is { } panel) return labels.GetValueOrDefault(panel.Value);
        if (trace.PatchedDevicePortId is { } device) return labels.GetValueOrDefault(device.Value);
        return trace.Hops.FirstOrDefault(h => h.Kind == TraceHopKind.WallOutlet)?.Title;
    }

    private static string StatusLabel(TraceCompleteness c) => c switch
    {
        TraceCompleteness.Complete => "Completa",
        TraceCompleteness.MissingPatchCord => "Sin latiguillo",
        TraceCompleteness.NoWallOutlet => "Sin roseta",
        TraceCompleteness.NoEndpoint => "Sin equipo",
        _ => "Libre",
    };

    // ------------------------------------------------------------------ plano: locales, plantas, habitaciones, colocaciones

    private static async Task<Layout> LoadLayoutAsync(RackPulseDbContext db, OrganizationScope scope, CancellationToken ct)
    {
        var sites = await db.Sites.ForOrganization(scope).Select(s => new { s.Id, s.Name, s.SortOrder }).ToListAsync(ct).ConfigureAwait(false);
        var floors = await db.Floors.ForOrganization(scope).ToListAsync(ct).ConfigureAwait(false);
        var rooms = await db.Rooms.ForOrganization(scope).ToListAsync(ct).ConfigureAwait(false);
        var racks = await db.Racks.ForOrganization(scope).Where(r => r.FloorId != null && r.PlanX != null && r.PlanY != null)
            .Select(r => new PlacedRack(r.Id, r.FloorId!.Value, r.PlanX!.Value, r.PlanY!.Value))
            .ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets.ForOrganization(scope).Where(o => o.FloorId != null && o.PlanX != null && o.PlanY != null)
            .Select(o => new PlacedOutlet(o.FloorId!.Value, o.RoomId))
            .ToListAsync(ct).ConfigureAwait(false);

        var siteOrder = sites.ToDictionary(s => s.Id, s => s.SortOrder);
        return new Layout(
            sites.ToDictionary(s => s.Id, s => s.Name),
            floors.OrderBy(f => siteOrder.GetValueOrDefault(f.SiteId)).ThenBy(f => f.Level).ToArray(),
            rooms.GroupBy(r => r.FloorId).ToDictionary(g => g.Key, g => (IReadOnlyList<RoomEntity>)g.OrderBy(r => r.SortOrder).ToArray()),
            racks,
            outlets);
    }

    private sealed record PlacedRack(Guid RackId, Guid FloorId, double PlanX, double PlanY);

    private sealed record PlacedOutlet(Guid FloorId, Guid? RoomId);

    private sealed record Layout(
        IReadOnlyDictionary<Guid, string> SiteNames,
        IReadOnlyList<FloorEntity> Floors,
        IReadOnlyDictionary<Guid, IReadOnlyList<RoomEntity>> Rooms,
        IReadOnlyList<PlacedRack> Racks,
        IReadOnlyList<PlacedOutlet> Outlets)
    {
        public string SiteName(Guid siteId) => SiteNames.GetValueOrDefault(siteId) ?? "—";

        public IReadOnlyList<RoomEntity> RoomsOf(Guid floorId) => Rooms.GetValueOrDefault(floorId) ?? Array.Empty<RoomEntity>();

        /// <summary>Responsable de una planta (P3 · ORC-228), o nulo si no hay planta o no tiene.</summary>
        public string? FloorResponsible(Guid? floorId)
            => floorId is { } id ? Floors.FirstOrDefault(f => f.Id == id)?.ResponsiblePerson : null;

        public (string Site, string Floor, string Room) LocationOf(RackEntity rack)
        {
            var placed = Racks.FirstOrDefault(r => r.RackId == rack.Id);
            var floor = placed is null ? null : Floors.FirstOrDefault(f => f.Id == placed.FloorId);
            if (placed is null || floor is null) return ("—", "—", rack.Location);
            return (SiteName(floor.SiteId), floor.Name, PlanGeometry.RoomAt(RoomsOf(floor.Id), placed.PlanX, placed.PlanY)?.Name ?? "—");
        }
    }
}
