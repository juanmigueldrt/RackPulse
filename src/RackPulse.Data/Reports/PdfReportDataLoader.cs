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
        SiteEntity? site = null;
        List<FloorEntity> floors;
        List<RoomEntity> rooms;
        List<RackEntity> racks;
        string resourceName;

        switch (request.ScopeKind)
        {
            case PdfReportScopeKind.Site:
            {
                site = await db.Sites.ForOrganization(_scope).FirstOrDefaultAsync(s => s.Id == id, ct).ConfigureAwait(false);
                if (site is null) return Missing("el local", id);
                floors = await db.Floors.Where(f => f.SiteId == id).ToListAsync(ct).ConfigureAwait(false);
                var floorIds = floors.Select(f => f.Id).ToList();
                rooms = await db.Rooms.Where(r => floorIds.Contains(r.FloorId)).ToListAsync(ct).ConfigureAwait(false);
                racks = await db.Racks.Where(r => r.FloorId != null && floorIds.Contains(r.FloorId.Value)).ToListAsync(ct).ConfigureAwait(false);
                resourceName = site.Name;
                break;
            }

            case PdfReportScopeKind.Floor:
            {
                var floor = await db.Floors.ForOrganization(_scope).FirstOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false);
                if (floor is null) return Missing("la planta", id);
                site = await db.Sites.FirstOrDefaultAsync(s => s.Id == floor.SiteId, ct).ConfigureAwait(false);
                floors = new List<FloorEntity> { floor };
                rooms = await db.Rooms.Where(r => r.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
                racks = await db.Racks.Where(r => r.FloorId == id).ToListAsync(ct).ConfigureAwait(false);
                resourceName = floor.Name;
                break;
            }

            case PdfReportScopeKind.Room:
            {
                var room = await db.Rooms.ForOrganization(_scope).FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
                if (room is null) return Missing("la sala", id);
                var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == room.FloorId, ct).ConfigureAwait(false);
                site = floor is null ? null : await db.Sites.FirstOrDefaultAsync(s => s.Id == floor.SiteId, ct).ConfigureAwait(false);
                floors = floor is null ? new List<FloorEntity>() : new List<FloorEntity> { floor };
                rooms = new List<RoomEntity> { room };
                racks = await db.Racks.Where(r => r.RoomId == id).ToListAsync(ct).ConfigureAwait(false);
                resourceName = room.Name;
                break;
            }

            case PdfReportScopeKind.Rack:
            {
                var rack = await db.Racks.ForOrganization(_scope).FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
                if (rack is null) return Missing("el rack", id);
                var floor = rack.FloorId is { } fid ? await db.Floors.FirstOrDefaultAsync(f => f.Id == fid, ct).ConfigureAwait(false) : null;
                var room = rack.RoomId is { } rid ? await db.Rooms.FirstOrDefaultAsync(r => r.Id == rid, ct).ConfigureAwait(false) : null;
                site = floor is null ? null : await db.Sites.FirstOrDefaultAsync(s => s.Id == floor.SiteId, ct).ConfigureAwait(false);
                floors = floor is null ? new List<FloorEntity>() : new List<FloorEntity> { floor };
                rooms = room is null ? new List<RoomEntity>() : new List<RoomEntity> { room };
                racks = new List<RackEntity> { rack };
                resourceName = rack.Name;
                break;
            }

            default:
                return new LoadResult(null, $"Alcance de informe no soportado: {request.ScopeKind}.");
        }

        ct.ThrowIfCancellationRequested();

        // Orden de presentación estable: plantas por nivel, salas por planta/orden, racks por planta/sala/nombre.
        floors = floors.OrderBy(f => f.Level).ThenBy(f => f.Name, StringComparer.CurrentCulture).ToList();
        var floorOrder = floors.Select((f, i) => (f.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var floorById = floors.ToDictionary(f => f.Id);
        rooms = rooms
            .OrderBy(r => floorOrder.GetValueOrDefault(r.FloorId, int.MaxValue))
            .ThenBy(r => r.IsDefault)
            .ThenBy(r => r.SortOrder)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ToList();
        var roomOrder = rooms.Select((r, i) => (r.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var roomById = rooms.ToDictionary(r => r.Id);
        racks = racks
            .OrderBy(r => r.FloorId is { } f ? floorOrder.GetValueOrDefault(f, int.MaxValue) : int.MaxValue)
            .ThenBy(r => r.RoomId is { } rm ? roomOrder.GetValueOrDefault(rm, int.MaxValue) : int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.CurrentCulture)
            .ToList();

        var rackIds = racks.Select(r => r.Id).ToList();
        var devices = await db.Devices
            .Where(d => rackIds.Contains(d.RackId))
            .Include(d => d.Ports)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var devicesByRack = devices.ToLookup(d => d.RackId);
        var reportRacks = racks.Select(r => new ReportRack(
                r.Id,
                Clean(r.Name),
                Clean(r.Location),
                Math.Max(1, r.HeightU),
                r.FloorId,
                r.RoomId,
                RackPath(site, r, floorById, roomById),
                devicesByRack[r.Id]
                    .OrderByDescending(d => d.PositionU + Math.Max(1, d.HeightU) - 1)
                    .ThenBy(d => d.Name, StringComparer.CurrentCulture)
                    .Select(ToReportDevice)
                    .ToList()))
            .ToList();

        ct.ThrowIfCancellationRequested();

        var scopePorts = devices.SelectMany(d => d.Ports).ToList();
        var traces = request.IncludePhysicalTraces
            ? await LoadTracesAsync(db, racks, devices, scopePorts, ct).ConfigureAwait(false)
            : (IReadOnlyList<ReportTrace>)Array.Empty<ReportTrace>();

        IReadOnlyList<ReportVlan> vlans = Array.Empty<ReportVlan>();
        IReadOnlyList<ReportWlan> wlans = Array.Empty<ReportWlan>();
        if (request.IncludeVlanWlanSummary)
        {
            (vlans, wlans) = await LoadNetworksAsync(db, request.ScopeKind, id, floors, devices, scopePorts, ct).ConfigureAwait(false);
        }

        var model = new PdfReportModel
        {
            Scope = request.ScopeKind,
            ResourceId = id,
            ResourceName = Clean(resourceName),
            HierarchyPath = ScopePath(request.ScopeKind, site, floors, rooms, racks),
            GeneratedBy = Clean(generatedBy),
            GeneratedAtUtc = generatedAtUtc,
            Site = site is null ? null : new ReportSite(site.Id, Clean(site.Name), Clean(site.Address), Clean(site.City), Clean(site.Status),
                SiteCategoryCatalog.Normalize(site.Category)),
            Floors = floors.Select(f => new ReportFloor(f.Id, f.SiteId, Clean(f.Name), f.Level)).ToList(),
            Rooms = rooms.Select(r => new ReportRoom(r.Id, r.FloorId, Clean(r.Name), Clean(r.Category), r.IsDefault)).ToList(),
            Racks = reportRacks,
            Traces = traces,
            Vlans = vlans,
            Wlans = wlans,
            Request = request,
        };

        return new LoadResult(model, null);
    }

    // ───────────────────────────── Jerarquía ─────────────────────────────

    private static LoadResult Missing(string what, Guid id)
        => new(null, $"No se puede generar el informe: {what} solicitado no existe en la base de datos ({id}).");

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

        var rackNames = await db.Racks.Select(r => new { r.Id, r.Name }).ToDictionaryAsync(r => r.Id, r => r.Name, ct).ConfigureAwait(false);
        var deviceInfo = await db.Devices
            .Select(d => new DeviceLite(d.Id, d.Name, d.Kind, d.RackId, d.PositionU))
            .ToDictionaryAsync(d => d.Id, ct)
            .ConfigureAwait(false);
        var connections = await db.Connections.ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets.ToDictionaryAsync(o => o.Id, ct).ConfigureAwait(false);
        var endpoints = await db.Endpoints.ToDictionaryAsync(e => e.Id, ct).ConfigureAwait(false);

        // Puertos del alcance + todos los puertos de los equipos al otro lado de un latiguillo (para resolver el
        // puerto trasero N del patch panel aunque esté en otro rack).
        var portsById = scopePorts.ToDictionary(p => p.Id);
        var scopePortIds = portsById.Keys.ToHashSet();
        var peerIds = connections
            .Where(c => c.Kind == ConnectionKind.PatchCable)
            .SelectMany(c => new[] { c.FromPortId, c.ToPortId })
            .Where(p => p is { } v && !portsById.ContainsKey(v))
            .Select(p => p!.Value)
            .Distinct()
            .ToList();
        if (peerIds.Count > 0)
        {
            var peerDeviceIds = await db.Ports.Where(p => peerIds.Contains(p.Id)).Select(p => p.DeviceId).Distinct().ToListAsync(ct).ConfigureAwait(false);
            var extra = await db.Ports.Where(p => peerDeviceIds.Contains(p.DeviceId)).ToListAsync(ct).ConfigureAwait(false);
            foreach (var p in extra) portsById.TryAdd(p.Id, p);
        }

        var portsByDevice = portsById.Values.ToLookup(p => p.DeviceId);
        var patchByPort = new Dictionary<Guid, ConnectionEntity>();
        var structuredByPort = new Dictionary<Guid, ConnectionEntity>();
        var dropByOutlet = new Dictionary<Guid, ConnectionEntity>();
        foreach (var c in connections)
        {
            switch (c.Kind)
            {
                case ConnectionKind.PatchCable:
                    if (c.FromPortId is { } a) patchByPort.TryAdd(a, c);
                    if (c.ToPortId is { } b) patchByPort.TryAdd(b, c);
                    break;
                case ConnectionKind.StructuredCabling:
                    if (c.FromPortId is { } s) structuredByPort.TryAdd(s, c);
                    break;
                case ConnectionKind.UserDrop:
                    if (c.FromOutletId is { } o) dropByOutlet.TryAdd(o, c);
                    break;
            }
        }

        // Trazas del motor en memoria (mismas que ve la UI), por rack.
        var graphTraces = new Dictionary<Guid, PortTraceDto>();
        if (_graph is not null)
        {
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
        }

        var rows = new List<(ReportTrace Row, string Rack, int U, int Number)>();
        foreach (var device in scopeDevices)
        {
            var isPanel = device.Kind == DeviceKind.PatchPanel;
            foreach (var port in device.Ports.OrderBy(p => p.Face).ThenBy(p => p.Number))
            {
                var chain = new Chain();
                if (isPanel)
                {
                    // Paneles: solo los puertos con cableado estructurado. Si su frontal lleva latiguillo a un equipo
                    // del propio alcance, la traza ya sale desde ese equipo activo y no se duplica.
                    if (!structuredByPort.ContainsKey(port.Id)) continue;
                    var front = FrontOf(port, portsByDevice);
                    if (front is not null && patchByPort.TryGetValue(front.Id, out var frontPatch))
                    {
                        var activeId = frontPatch.FromPortId == front.Id ? frontPatch.ToPortId : frontPatch.FromPortId;
                        if (activeId is { } aid && scopePortIds.Contains(aid)) continue;
                        chain.Add(frontPatch);
                        if (activeId is { } extId && portsById.TryGetValue(extId, out var extPort) && deviceInfo.TryGetValue(extPort.DeviceId, out var extDev))
                        {
                            chain.Route.Add($"Latiguillo desde {Clean(extDev.Name)} · Puerto {extPort.Number}");
                        }
                    }

                    FollowStructured(port, structuredByPort, dropByOutlet, outlets, endpoints, chain);
                }
                else if (patchByPort.TryGetValue(port.Id, out var patch))
                {
                    chain.Add(patch);
                    var peerId = patch.FromPortId == port.Id ? patch.ToPortId : patch.FromPortId;
                    if (peerId is { } pid && portsById.TryGetValue(pid, out var peer) && deviceInfo.TryGetValue(peer.DeviceId, out var peerDev))
                    {
                        var peerLabel = $"{Clean(peerDev.Name)} · Puerto {peer.Number} ({Clean(rackNames.GetValueOrDefault(peerDev.RackId, "?"))})";
                        if (peerDev.Kind == DeviceKind.PatchPanel)
                        {
                            chain.Route.Add(peerLabel);
                            var back = BackOf(peer, portsByDevice) ?? peer;
                            if (!FollowStructured(back, structuredByPort, dropByOutlet, outlets, endpoints, chain)
                                && !(back.Id != peer.Id && FollowStructured(peer, structuredByPort, dropByOutlet, outlets, endpoints, chain)))
                            {
                                chain.Destination = "Patch panel sin cableado estructurado";
                            }
                        }
                        else
                        {
                            chain.Destination = peerLabel;
                        }
                    }
                    else
                    {
                        chain.Destination = "Extremo no documentado";
                    }
                }
                else if (!(graphTraces.TryGetValue(port.Id, out var only) && only.Hops.Count >= 2))
                {
                    continue;
                }

                var graph = isPanel ? null : graphTraces.GetValueOrDefault(port.Id);
                string route;
                string destination;
                if (graph is not null && graph.Hops.Count >= 2)
                {
                    route = graph.Hops.Count > 2
                        ? string.Join(" » ", graph.Hops.Skip(1).Take(graph.Hops.Count - 2).Select(HopText))
                        : "Directo";
                    destination = HopText(graph.Hops[^1]);
                }
                else
                {
                    route = chain.Route.Count == 0 ? "Directo" : string.Join(" » ", chain.Route);
                    destination = chain.Destination ?? "—";
                }

                var categories = chain.Connections.Select(c => c.Category).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).Distinct().ToList();
                var lengths = chain.Connections.Where(c => c.LengthM is > 0).Select(c => c.LengthM!.Value).ToList();
                var medium = categories.Count > 0 ? string.Join(" / ", categories) : (port.Medium == PortMedium.SfpPlus ? "SFP+" : "RJ45");
                var faceLabel = port.Face == RackFace.Back ? " (T)" : string.Empty;
                var portLabel = string.IsNullOrWhiteSpace(port.Label) ? $"Puerto {port.Number}{faceLabel}" : $"Puerto {port.Number}{faceLabel} · {Clean(port.Label)}";

                rows.Add((
                    new ReportTrace(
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
                        chain.Connections.Any(c => c.Status == ConnectionStatus.Faulty)),
                    rackNames.GetValueOrDefault(device.RackId, string.Empty),
                    device.PositionU,
                    port.Number));
            }
        }

        return rows
            .OrderBy(r => r.Rack, StringComparer.CurrentCulture)
            .ThenByDescending(r => r.U)
            .ThenBy(r => r.Row.OriginDevice, StringComparer.CurrentCulture)
            .ThenBy(r => r.Number)
            .Select(r => r.Row)
            .ToList();
    }

    private bool FollowStructured(
        PortEntity panelPort,
        Dictionary<Guid, ConnectionEntity> structuredByPort,
        Dictionary<Guid, ConnectionEntity> dropByOutlet,
        Dictionary<Guid, OutletEntity> outlets,
        Dictionary<Guid, EndpointEntity> endpoints,
        Chain chain)
    {
        if (!structuredByPort.TryGetValue(panelPort.Id, out var sc)) return false;
        chain.Add(sc);
        if (sc.ToOutletId is not { } outletId || !outlets.TryGetValue(outletId, out var outlet))
        {
            chain.Destination = "Roseta no documentada";
            return true;
        }

        var outletLabel = string.IsNullOrWhiteSpace(outlet.Location) ? $"Roseta {Clean(outlet.Code)}" : $"Roseta {Clean(outlet.Code)} ({Clean(outlet.Location)})";
        if (dropByOutlet.TryGetValue(outlet.Id, out var drop) && drop.ToEndpointId is { } eid && endpoints.TryGetValue(eid, out var endpoint))
        {
            chain.Add(drop);
            chain.Route.Add(outletLabel);
            chain.Destination = $"{Clean(endpoint.Name)} ({EndpointKindLabel(endpoint.Kind)})";
        }
        else
        {
            chain.Destination = outletLabel;
        }

        return true;
    }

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

    private sealed class Chain
    {
        public List<ConnectionEntity> Connections { get; } = new();

        public List<string> Route { get; } = new();

        public string? Destination { get; set; }

        public void Add(ConnectionEntity c) => Connections.Add(c);
    }

    private sealed record DeviceLite(Guid Id, string Name, DeviceKind Kind, Guid RackId, int PositionU);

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

        var floorIds = floors.Select(f => f.Id).ToList();
        var assignments = floorIds.Count == 0
            ? new List<PortAssignmentEntity>()
            : await db.PortAssignments.Where(a => floorIds.Contains(a.FloorId)).ToListAsync(ct).ConfigureAwait(false);

        var scopePortIds = scopePorts.Select(p => p.Id).ToHashSet();
        if (scope == PdfReportScopeKind.Rack)
        {
            assignments = assignments.Where(a => a.PortId is { } p && scopePortIds.Contains(p)).ToList();
        }
        else if (scope == PdfReportScopeKind.Room)
        {
            var roomOutletIds = (await db.Outlets.Where(o => o.RoomId == resourceId).Select(o => o.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();
            assignments = assignments
                .Where(a => (a.PortId is { } p && scopePortIds.Contains(p)) || (a.OutletId is { } o && roomOutletIds.Contains(o)))
                .ToList();
        }

        var byTag = networks.Where(n => n.VlanTag is not null).GroupBy(n => n.VlanTag!.Value).ToDictionary(g => g.Key, g => g.First());
        var byName = networks.GroupBy(n => n.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var deviceOfPort = devices.SelectMany(d => d.Ports.Select(p => (p.Id, d.Id))).ToDictionary(x => x.Item1, x => x.Item2);

        var ports = new Dictionary<Guid, HashSet<Guid>>();
        var devs = new Dictionary<Guid, HashSet<Guid>>();
        var assigned = new Dictionary<Guid, int>();

        void Touch(Guid netId, Guid? portId)
        {
            if (!ports.ContainsKey(netId))
            {
                ports[netId] = new HashSet<Guid>();
                devs[netId] = new HashSet<Guid>();
            }

            if (portId is { } p)
            {
                ports[netId].Add(p);
                if (deviceOfPort.TryGetValue(p, out var d)) devs[netId].Add(d);
            }
        }

        foreach (var port in scopePorts)
        {
            if (string.IsNullOrWhiteSpace(port.VlanLabel)) continue;
            var net = ResolveNetwork(port.VlanLabel, byTag, byName);
            if (net is not null) Touch(net.Id, port.Id);
        }

        foreach (var a in assignments)
        {
            Touch(a.NetworkId, a.PortId);
            assigned[a.NetworkId] = assigned.GetValueOrDefault(a.NetworkId) + 1;
        }

        var vlans = networks
            .Where(n => ports.ContainsKey(n.Id))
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
                ports[n.Id].Count,
                devs[n.Id].Count,
                assigned.GetValueOrDefault(n.Id)))
            .ToList();

        var associated = vlans.Select(v => v.Id).ToHashSet();
        var netById = networks.ToDictionary(n => n.Id);
        var wireless = assignments.Where(a => a.IsWireless).GroupBy(a => a.NetworkId).ToDictionary(g => g.Key, g => g.Count());
        var reportWlans = wlans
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

        return (vlans, reportWlans);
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
