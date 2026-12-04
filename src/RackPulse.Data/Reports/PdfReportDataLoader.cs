using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Reports;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Localization;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Reports;

/// <summary>
/// Recopila desde SQLite la jerarquía contenida en el alcance de un informe (local → plantas → salas → racks → equipos),
/// sus trazas físicas (motor <see cref="ITraceabilityGraphService"/> + enlaces reales de la tabla de conexiones) y las
/// redes VLAN/WLAN asociadas.
/// </summary>
internal sealed partial class PdfReportDataLoader
{
    private const string NotPlaced = "Sin ubicar en plano";

    private readonly ITraceabilityGraphService? _graph;
    private readonly OrganizationScope _scope;

    // ORC-236: idioma de las etiquetas de tipo de equipo final en las trazas (PdfReportRequest.Culture; nulo = español).
    private string? _language;

    /// <summary>Crea el cargador.</summary>
    /// <param name="graph">Motor de trazabilidad, o nulo para deducir las trazas solo desde las conexiones.</param>
    /// <param name="scope">Organización activa (P3 · ORC-229): un recurso de otra organización se trata como inexistente.
    /// Nulo = organización por defecto.</param>
    public PdfReportDataLoader(ITraceabilityGraphService? graph, OrganizationScope? scope = null)
    {
        _graph = graph;
        _scope = scope ?? OrganizationScope.Default;
    }

    /// <summary>Resultado de la carga: modelo o mensaje de error de negocio.</summary>
    /// <param name="Model">Modelo, o nulo.</param>
    /// <param name="Error">Mensaje legible, o nulo.</param>
    public readonly record struct LoadResult(PdfReportModel? Model, string? Error);

    /// <summary>Carga el modelo del informe.</summary>
    /// <param name="db">Contexto sin seguimiento.</param>
    /// <param name="request">Petición.</param>
    /// <param name="generatedBy">Autor ya resuelto.</param>
    /// <param name="generatedAtUtc">Instante de generación.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>El modelo, o el error.</returns>
    public async Task<LoadResult> LoadAsync(
        RackPulseDbContext db,
        PdfReportRequest request,
        string generatedBy,
        DateTimeOffset generatedAtUtc,
        CancellationToken ct)
    {
        _language = request.Culture;
        var id = request.ResourceId;

        var (scope, error) = await LoadScopeAsync(db, request.ScopeKind, id, ct).ConfigureAwait(false);
        if (scope is null) return new LoadResult(null, error);

        ct.ThrowIfCancellationRequested();

        var ordered = OrderHierarchy(scope.Floors, scope.Rooms, scope.Racks);
        var devices = await LoadDevicesWithPortsAsync(db, ordered.Racks, ct).ConfigureAwait(false);
        var reportRacks = BuildReportRacks(scope.Site, ordered, devices);

        ct.ThrowIfCancellationRequested();

        var furniture = request.IncludeFurniture ? await LoadFurnitureAsync(db, ordered.Floors, ct).ConfigureAwait(false) : (IReadOnlyList<ReportFurniture>)Array.Empty<ReportFurniture>();

        var scopePorts = devices.SelectMany(d => d.Ports).ToList();
        var traces = request.IncludePhysicalTraces
            ? await LoadTracesAsync(db, ordered.Racks, devices, scopePorts, ct).ConfigureAwait(false)
            : (IReadOnlyList<ReportTrace>)Array.Empty<ReportTrace>();

        IReadOnlyList<ReportVlan> vlans = Array.Empty<ReportVlan>();
        IReadOnlyList<ReportWlan> wlans = Array.Empty<ReportWlan>();
        if (request.IncludeVlanWlanSummary)
        {
            (vlans, wlans) = await LoadNetworksAsync(db, request.ScopeKind, id, ordered.Floors, devices, scopePorts, ct).ConfigureAwait(false);
        }

        var model = new PdfReportModel
        {
            Scope = request.ScopeKind,
            ResourceId = id,
            ResourceName = Clean(scope.ResourceName),
            HierarchyPath = ScopePath(request.ScopeKind, scope.Site, ordered.Floors, ordered.Rooms, ordered.Racks),
            GeneratedBy = Clean(generatedBy),
            GeneratedAtUtc = generatedAtUtc,
            Site = ToReportSite(scope.Site),
            Floors = ordered.Floors.Select(f => new ReportFloor(f.Id, f.SiteId, Clean(f.Name), f.Level)).ToList(),
            Rooms = ordered.Rooms.Select(r => new ReportRoom(r.Id, r.FloorId, Clean(r.Name), Clean(r.Category), r.IsDefault)).ToList(),
            Furniture = furniture,
            Racks = reportRacks,
            Traces = traces,
            Vlans = vlans,
            Wlans = wlans,
            Request = request,
        };

        return new LoadResult(model, null);
    }

    /// <summary>Mobiliario de las plantas del alcance, ordenado por (ZOrder, Id); medidas en metros según la escala de la planta.</summary>
    private static async Task<IReadOnlyList<ReportFurniture>> LoadFurnitureAsync(RackPulseDbContext db, IReadOnlyList<FloorEntity> floors, CancellationToken ct)
    {
        var ids = floors.Select(f => f.Id).ToList();
        if (ids.Count == 0) return Array.Empty<ReportFurniture>();
        var scale = floors.ToDictionary(f => f.Id, f => f.PxPerMeter > 0 ? f.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter);
        var rows = await db.Furniture.AsNoTracking().Where(x => ids.Contains(x.FloorId)).OrderBy(x => x.ZOrder).ThenBy(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(x => new ReportFurniture(x.Id, x.FloorId, x.RoomId, x.Kind, Clean(x.Label), x.WidthPx / scale[x.FloorId], x.DepthPx / scale[x.FloorId])).ToList();
    }

    // ───────────────────────────── Jerarquía ─────────────────────────────

    /// <summary>Recursos contenidos en el alcance (sin ordenar) y nombre del recurso principal.</summary>
    private sealed record ScopeHierarchy(
        SiteEntity? Site,
        List<FloorEntity> Floors,
        List<RoomEntity> Rooms,
        List<RackEntity> Racks,
        string ResourceName);

    /// <summary>Jerarquía en orden de presentación con índices por id.</summary>
    /// <param name="Floors">Plantas por nivel y nombre.</param>
    /// <param name="Rooms">Salas por planta, «por defecto» al final, orden y nombre.</param>
    /// <param name="Racks">Racks por planta, sala y nombre.</param>
    /// <param name="FloorById">Plantas por id.</param>
    /// <param name="RoomById">Salas por id.</param>
    internal sealed record OrderedHierarchy(
        List<FloorEntity> Floors,
        List<RoomEntity> Rooms,
        List<RackEntity> Racks,
        Dictionary<Guid, FloorEntity> FloorById,
        Dictionary<Guid, RoomEntity> RoomById);

    /// <summary>
    /// Carga el recurso del alcance (filtrado por organización) y lo que contiene. Un recurso inexistente o de otra
    /// organización devuelve el mensaje de error de negocio.
    /// </summary>
    private async Task<(ScopeHierarchy? Scope, string? Error)> LoadScopeAsync(
        RackPulseDbContext db,
        PdfReportScopeKind kind,
        Guid id,
        CancellationToken ct)
    {
        switch (kind)
        {
            case PdfReportScopeKind.Site:
                return OrMissing(await LoadSiteScopeAsync(db, id, ct).ConfigureAwait(false), "el local", id);
            case PdfReportScopeKind.Floor:
                return OrMissing(await LoadFloorScopeAsync(db, id, ct).ConfigureAwait(false), "la planta", id);
            case PdfReportScopeKind.Room:
                return OrMissing(await LoadRoomScopeAsync(db, id, ct).ConfigureAwait(false), "la sala", id);
            case PdfReportScopeKind.Rack:
                return OrMissing(await LoadRackScopeAsync(db, id, ct).ConfigureAwait(false), "el rack", id);
            default:
                return (null, $"Alcance de informe no soportado: {kind}.");
        }
    }

    private static (ScopeHierarchy? Scope, string? Error) OrMissing(ScopeHierarchy? scope, string what, Guid id)
        => scope is null ? (null, MissingMessage(what, id)) : (scope, null);

    private async Task<ScopeHierarchy?> LoadSiteScopeAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var site = await db.Sites.ForOrganization(_scope).FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
        if (site is null) return null;
        var floors = await db.Floors.Where(f => f.SiteId == id).ToListAsync(ct).ConfigureAwait(false);
        var floorIds = floors.Select(f => f.Id).ToList();
        var rooms = await db.Rooms.Where(r => floorIds.Contains(r.FloorId)).ToListAsync(ct).ConfigureAwait(false);
        var racks = await db.Racks.Where(r => r.FloorId != null && floorIds.Contains(r.FloorId.Value)).ToListAsync(ct).ConfigureAwait(false);
        return new ScopeHierarchy(site, floors, rooms, racks, site.Name);
    }

    private async Task<ScopeHierarchy?> LoadFloorScopeAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var floor = await db.Floors.ForOrganization(_scope).FirstOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false);
        if (floor is null) return null;
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == floor.SiteId, ct).ConfigureAwait(false);
        var rooms = await db.Rooms.Where(r => r.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        var racks = await db.Racks.Where(r => r.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
        return new ScopeHierarchy(site, new List<FloorEntity> { floor }, rooms, racks, floor.Name);
    }

    private async Task<ScopeHierarchy?> LoadRoomScopeAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var room = await db.Rooms.ForOrganization(_scope).FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        if (room is null) return null;
        var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == room.FloorId, ct).ConfigureAwait(false);
        var site = await LoadSiteOfFloorAsync(db, floor, ct).ConfigureAwait(false);
        var racks = await db.Racks.Where(r => r.RoomId == id).ToListAsync(ct).ConfigureAwait(false);
        return new ScopeHierarchy(site, ListOf(floor), new List<RoomEntity> { room }, racks, room.Name);
    }

    private async Task<ScopeHierarchy?> LoadRackScopeAsync(RackPulseDbContext db, Guid id, CancellationToken ct)
    {
        var rack = await db.Racks.ForOrganization(_scope).FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        if (rack is null) return null;
        var floor = rack.FloorId is { } fid ? await db.Floors.FirstOrDefaultAsync(f => f.Id == fid, ct).ConfigureAwait(false) : null;
        var room = rack.RoomId is { } rid ? await db.Rooms.FirstOrDefaultAsync(r => r.Id == rid, ct).ConfigureAwait(false) : null;
        var site = await LoadSiteOfFloorAsync(db, floor, ct).ConfigureAwait(false);
        return new ScopeHierarchy(site, ListOf(floor), ListOf(room), new List<RackEntity> { rack }, rack.Name);
    }

    private static async Task<SiteEntity?> LoadSiteOfFloorAsync(RackPulseDbContext db, FloorEntity? floor, CancellationToken ct)
        => floor is null ? null : await db.Sites.FirstOrDefaultAsync(s => s.Id == floor.SiteId, ct).ConfigureAwait(false);

    private static List<T> ListOf<T>(T? item)
        where T : class
        => item is null ? new List<T>() : new List<T> { item };

    private static string MissingMessage(string what, Guid id)
        => $"No se puede generar el informe: {what} solicitado no existe en la base de datos ({id}).";

    /// <summary>
    /// Orden de presentación estable: plantas por nivel, salas por planta/orden, racks por planta/sala/nombre.
    /// Lo que no pertenece a una planta o sala del alcance va al final.
    /// </summary>
    /// <param name="floors">Plantas del alcance.</param>
    /// <param name="rooms">Salas del alcance.</param>
    /// <param name="racks">Racks del alcance.</param>
    /// <returns>Jerarquía ordenada e indexada.</returns>
    internal static OrderedHierarchy OrderHierarchy(
        IEnumerable<FloorEntity> floors,
        IEnumerable<RoomEntity> rooms,
        IEnumerable<RackEntity> racks)
    {
        var orderedFloors = floors.OrderBy(f => f.Level).ThenBy(f => f.Name, StringComparer.CurrentCulture).ToList();
        var floorOrder = orderedFloors.Select((f, i) => (f.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var floorById = orderedFloors.ToDictionary(f => f.Id);
        var orderedRooms = rooms
            .OrderBy(r => floorOrder.GetValueOrDefault(r.FloorId, int.MaxValue))
            .ThenBy(r => r.IsDefault)
            .ThenBy(r => r.SortOrder)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ToList();
        var roomOrder = orderedRooms.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var roomById = orderedRooms.ToDictionary(r => r.Id);
        var orderedRacks = racks
            .OrderBy(r => r.FloorId is { } f ? floorOrder.GetValueOrDefault(f, int.MaxValue) : int.MaxValue)
            .ThenBy(r => r.RoomId is { } rm ? roomOrder.GetValueOrDefault(rm, int.MaxValue) : int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ToList();
        return new OrderedHierarchy(orderedFloors, orderedRooms, orderedRacks, floorById, roomById);
    }

    private static Task<List<DeviceEntity>> LoadDevicesWithPortsAsync(RackPulseDbContext db, List<RackEntity> racks, CancellationToken ct)
    {
        var rackIds = racks.Select(r => r.Id).ToList();
        return db.Devices
            .Where(d => rackIds.Contains(d.RackId))
            .Include(d => d.Ports)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Agrupa los equipos por rack (en el orden de <paramref name="hierarchy"/>) y los ordena de arriba abajo
    /// (U superior descendente, luego nombre).
    /// </summary>
    /// <param name="site">Local del alcance, o nulo.</param>
    /// <param name="hierarchy">Jerarquía ordenada.</param>
    /// <param name="devices">Equipos de los racks del alcance, con sus puertos.</param>
    /// <returns>Racks del informe.</returns>
    internal static List<ReportRack> BuildReportRacks(SiteEntity? site, OrderedHierarchy hierarchy, IEnumerable<DeviceEntity> devices)
    {
        var devicesByRack = devices.ToLookup(d => d.RackId);
        return hierarchy.Racks.Select(r => new ReportRack(
                r.Id,
                Clean(r.Name),
                Clean(r.Location),
                Math.Max(1, r.HeightU),
                r.FloorId,
                r.RoomId,
                RackPath(site, r, hierarchy.FloorById, hierarchy.RoomById),
                devicesByRack[r.Id]
                    .OrderByDescending(d => d.PositionU + Math.Max(1, d.HeightU) - 1)
                    .ThenBy(d => d.Name, StringComparer.CurrentCulture)
                    .Select(ToReportDevice)
                    .ToList()))
            .ToList();
    }

    private static ReportSite? ToReportSite(SiteEntity? site)
        => site is null
            ? null
            : new ReportSite(site.Id, Clean(site.Name), Clean(site.Address), Clean(site.City), Clean(site.Status),
                SiteCategoryCatalog.Normalize(site.Category));

    private static ReportDevice ToReportDevice(DeviceEntity d)
    {
        var ports = d.Ports;
        return new ReportDevice(
            d.Id,
            Clean(d.Name),
            d.Kind,
            Clean(d.Manufacturer),
            Clean(d.Model),
            NullIfBlank(d.SerialNumber),
            d.PurchaseDate,
            d.CommissionDate,
            Math.Max(1, d.PositionU),
            Math.Max(1, d.HeightU),
            d.PoeBudgetWatts,
            ports.Count(p => p.Face == RackFace.Front),
            ports.Count(p => p.Face == RackFace.Back),
            ports.Count(p => p.Face == RackFace.Front && p.State == PortLinkState.Up),
            ports.Count(p => p.Face == RackFace.Back && p.State == PortLinkState.Up),
            ports.Count(p => p.State != PortLinkState.Free),
            ports.Count(p => p.State == PortLinkState.Free),
            ports.Count(p => p.PoE),
            ports.Count(p => p.PoE && p.State == PortLinkState.Up));
    }

    private static string RackPath(SiteEntity? site, RackEntity rack, Dictionary<Guid, FloorEntity> floors, Dictionary<Guid, RoomEntity> rooms)
    {
        var parts = new List<string>();
        if (site is not null) parts.Add(Clean(site.Name));
        if (rack.FloorId is { } f && floors.TryGetValue(f, out var floor)) parts.Add(Clean(floor.Name));
        if (rack.RoomId is { } r && rooms.TryGetValue(r, out var room)) parts.Add(Clean(room.Name));
        if (parts.Count == 0) parts.Add(NotPlaced);
        parts.Add(Clean(rack.Name));
        return string.Join(" » ", parts);
    }

    private static string ScopePath(PdfReportScopeKind scope, SiteEntity? site, List<FloorEntity> floors, List<RoomEntity> rooms, List<RackEntity> racks)
    {
        var parts = new List<string>();
        if (site is not null) parts.Add(Clean(site.Name));
        if (scope is PdfReportScopeKind.Floor or PdfReportScopeKind.Room or PdfReportScopeKind.Rack && floors.Count == 1) parts.Add(Clean(floors[0].Name));
        if (scope is PdfReportScopeKind.Room or PdfReportScopeKind.Rack && rooms.Count == 1) parts.Add(Clean(rooms[0].Name));
        if (scope == PdfReportScopeKind.Rack && racks.Count == 1)
        {
            if (parts.Count == 0) parts.Add(NotPlaced);
            parts.Add(Clean(racks[0].Name));
        }

        return parts.Count == 0 ? "—" : string.Join(" » ", parts);
    }

    // ───────────────────────────── Trazas físicas ─────────────────────────────

    private async Task<IReadOnlyList<ReportTrace>> LoadTracesAsync(
        RackPulseDbContext db,
        List<RackEntity> racks,
        List<DeviceEntity> scopeDevices,
        List<PortEntity> scopePorts,
        CancellationToken ct)
    {
        if (scopePorts.Count == 0) return Array.Empty<ReportTrace>();

        var context = await LoadTraceContextAsync(db, scopePorts, ct).ConfigureAwait(false);
        var graphTraces = await LoadGraphTracesAsync(racks, ct).ConfigureAwait(false);
        Func<EndpointKind, string> kindLabel = EndpointKindLabel;

        var rows = new List<TraceRow>();
        foreach (var device in scopeDevices)
        {
            foreach (var port in device.Ports.OrderBy(p => p.Face).ThenBy(p => p.Number))
            {
                if (TryBuildTraceRow(context, graphTraces, device, port, kindLabel) is { } row) rows.Add(row);
            }
        }

        return SortTraceRows(rows);
    }

    /// <summary>
    /// Carga los catálogos que necesita la deducción de trazas: nombres de rack, equipos, conexiones (indexadas),
    /// rosetas, equipos finales, y los puertos del alcance más todos los puertos de los equipos al otro lado de un
    /// latiguillo (para resolver el puerto trasero N del patch panel aunque esté en otro rack).
    /// </summary>
    private static async Task<TraceContext> LoadTraceContextAsync(RackPulseDbContext db, List<PortEntity> scopePorts, CancellationToken ct)
    {
        var rackNames = await db.Racks.Select(r => new { r.Id, r.Name }).ToDictionaryAsync(r => r.Id, r => r.Name, ct).ConfigureAwait(false);
        var deviceInfo = await db.Devices
            .Select(d => new DeviceLite(d.Id, d.Name, d.Kind, d.RackId, d.PositionU))
            .ToDictionaryAsync(d => d.Id, ct)
            .ConfigureAwait(false);
        var connections = await db.Connections.ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets.ToDictionaryAsync(o => o.Id, ct).ConfigureAwait(false);
        var endpoints = await db.Endpoints.ToDictionaryAsync(e => e.Id, ct).ConfigureAwait(false);

        var portsById = scopePorts.ToDictionary(p => p.Id);
        var scopePortIds = portsById.Keys.ToHashSet();
        var peerIds = FindPeerPortIds(connections, portsById);
        if (peerIds.Count > 0)
        {
            var peerDeviceIds = await db.Ports.Where(p => peerIds.Contains(p.Id)).Select(p => p.DeviceId).Distinct().ToListAsync(ct).ConfigureAwait(false);
            var extra = await db.Ports.Where(p => peerDeviceIds.Contains(p.DeviceId)).ToListAsync(ct).ConfigureAwait(false);
            foreach (var p in extra) portsById.TryAdd(p.Id, p);
        }

        return new TraceContext(
            rackNames,
            deviceInfo,
            outlets,
            endpoints,
            portsById,
            scopePortIds,
            portsById.Values.ToLookup(p => p.DeviceId),
            IndexConnections(connections));
    }

    /// <summary>Puertos en el otro extremo de un latiguillo que no están en <paramref name="portsById"/>.</summary>
    /// <param name="connections">Conexiones.</param>
    /// <param name="portsById">Puertos ya conocidos.</param>
    /// <returns>Ids distintos, en orden de aparición.</returns>
    internal static List<Guid> FindPeerPortIds(IEnumerable<ConnectionEntity> connections, IReadOnlyDictionary<Guid, PortEntity> portsById)
        => connections
            .Where(c => c.Kind == ConnectionKind.PatchCable)
            .SelectMany(c => new[] { c.FromPortId, c.ToPortId })
            .Where(p => p is { } v && !portsById.ContainsKey(v))
            .Select(p => p!.Value)
            .Distinct()
            .ToList();

    /// <summary>
    /// Indexa las conexiones: latiguillo por puerto (ambos extremos), cableado estructurado por puerto de origen y
    /// conexión de usuario por roseta. Ante duplicados gana la primera.
    /// </summary>
    /// <param name="connections">Conexiones.</param>
    /// <returns>Índice.</returns>
    internal static CableIndex IndexConnections(IEnumerable<ConnectionEntity> connections)
    {
        var index = new CableIndex();
        foreach (var c in connections)
        {
            switch (c.Kind)
            {
                case ConnectionKind.PatchCable:
                    if (c.FromPortId is { } a) index.PatchByPort.TryAdd(a, c);
                    if (c.ToPortId is { } b) index.PatchByPort.TryAdd(b, c);
                    break;
                case ConnectionKind.StructuredCabling:
                    if (c.FromPortId is { } s) index.StructuredByPort.TryAdd(s, c);
                    break;
                case ConnectionKind.UserDrop:
                    if (c.FromOutletId is { } o) index.DropByOutlet.TryAdd(o, c);
                    break;
            }
        }

        return index;
    }

    /// <summary>Trazas del motor en memoria (mismas que ve la UI), por rack. Un fallo del motor no aborta el informe.</summary>
    private async Task<Dictionary<Guid, PortTraceDto>> LoadGraphTracesAsync(List<RackEntity> racks, CancellationToken ct)
    {
        var graphTraces = new Dictionary<Guid, PortTraceDto>();
        if (_graph is null) return graphTraces;

        foreach (var rack in racks)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var map = await _graph.GetPortTracesForRackAsync(new RackId(rack.Id), ct).ConfigureAwait(false);
                foreach (var (portId, trace) in map) graphTraces[portId.Value] = trace;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // El informe sigue con las trazas deducidas de las conexiones.
            }
        }

        return graphTraces;
    }

    /// <summary>Fila de traza de un puerto, o nulo si el puerto no aporta traza al informe.</summary>
    private TraceRow? TryBuildTraceRow(
        TraceContext context,
        Dictionary<Guid, PortTraceDto> graphTraces,
        DeviceEntity device,
        PortEntity port,
        Func<EndpointKind, string> kindLabel)
    {
        var isPanel = device.Kind == DeviceKind.PatchPanel;
        Chain chain;
        if (isPanel)
        {
            if (BuildPanelChain(port, context, kindLabel) is not { } panelChain) return null;
            chain = panelChain;
        }
        else if (context.Cables.PatchByPort.TryGetValue(port.Id, out var patch))
        {
            chain = BuildPatchedChain(port, patch, context, kindLabel);
        }
        else if (graphTraces.TryGetValue(port.Id, out var only) && only.Hops.Count >= 2)
        {
            chain = new Chain();
        }
        else
        {
            return null;
        }

        var graph = isPanel ? null : graphTraces.GetValueOrDefault(port.Id);
        var (route, destination) = DescribeRoute(graph, chain);
        return new TraceRow(
            BuildReportTrace(context.RackNames, device, port, route, destination, chain, graph),
            context.RackNames.GetValueOrDefault(device.RackId, string.Empty),
            device.PositionU,
            port.Number);
    }

    /// <summary>
    /// Paneles: solo los puertos con cableado estructurado. Si su frontal lleva latiguillo a un equipo del propio
    /// alcance, la traza ya sale desde ese equipo activo y no se duplica (devuelve nulo).
    /// </summary>
    /// <param name="port">Puerto del panel.</param>
    /// <param name="context">Catálogos de la deducción.</param>
    /// <param name="kindLabel">Etiqueta localizada del tipo de equipo final.</param>
    /// <returns>Cadena deducida, o nulo si el puerto no genera fila.</returns>
    internal static Chain? BuildPanelChain(PortEntity port, TraceContext context, Func<EndpointKind, string> kindLabel)
    {
        var cables = context.Cables;
        if (!cables.StructuredByPort.ContainsKey(port.Id)) return null;

        var chain = new Chain();
        var front = FrontOf(port, context.PortsByDevice);
        if (front is not null && cables.PatchByPort.TryGetValue(front.Id, out var frontPatch))
        {
            var activeId = frontPatch.FromPortId == front.Id ? frontPatch.ToPortId : frontPatch.FromPortId;
            if (activeId is { } aid && context.ScopePortIds.Contains(aid)) return null;
            chain.Add(frontPatch);
            if (activeId is { } extId && context.PortsById.TryGetValue(extId, out var extPort) && context.DeviceInfo.TryGetValue(extPort.DeviceId, out var extDev))
            {
                chain.Route.Add($"Latiguillo desde {Clean(extDev.Name)} · Puerto {extPort.Number}");
            }
        }

        FollowStructured(port, cables, context.Outlets, context.Endpoints, chain, kindLabel);
        return chain;
    }

    /// <summary>
    /// Puerto activo con latiguillo: el otro extremo es un equipo (destino) o un panel (se sigue su cableado
    /// estructurado desde la regleta trasera o, en su defecto, desde el propio puerto).
    /// </summary>
    /// <param name="port">Puerto activo.</param>
    /// <param name="patch">Su latiguillo.</param>
    /// <param name="context">Catálogos de la deducción.</param>
    /// <param name="kindLabel">Etiqueta localizada del tipo de equipo final.</param>
    /// <returns>Cadena deducida.</returns>
    internal static Chain BuildPatchedChain(PortEntity port, ConnectionEntity patch, TraceContext context, Func<EndpointKind, string> kindLabel)
    {
        var chain = new Chain();
        chain.Add(patch);
        var peerId = patch.FromPortId == port.Id ? patch.ToPortId : patch.FromPortId;
        if (peerId is not { } pid || !context.PortsById.TryGetValue(pid, out var peer) || !context.DeviceInfo.TryGetValue(peer.DeviceId, out var peerDev))
        {
            chain.Destination = "Extremo no documentado";
            return chain;
        }

        var peerLabel = $"{Clean(peerDev.Name)} · Puerto {peer.Number} ({Clean(context.RackNames.GetValueOrDefault(peerDev.RackId, "?"))})";
        if (peerDev.Kind != DeviceKind.PatchPanel)
        {
            chain.Destination = peerLabel;
            return chain;
        }

        chain.Route.Add(peerLabel);
        var back = BackOf(peer, context.PortsByDevice) ?? peer;
        if (!FollowStructured(back, context.Cables, context.Outlets, context.Endpoints, chain, kindLabel)
            && !(back.Id != peer.Id && FollowStructured(peer, context.Cables, context.Outlets, context.Endpoints, chain, kindLabel)))
        {
            chain.Destination = "Patch panel sin cableado estructurado";
        }

        return chain;
    }

    /// <summary>
    /// Sigue el cableado estructurado de un puerto de panel hasta la roseta y, si la hay, su equipo final.
    /// </summary>
    /// <param name="panelPort">Puerto (regleta) del panel.</param>
    /// <param name="cables">Conexiones indexadas.</param>
    /// <param name="outlets">Rosetas por id.</param>
    /// <param name="endpoints">Equipos finales por id.</param>
    /// <param name="chain">Cadena a completar (conexiones, ruta y destino).</param>
    /// <param name="kindLabel">Etiqueta localizada del tipo de equipo final.</param>
    /// <returns><c>true</c> si el puerto tiene cableado estructurado.</returns>
    internal static bool FollowStructured(
        PortEntity panelPort,
        CableIndex cables,
        IReadOnlyDictionary<Guid, OutletEntity> outlets,
        IReadOnlyDictionary<Guid, EndpointEntity> endpoints,
        Chain chain,
        Func<EndpointKind, string> kindLabel)
    {
        if (!cables.StructuredByPort.TryGetValue(panelPort.Id, out var sc)) return false;
        chain.Add(sc);
        if (sc.ToOutletId is not { } outletId || !outlets.TryGetValue(outletId, out var outlet))
        {
            chain.Destination = "Roseta no documentada";
            return true;
        }

        var outletLabel = string.IsNullOrWhiteSpace(outlet.Location) ? $"Roseta {Clean(outlet.Code)}" : $"Roseta {Clean(outlet.Code)} ({Clean(outlet.Location)})";
        if (cables.DropByOutlet.TryGetValue(outlet.Id, out var drop) && drop.ToEndpointId is { } eid && endpoints.TryGetValue(eid, out var endpoint))
        {
            chain.Add(drop);
            chain.Route.Add(outletLabel);
            chain.Destination = $"{Clean(endpoint.Name)} ({kindLabel(endpoint.Kind)})";
        }
        else
        {
            chain.Destination = outletLabel;
        }

        return true;
    }

    /// <summary>Ruta y destino: los del motor si trae al menos dos saltos; si no, los deducidos de las conexiones.</summary>
    private (string Route, string Destination) DescribeRoute(PortTraceDto? graph, Chain chain)
    {
        if (graph is not null && graph.Hops.Count >= 2)
        {
            var route = graph.Hops.Count > 2
                ? string.Join(" » ", graph.Hops.Skip(1).Take(graph.Hops.Count - 2).Select(HopText))
                : "Directo";
            return (route, HopText(graph.Hops[^1]));
        }

        return (chain.Route.Count == 0 ? "Directo" : string.Join(" » ", chain.Route), chain.Destination ?? "—");
    }

    /// <summary>Fila del informe: medio (categorías del cable o tipo de puerto), longitud total, VLAN y avería.</summary>
    /// <param name="rackNames">Nombres de rack por id.</param>
    /// <param name="device">Equipo de origen.</param>
    /// <param name="port">Puerto de origen.</param>
    /// <param name="route">Ruta ya resuelta.</param>
    /// <param name="destination">Destino ya resuelto.</param>
    /// <param name="chain">Cadena deducida.</param>
    /// <param name="graph">Traza del motor, o nulo.</param>
    /// <returns>Fila.</returns>
    internal static ReportTrace BuildReportTrace(
        IReadOnlyDictionary<Guid, string> rackNames,
        DeviceEntity device,
        PortEntity port,
        string route,
        string destination,
        Chain chain,
        PortTraceDto? graph)
    {
        var categories = chain.Connections.Select(c => c.Category).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).Distinct().ToList();
        var lengths = chain.Connections.Where(c => c.LengthM is > 0).Select(c => c.LengthM!.Value).ToList();
        var medium = categories.Count > 0 ? string.Join(" / ", categories) : (port.Medium == PortMedium.SfpPlus ? "SFP+" : "RJ45");
        var faceLabel = port.Face == RackFace.Back ? " (T)" : string.Empty;
        var portLabel = string.IsNullOrWhiteSpace(port.Label) ? $"Puerto {port.Number}{faceLabel}" : $"Puerto {port.Number}{faceLabel} · {Clean(port.Label)}";

        return new ReportTrace(
            Clean(rackNames.GetValueOrDefault(device.RackId, "?")),
            Clean(device.Name),
            portLabel,
            route,
            destination,
            medium,
            lengths.Count > 0 ? lengths.Sum() : null,
            string.IsNullOrWhiteSpace(port.VlanLabel) ? "—" : Clean(port.VlanLabel),
            port.State,
            graph?.Completeness,
            chain.Connections.Any(c => c.Status == ConnectionStatus.Faulty));
    }

    /// <summary>Orden de las trazas: rack (cultura actual), U descendente, equipo y número de puerto.</summary>
    /// <param name="rows">Filas con su clave de orden.</param>
    /// <returns>Trazas ordenadas.</returns>
    internal static List<ReportTrace> SortTraceRows(IEnumerable<TraceRow> rows)
        => rows
            .OrderBy(r => r.Rack, StringComparer.CurrentCulture)
            .ThenByDescending(r => r.U)
            .ThenBy(r => r.Row.OriginDevice, StringComparer.CurrentCulture)
            .ThenBy(r => r.Number)
            .Select(r => r.Row)
            .ToList();

    private static PortEntity? BackOf(PortEntity panelPort, ILookup<Guid, PortEntity> portsByDevice)
        => panelPort.Face == RackFace.Back
            ? panelPort
            : portsByDevice[panelPort.DeviceId].FirstOrDefault(p => p.Face == RackFace.Back && p.Number == panelPort.Number);

    private static PortEntity? FrontOf(PortEntity panelPort, ILookup<Guid, PortEntity> portsByDevice)
        => panelPort.Face == RackFace.Front
            ? panelPort
            : portsByDevice[panelPort.DeviceId].FirstOrDefault(p => p.Face == RackFace.Front && p.Number == panelPort.Number);

    private string HopText(TraceHopDto hop)
    {
        if (string.IsNullOrWhiteSpace(hop.Subtitle)) return Clean(hop.Title);
        // ORC-236: el salto de equipo final trae la etiqueta española del catálogo; se traduce al idioma del informe.
        var subtitle = hop.Kind == TraceHopKind.Endpoint && EndpointKindCatalog.FromLabel(hop.Subtitle) is { } kind
            ? EndpointKindLabel(kind)
            : hop.Subtitle;
        return $"{Clean(hop.Title)} ({Clean(subtitle)})";
    }

    // ORC-236: etiqueta localizada desde el catálogo único (ReportTextProvider «Pdf_EndpointKind_*»).
    private string EndpointKindLabel(EndpointKind kind)
        => ReportTextProvider.Default.Get(EndpointKindCatalog.Get(kind).PdfTextKey, _language);

    /// <summary>Cadena física deducida de las conexiones: cables recorridos, ruta intermedia y destino.</summary>
    internal sealed class Chain
    {
        public List<ConnectionEntity> Connections { get; } = new();

        public List<string> Route { get; } = new();

        public string? Destination { get; set; }

        public void Add(ConnectionEntity c) => Connections.Add(c);
    }

    /// <summary>Conexiones indexadas para la deducción de trazas.</summary>
    internal sealed class CableIndex
    {
        public Dictionary<Guid, ConnectionEntity> PatchByPort { get; } = new();

        public Dictionary<Guid, ConnectionEntity> StructuredByPort { get; } = new();

        public Dictionary<Guid, ConnectionEntity> DropByOutlet { get; } = new();
    }

    /// <summary>Catálogos en memoria que necesita la deducción de trazas.</summary>
    /// <param name="RackNames">Nombres de rack por id.</param>
    /// <param name="DeviceInfo">Equipos (datos mínimos) por id.</param>
    /// <param name="Outlets">Rosetas por id.</param>
    /// <param name="Endpoints">Equipos finales por id.</param>
    /// <param name="PortsById">Puertos del alcance y de los equipos al otro lado de un latiguillo.</param>
    /// <param name="ScopePortIds">Puertos del propio alcance.</param>
    /// <param name="PortsByDevice">Puertos de <paramref name="PortsById"/> agrupados por equipo.</param>
    /// <param name="Cables">Conexiones indexadas.</param>
    internal sealed record TraceContext(
        Dictionary<Guid, string> RackNames,
        Dictionary<Guid, DeviceLite> DeviceInfo,
        Dictionary<Guid, OutletEntity> Outlets,
        Dictionary<Guid, EndpointEntity> Endpoints,
        Dictionary<Guid, PortEntity> PortsById,
        HashSet<Guid> ScopePortIds,
        ILookup<Guid, PortEntity> PortsByDevice,
        CableIndex Cables);

    /// <summary>Fila de traza con su clave de orden.</summary>
    /// <param name="Row">Fila.</param>
    /// <param name="Rack">Nombre del rack (sin limpiar) para ordenar.</param>
    /// <param name="U">Posición U del equipo.</param>
    /// <param name="Number">Número de puerto.</param>
    internal readonly record struct TraceRow(ReportTrace Row, string Rack, int U, int Number);

    /// <summary>Datos mínimos de un equipo.</summary>
    /// <param name="Id">Id.</param>
    /// <param name="Name">Nombre.</param>
    /// <param name="Kind">Tipo.</param>
    /// <param name="RackId">Rack.</param>
    /// <param name="PositionU">U inferior.</param>
    internal sealed record DeviceLite(Guid Id, string Name, DeviceKind Kind, Guid RackId, int PositionU);

    // ───────────────────────────── VLAN / WLAN ─────────────────────────────

    private static async Task<(IReadOnlyList<ReportVlan>, IReadOnlyList<ReportWlan>)> LoadNetworksAsync(
        RackPulseDbContext db,
        PdfReportScopeKind scope,
        Guid resourceId,
        List<FloorEntity> floors,
        List<DeviceEntity> devices,
        List<PortEntity> scopePorts,
        CancellationToken ct)
    {
        var networks = await db.Networks.ToListAsync(ct).ConfigureAwait(false);
        if (networks.Count == 0) return (Array.Empty<ReportVlan>(), Array.Empty<ReportWlan>());
        var wlans = await db.Wlans.ToListAsync(ct).ConfigureAwait(false);

        var assignments = await LoadScopedAssignmentsAsync(db, scope, resourceId, floors, scopePorts, ct).ConfigureAwait(false);
        var usage = ComputeNetworkUsage(networks, devices, scopePorts, assignments);
        var vlans = BuildVlans(networks, usage);
        var reportWlans = BuildWlans(wlans, networks, vlans, assignments);
        return (vlans, reportWlans);
    }

    /// <summary>
    /// Asignaciones de las plantas del alcance; en un rack, solo las de sus puertos; en una sala, las de sus puertos
    /// o sus rosetas.
    /// </summary>
    private static async Task<List<PortAssignmentEntity>> LoadScopedAssignmentsAsync(
        RackPulseDbContext db,
        PdfReportScopeKind scope,
        Guid resourceId,
        List<FloorEntity> floors,
        List<PortEntity> scopePorts,
        CancellationToken ct)
    {
        var floorIds = floors.Select(f => f.Id).ToList();
        var assignments = floorIds.Count == 0
            ? new List<PortAssignmentEntity>()
            : await db.PortAssignments.Where(a => floorIds.Contains(a.FloorId)).ToListAsync(ct).ConfigureAwait(false);

        var scopePortIds = scopePorts.Select(p => p.Id).ToHashSet();
        if (scope == PdfReportScopeKind.Rack)
        {
            return assignments.Where(a => a.PortId is { } p && scopePortIds.Contains(p)).ToList();
        }

        if (scope == PdfReportScopeKind.Room)
        {
            var roomOutletIds = (await db.Outlets.Where(o => o.RoomId == resourceId).Select(o => o.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
            return assignments
                .Where(a => (a.PortId is { } p && scopePortIds.Contains(p)) || (a.OutletId is { } o && roomOutletIds.Contains(o)))
                .ToList();
        }

        return assignments;
    }

    /// <summary>Uso de cada red en el alcance: puertos y equipos que la llevan y número de asignaciones.</summary>
    internal sealed class NetworkUsage
    {
        public Dictionary<Guid, HashSet<Guid>> Ports { get; } = new();

        public Dictionary<Guid, HashSet<Guid>> Devices { get; } = new();

        public Dictionary<Guid, int> Assigned { get; } = new();

        /// <summary>Registra la red (aunque no haya puerto) y, si lo hay, el puerto y su equipo.</summary>
        internal void Touch(Guid netId, Guid? portId, IReadOnlyDictionary<Guid, Guid> deviceOfPort)
        {
            if (!Ports.ContainsKey(netId))
            {
                Ports[netId] = new HashSet<Guid>();
                Devices[netId] = new HashSet<Guid>();
            }

            if (portId is { } p)
            {
                Ports[netId].Add(p);
                if (deviceOfPort.TryGetValue(p, out var d)) Devices[netId].Add(d);
            }
        }
    }

    /// <summary>
    /// Asocia redes al alcance: por la etiqueta VLAN de cada puerto (número de VLAN o nombre de red) y por las
    /// asignaciones explícitas.
    /// </summary>
    /// <param name="networks">Redes.</param>
    /// <param name="devices">Equipos del alcance con sus puertos.</param>
    /// <param name="scopePorts">Puertos del alcance.</param>
    /// <param name="assignments">Asignaciones ya filtradas por alcance.</param>
    /// <returns>Uso por red.</returns>
    internal static NetworkUsage ComputeNetworkUsage(
        IReadOnlyCollection<NetworkEntity> networks,
        IEnumerable<DeviceEntity> devices,
        IEnumerable<PortEntity> scopePorts,
        IEnumerable<PortAssignmentEntity> assignments)
    {
        var byTag = networks.Where(n => n.VlanTag is not null).GroupBy(n => n.VlanTag!.Value).ToDictionary(g => g.Key, g => g.First());
        var byName = networks.GroupBy(n => n.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var deviceOfPort = devices.SelectMany(d => d.Ports.Select(p => (p.Id, d.Id))).ToDictionary(x => x.Item1, x => x.Item2);

        var usage = new NetworkUsage();
        foreach (var port in scopePorts)
        {
            if (string.IsNullOrWhiteSpace(port.VlanLabel)) continue;
            var net = ResolveNetwork(port.VlanLabel, byTag, byName);
            if (net is not null) usage.Touch(net.Id, port.Id, deviceOfPort);
        }

        foreach (var a in assignments)
        {
            usage.Touch(a.NetworkId, a.PortId, deviceOfPort);
            usage.Assigned[a.NetworkId] = usage.Assigned.GetValueOrDefault(a.NetworkId) + 1;
        }

        return usage;
    }

    /// <summary>VLAN asociadas al alcance, por número de VLAN y orden.</summary>
    /// <param name="networks">Redes.</param>
    /// <param name="usage">Uso por red.</param>
    /// <returns>Filas de VLAN.</returns>
    internal static List<ReportVlan> BuildVlans(IEnumerable<NetworkEntity> networks, NetworkUsage usage)
        => networks
            .Where(n => usage.Ports.ContainsKey(n.Id))
            .OrderBy(n => n.VlanTag ?? 0)
            .ThenBy(n => n.SortOrder)
            .Select(n => new ReportVlan(
                n.Id,
                n.Kind,
                n.VlanTag,
                Clean(n.Name),
                Clean(n.Cidr),
                NullIfBlank(n.Gateway),
                NullIfBlank(n.Description),
                usage.Ports[n.Id].Count,
                usage.Devices[n.Id].Count,
                usage.Assigned.GetValueOrDefault(n.Id)))
            .ToList();

    /// <summary>WLAN de las VLAN asociadas, por orden y SSID, con su número de asignaciones inalámbricas.</summary>
    /// <param name="wlans">WLAN.</param>
    /// <param name="networks">Redes.</param>
    /// <param name="vlans">VLAN asociadas.</param>
    /// <param name="assignments">Asignaciones ya filtradas por alcance.</param>
    /// <returns>Filas de WLAN.</returns>
    internal static List<ReportWlan> BuildWlans(
        IEnumerable<WlanEntity> wlans,
        IEnumerable<NetworkEntity> networks,
        IEnumerable<ReportVlan> vlans,
        IEnumerable<PortAssignmentEntity> assignments)
    {
        var associated = vlans.Select(v => v.Id).ToHashSet();
        var netById = networks.ToDictionary(n => n.Id);
        var wireless = assignments.Where(a => a.IsWireless).GroupBy(a => a.NetworkId).ToDictionary(g => g.Key, g => g.Count());
        return wlans
            .Where(w => associated.Contains(w.NetworkId))
            .OrderBy(w => w.SortOrder)
            .ThenBy(w => w.Ssid, StringComparer.CurrentCulture)
            .Select(w => new ReportWlan(
                w.Id,
                Clean(w.Ssid),
                w.Band,
                w.Security,
                netById.TryGetValue(w.NetworkId, out var n) ? Clean(n.Name) : "—",
                netById.TryGetValue(w.NetworkId, out var n2) ? n2.VlanTag : null,
                w.Hidden,
                wireless.GetValueOrDefault(w.NetworkId)))
            .ToList();
    }

    private static NetworkEntity? ResolveNetwork(string label, Dictionary<int, NetworkEntity> byTag, Dictionary<string, NetworkEntity> byName)
    {
        var m = VlanTagRegex().Match(label);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var tag) && byTag.TryGetValue(tag, out var net)) return net;
        return byName.GetValueOrDefault(label.Trim());
    }

    [GeneratedRegex(@"(\d{1,4})", RegexOptions.CultureInvariant)]
    private static partial Regex VlanTagRegex();

    // ───────────────────────────── Texto ─────────────────────────────

    /// <summary>Texto seguro para el PDF: sin controles, recortado y con «—» si queda vacío.</summary>
    /// <param name="value">Texto.</param>
    /// <returns>Texto limpio.</returns>
    internal static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";
        var chars = value.Where(c => !char.IsControl(c) || c == ' ').ToArray();
        var text = new string(chars).Trim();
        return text.Length == 0 ? "—" : text;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : Clean(value);
}
