using System.Globalization;
using System.Net;
using System.Text;
using RackPulse.Contracts;
using RackPulse.Contracts.Validation;

namespace RackPulse.Core.Validation;

/// <summary>
/// Evaluador puro (sin E/S) de las reglas topológicas sobre un <see cref="TopologyValidationSnapshot"/>.
/// Inmutable y seguro entre hilos; todas las salidas son deterministas (orden por id/nombre).
/// </summary>
/// <remarks>
/// <para><b>Errores bloqueantes:</b> una conexión por puerto y cara; RJ45 ≠ SFP+ (la roseta es RJ45/UTP); sin bucles
/// entre patch panels; una roseta = un único cableado estructurado (y un único equipo final); sin solapes de U.</para>
/// <para><b>Avisos:</b> equipo PoE alimentado desde un puerto sin PoE (o presupuesto superado); IP/MAC duplicada.</para>
/// <para><b>Modelo de grafo:</b> el puerto frontal N y el trasero N de un patch panel están unidos internamente, así
/// que forman un único vértice; cualquier otro puerto, roseta o equipo final es un vértice propio. Como un puerto
/// admite una conexión por cara, todo ciclo del grafo atraviesa necesariamente patch panels.</para>
/// </remarks>
public sealed class TopologyValidator
{
    /// <summary>Id usado para la conexión candidata nueva (sin <c>ExcludeConnectionId</c>) en la foto hipotética.</summary>
    public static readonly Guid CandidateConnectionId = new("7f0c0de0-0000-4000-8000-00000000c0de");

    /// <summary>Id usado para un equipo final nuevo (sin id) en la foto hipotética.</summary>
    public static readonly Guid CandidateEndpointId = new("7f0c0de0-0000-4000-8000-0000000e0de0");

    private readonly Dictionary<Guid, TopologyRack> _racks = new();
    private readonly Dictionary<Guid, TopologyDevice> _devices = new();
    private readonly Dictionary<Guid, TopologyPort> _ports = new();
    private readonly Dictionary<Guid, TopologyOutlet> _outlets = new();
    private readonly Dictionary<Guid, TopologyEndpoint> _endpoints = new();
    private readonly List<TopologyConnection> _connections;
    private readonly List<Edge> _edges = new();
    private readonly Dictionary<Vertex, List<Edge>> _adjacency = new();
    private readonly Dictionary<Slot, List<Edge>> _occupancy = new();

    /// <summary>Construye el índice del validador. O(N + E log E).</summary>
    /// <param name="snapshot">Foto de la topología.</param>
    public TopologyValidator(TopologyValidationSnapshot snapshot)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        foreach (var r in snapshot.Racks) _racks.TryAdd(r.Id, r);
        foreach (var d in snapshot.Devices) _devices.TryAdd(d.Id, d);
        foreach (var p in snapshot.Ports) _ports.TryAdd(p.Id, p);
        foreach (var o in snapshot.Outlets) _outlets.TryAdd(o.Id, o);
        foreach (var e in snapshot.Endpoints) _endpoints.TryAdd(e.Id, e);

        _connections = snapshot.Connections.OrderBy(c => c.Id).ToList();
        foreach (var c in _connections)
        {
            if (!TryBuildEdge(c, out var edge)) continue;
            _edges.Add(edge);
            Add(_adjacency, edge.VA, edge);
            if (edge.VB != edge.VA) Add(_adjacency, edge.VB, edge);
            Add(_occupancy, edge.SlotA, edge);
            Add(_occupancy, edge.SlotB, edge);
        }
    }

    /// <summary>Foto validada.</summary>
    public TopologyValidationSnapshot Snapshot { get; }

    // =====================================================================================================
    // API pública
    // =====================================================================================================

    /// <summary>Valida una conexión candidata (nueva o reemplazo de <c>ExcludeConnectionId</c>).</summary>
    /// <param name="request">Solicitud.</param>
    /// <returns>Resultado.</returns>
    public TopologyValidationResult ValidateConnection(ConnectionValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var issues = new List<TopologyIssue>();

        if (request.Source == request.Target)
        {
            issues.Add(TopologyIssue.Error(TopologyRuleCode.SelfConnection,
                $"No se puede conectar {Describe(request.Source)} consigo mismo.", request.Source.Id));
            return new TopologyValidationResult(issues);
        }

        CheckExists(request.Source, issues);
        CheckExists(request.Target, issues);
        if (issues.Count > 0) return new TopologyValidationResult(issues);

        var candidateId = request.ExcludeConnectionId ?? CandidateConnectionId;
        if (!TryNormalize(request, candidateId, out var candidate, out var shapeError))
        {
            issues.Add(shapeError!);
            return new TopologyValidationResult(issues);
        }

        TryBuildEdge(candidate, out var edge);
        var exclude = request.ExcludeConnectionId;

        CheckSameDevice(edge, issues);
        CheckOccupancy(edge.SlotA, edge, exclude, issues);
        CheckOccupancy(edge.SlotB, edge, exclude, issues);
        CheckMedium(edge, issues);
        CheckCandidateLoop(edge, exclude, issues);

        // Avisos PoE sobre la foto hipotética (sin la conexión reemplazada y con la candidata).
        var hypothetical = new TopologyValidator(Snapshot with
        {
            Connections = Snapshot.Connections.Where(c => c.Id != exclude && c.Id != candidateId).Append(candidate).ToArray(),
        });
        issues.AddRange(hypothetical.PoeIssues(path => path.Contains(candidateId)));

        return new TopologyValidationResult(issues);
    }

    /// <summary>Valida la colocación de un equipo (rango de U, solapes, nombre, IP/MAC).</summary>
    /// <param name="request">Solicitud.</param>
    /// <returns>Resultado.</returns>
    public TopologyValidationResult ValidateDevicePlacement(DevicePlacementValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var issues = new List<TopologyIssue>();
        var selfId = request.ExcludeDeviceId?.Value;
        var name = (request.DeviceName ?? string.Empty).Trim();

        if (name.Length == 0)
            issues.Add(TopologyIssue.Error(TopologyRuleCode.RequiredFieldMissing, "El nombre del equipo es obligatorio.", selfId));

        if (!_racks.TryGetValue(request.RackId.Value, out var rack))
        {
            issues.Add(TopologyIssue.Error(TopologyRuleCode.NodeNotFound, "El rack indicado no existe.", request.RackId.Value));
        }
        else
        {
            var device = new TopologyDevice(selfId ?? Guid.Empty, rack.Id, name.Length == 0 ? "(sin nombre)" : name,
                DeviceKind.Server, request.StartU, request.HeightU);
            CheckBounds(device, rack, issues);
            if (request.HeightU >= 1)
            {
                foreach (var other in DevicesOfRack(rack.Id))
                {
                    if (other.Id == selfId || other.HeightU < 1) continue;
                    if (Overlaps(device, other)) issues.Add(OverlapIssue(device, other, rack));
                }
            }

            if (name.Length > 0)
            {
                var clash = DevicesOfRack(rack.Id).FirstOrDefault(d => d.Id != selfId
                    && string.Equals(d.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (clash is not null)
                    issues.Add(TopologyIssue.Error(TopologyRuleCode.DuplicateDeviceName,
                        $"Ya existe un equipo llamado '{clash.Name}' en el rack '{rack.Name}'.", selfId, clash.Id));
            }
        }

        issues.AddRange(AddressIssues(selfId ?? Guid.Empty, name, request.Ip, request.Mac));
        return new TopologyValidationResult(issues);
    }

    /// <summary>Valida un equipo final (nombre, roseta, PoE, IP/MAC).</summary>
    /// <param name="request">Solicitud.</param>
    /// <returns>Resultado.</returns>
    public TopologyValidationResult ValidateEndpoint(EndpointValidationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var issues = new List<TopologyIssue>();
        var selfId = request.EndpointId?.Value ?? CandidateEndpointId;
        var name = (request.Name ?? string.Empty).Trim();

        if (name.Length == 0)
            issues.Add(TopologyIssue.Error(TopologyRuleCode.RequiredFieldMissing, "El nombre del equipo final es obligatorio.", request.EndpointId?.Value));
        else
        {
            var clash = _endpoints.Values.Where(e => e.Id != selfId)
                .OrderBy(e => e.Name, StringComparer.Ordinal)
                .FirstOrDefault(e => string.Equals(e.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
            if (clash is not null)
                issues.Add(TopologyIssue.Error(TopologyRuleCode.DuplicateEndpointName,
                    $"Ya existe un equipo final llamado '{clash.Name}'.", request.EndpointId?.Value, clash.Id));
        }

        if (request.EndpointId is { } existingId && !_endpoints.ContainsKey(existingId.Value))
            issues.Add(TopologyIssue.Error(TopologyRuleCode.NodeNotFound, "El equipo final indicado no existe.", existingId.Value));

        var connections = Snapshot.Connections.ToList();
        if (request.OutletId is { } outletId)
        {
            if (!_outlets.TryGetValue(outletId.Value, out var outlet))
            {
                issues.Add(TopologyIssue.Error(TopologyRuleCode.NodeNotFound, "La roseta indicada no existe.", outletId.Value));
            }
            else
            {
                var occupant = _connections.FirstOrDefault(c => c.Kind == TopologyConnectionKind.UserDrop
                    && c.FromOutletId == outlet.Id && c.ToEndpointId != selfId);
                if (occupant is not null)
                    issues.Add(TopologyIssue.Error(TopologyRuleCode.OutletEndpointOccupied,
                        $"La roseta {outlet.Code} ya tiene conectado el equipo '{EndpointName(occupant.ToEndpointId)}'.",
                        outlet.Id, occupant.ToEndpointId));

                connections.RemoveAll(c => c.Kind == TopologyConnectionKind.UserDrop && c.ToEndpointId == selfId);
                connections.Add(new TopologyConnection(CandidateConnectionId, TopologyConnectionKind.UserDrop,
                    FromOutletId: outlet.Id, ToEndpointId: selfId));
            }
        }

        // Foto hipotética con el equipo final tal como quedaría.
        _endpoints.TryGetValue(selfId, out var previous);
        double? watts = request.RequiresPoe && previous?.PoeDrawWatts is > 0 ? previous.PoeDrawWatts : null;
        var candidate = new TopologyEndpoint(selfId, name.Length == 0 ? "(sin nombre)" : name, request.Ip, request.Mac, watts, request.RequiresPoe);
        var hypothetical = new TopologyValidator(Snapshot with
        {
            Endpoints = Snapshot.Endpoints.Where(e => e.Id != selfId).Append(candidate).ToArray(),
            Connections = connections,
        });
        issues.AddRange(hypothetical.PoeIssues(_ => true, onlyEndpoint: selfId));

        issues.AddRange(AddressIssues(selfId, candidate.Name, request.Ip, request.Mac));
        return new TopologyValidationResult(issues);
    }

    /// <summary>Valida la foto completa (p. ej. antes de importar un JSON).</summary>
    /// <returns>Resultado con todas las incidencias.</returns>
    public TopologyValidationResult ValidateSnapshot()
    {
        var issues = new List<TopologyIssue>();

        // --- Referencias rotas.
        foreach (var d in Snapshot.Devices.OrderBy(d => d.Id))
            if (!_racks.ContainsKey(d.RackId))
                issues.Add(TopologyIssue.Error(TopologyRuleCode.NodeNotFound, $"El equipo '{d.Name}' referencia un rack inexistente.", d.Id, d.RackId));
        foreach (var p in Snapshot.Ports.OrderBy(p => p.Id))
            if (!_devices.ContainsKey(p.DeviceId))
                issues.Add(TopologyIssue.Error(TopologyRuleCode.NodeNotFound, $"El puerto {p.Number} referencia un equipo inexistente.", p.Id, p.DeviceId));

        // --- Conexiones: forma, existencia, auto-conexión, ocupación, medio.
        var validEdges = new HashSet<Guid>();
        foreach (var c in _connections)
        {
            if (!TryBuildEdge(c, out var edge))
            {
                issues.Add(DescribeBrokenConnection(c));
                continue;
            }

            if (edge.A.Ref == edge.B.Ref)
            {
                issues.Add(TopologyIssue.Error(TopologyRuleCode.SelfConnection, $"La conexión une {Describe(edge.A.Ref)} consigo mismo.", c.Id));
                continue;
            }

            validEdges.Add(c.Id);
            CheckSameDevice(edge, issues);
            CheckMedium(edge, issues);
        }

        foreach (var (slot, occupants) in _occupancy.OrderBy(kv => kv.Key.Id).ThenBy(kv => kv.Key.Sub).ThenBy(kv => kv.Key.Kind))
        {
            if (occupants.Count < 2) continue;
            var first = occupants[0];
            foreach (var extra in occupants.Skip(1))
                issues.Add(OccupancyIssue(slot, extra, first));
        }

        // --- Bucles (union-find por vértice y por patch panel).
        var portSets = new UnionFind<Vertex>();
        var panelSets = new UnionFind<Guid>();
        foreach (var edge in _edges)
        {
            if (!validEdges.Contains(edge.C.Id) || edge.VA == edge.VB) continue;
            var loop = !portSets.Union(edge.VA, edge.VB);
            if (PanelDevicesOf(edge) is { } panels && panels.Item1 != panels.Item2 && !panelSets.Union(panels.Item1, panels.Item2)) loop = true;
            if (loop)
                issues.Add(TopologyIssue.Error(TopologyRuleCode.PatchPanelLoop,
                    $"La conexión entre {Describe(edge.A.Ref)} y {Describe(edge.B.Ref)} forma un bucle entre patch panels.", edge.C.Id));
        }

        // --- Racks: límites y solapes.
        foreach (var rack in _racks.Values.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Id))
        {
            var devices = DevicesOfRack(rack.Id).ToList();
            foreach (var d in devices) CheckBounds(d, rack, issues);
            for (var i = 0; i < devices.Count; i++)
                for (var j = i + 1; j < devices.Count; j++)
                    if (devices[i].HeightU >= 1 && devices[j].HeightU >= 1 && Overlaps(devices[i], devices[j]))
                        issues.Add(OverlapIssue(devices[i], devices[j], rack));
        }

        // --- Avisos PoE e IP/MAC.
        issues.AddRange(PoeIssues(_ => true));
        issues.AddRange(DuplicateAddressIssues());

        return new TopologyValidationResult(issues);
    }

    /// <summary>Normaliza una IP (recorta, minúsculas, forma canónica si es parseable).</summary>
    /// <param name="ip">IP de entrada.</param>
    /// <returns>IP normalizada, o nulo si está vacía.</returns>
    public static string? NormalizeIp(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return null;
        var trimmed = ip.Trim();
        return IPAddress.TryParse(trimmed, out var parsed) ? parsed.ToString().ToLowerInvariant() : trimmed.ToLowerInvariant();
    }

    /// <summary>Normaliza una MAC a <c>AA:BB:CC:DD:EE:FF</c> (acepta <c>:</c>, <c>-</c>, <c>.</c> o sin separadores).</summary>
    /// <param name="mac">MAC de entrada.</param>
    /// <returns>MAC normalizada, o nulo si está vacía.</returns>
    public static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        var hex = new StringBuilder(12);
        foreach (var ch in mac.Trim())
        {
            if (ch is ':' or '-' or '.' || char.IsWhiteSpace(ch)) continue;
            hex.Append(char.ToUpperInvariant(ch));
        }

        var s = hex.ToString();
        if (s.Length != 12 || !s.All(Uri.IsHexDigit)) return s;
        return string.Join(':', Enumerable.Range(0, 6).Select(i => s.Substring(i * 2, 2)));
    }

    // =====================================================================================================
    // Reglas
    // =====================================================================================================

    private void CheckExists(TopologyNodeRef node, List<TopologyIssue> issues)
    {
        var exists = node.Kind switch
        {
            TopologyNodeKind.Port => _ports.TryGetValue(node.Id, out var p) && _devices.ContainsKey(p.DeviceId),
            TopologyNodeKind.Outlet => _outlets.ContainsKey(node.Id),
            TopologyNodeKind.Endpoint => _endpoints.ContainsKey(node.Id),
            _ => false,
        };
        if (!exists)
            issues.Add(TopologyIssue.Error(TopologyRuleCode.NodeNotFound, $"{KindLabel(node.Kind)} indicado no existe.", node.Id));
    }

    private static bool TryNormalize(ConnectionValidationRequest r, Guid id, out TopologyConnection connection, out TopologyIssue? error)
    {
        TopologyNodeRef s = r.Source, t = r.Target;
        RackFace? sf = r.SourceFace, tf = r.TargetFace;
        connection = null!;
        error = null;
        switch (r.Kind)
        {
            case TopologyConnectionKind.PatchCable when s.Kind == TopologyNodeKind.Port && t.Kind == TopologyNodeKind.Port:
                connection = new TopologyConnection(id, r.Kind, FromPortId: s.Id, ToPortId: t.Id, FromFace: sf, ToFace: tf);
                return true;
            case TopologyConnectionKind.StructuredCabling when s.Kind == TopologyNodeKind.Port && t.Kind == TopologyNodeKind.Outlet:
                connection = new TopologyConnection(id, r.Kind, FromPortId: s.Id, ToOutletId: t.Id, FromFace: sf);
                return true;
            case TopologyConnectionKind.StructuredCabling when s.Kind == TopologyNodeKind.Outlet && t.Kind == TopologyNodeKind.Port:
                connection = new TopologyConnection(id, r.Kind, FromPortId: t.Id, ToOutletId: s.Id, FromFace: tf);
                return true;
            case TopologyConnectionKind.UserDrop when s.Kind == TopologyNodeKind.Outlet && t.Kind == TopologyNodeKind.Endpoint:
                connection = new TopologyConnection(id, r.Kind, FromOutletId: s.Id, ToEndpointId: t.Id);
                return true;
            case TopologyConnectionKind.UserDrop when s.Kind == TopologyNodeKind.Endpoint && t.Kind == TopologyNodeKind.Outlet:
                connection = new TopologyConnection(id, r.Kind, FromOutletId: t.Id, ToEndpointId: s.Id);
                return true;
        }

        var expected = r.Kind switch
        {
            TopologyConnectionKind.PatchCable => "un latiguillo une dos puertos",
            TopologyConnectionKind.StructuredCabling => "el cableado estructurado une un puerto de patch panel con una roseta",
            _ => "una conexión de usuario une una roseta con un equipo final",
        };
        error = TopologyIssue.Error(TopologyRuleCode.InvalidConnectionShape,
            $"Conexión no válida: {expected} ({KindLabel(s.Kind).ToLowerInvariant()} → {KindLabel(t.Kind).ToLowerInvariant()}).", s.Id, t.Id);
        return false;
    }

    /// <summary>Dos puertos del mismo patch panel (bucle directo PP-A ↔ PP-A) o del mismo equipo (auto-conexión).</summary>
    private void CheckSameDevice(Edge edge, List<TopologyIssue> issues)
    {
        if (edge.C.Kind != TopologyConnectionKind.PatchCable) return;
        var pa = _ports[edge.A.Ref.Id];
        var pb = _ports[edge.B.Ref.Id];
        if (pa.DeviceId != pb.DeviceId) return;
        var device = _devices[pa.DeviceId];
        issues.Add(device.Kind == DeviceKind.PatchPanel
            ? TopologyIssue.Error(TopologyRuleCode.PatchPanelLoop,
                $"No se pueden unir dos puertos del mismo patch panel ({PortName(pa)} ↔ {PortName(pb)}): forma un bucle.", pa.Id, pb.Id)
            : TopologyIssue.Error(TopologyRuleCode.SelfConnection,
                $"No se puede conectar el equipo '{device.Name}' consigo mismo ({PortName(pa)} ↔ {PortName(pb)}).", pa.Id, pb.Id));
    }

    private void CheckOccupancy(Slot slot, Edge candidate, Guid? exclude, List<TopologyIssue> issues)
    {
        if (!_occupancy.TryGetValue(slot, out var occupants)) return;
        var existing = occupants.FirstOrDefault(e => e.C.Id != exclude && e.C.Id != candidate.C.Id);
        if (existing is not null) issues.Add(OccupancyIssue(slot, candidate, existing));
    }

    private TopologyIssue OccupancyIssue(Slot slot, Edge offending, Edge existing)
    {
        switch (slot.Kind)
        {
            case TopologyNodeKind.Port:
                var port = _ports[slot.Id];
                var face = (RackFace)slot.Sub == RackFace.Front ? "frontal" : "trasera";
                return TopologyIssue.Error(TopologyRuleCode.PortSideAlreadyOccupied,
                    $"El puerto {PortName(port)} ya tiene una conexión en su cara {face} ({DescribeOther(existing, slot)}).",
                    port.Id, existing.C.Id);
            case TopologyNodeKind.Outlet when slot.Sub == OutletStructuredSlot:
                var outlet = _outlets[slot.Id];
                return TopologyIssue.Error(TopologyRuleCode.OutletAlreadyWired,
                    $"La roseta {outlet.Code} ya está cableada al puerto {PortName(_ports[existing.C.FromPortId!.Value])}; una roseta pertenece a un único puerto de patch panel.",
                    outlet.Id, existing.C.Id);
            case TopologyNodeKind.Outlet:
                var o = _outlets[slot.Id];
                return TopologyIssue.Error(TopologyRuleCode.OutletEndpointOccupied,
                    $"La roseta {o.Code} ya tiene conectado el equipo '{EndpointName(existing.C.ToEndpointId)}'.", o.Id, existing.C.Id);
            default:
                var ep = _endpoints[slot.Id];
                var code = existing.C.FromOutletId is { } oid && _outlets.TryGetValue(oid, out var eo) ? eo.Code : "?";
                return TopologyIssue.Error(TopologyRuleCode.EndpointAlreadyConnected,
                    $"El equipo final '{ep.Name}' ya está conectado a la roseta {code}.", ep.Id, existing.C.Id);
        }
    }

    private void CheckMedium(Edge edge, List<TopologyIssue> issues)
    {
        switch (edge.C.Kind)
        {
            case TopologyConnectionKind.PatchCable:
                var a = _ports[edge.A.Ref.Id];
                var b = _ports[edge.B.Ref.Id];
                if (a.Medium != b.Medium)
                    issues.Add(TopologyIssue.Error(TopologyRuleCode.IncompatiblePortTypes,
                        $"No se puede conectar un puerto {MediumLabel(a.Medium)} ({PortName(a)}) con un puerto {MediumLabel(b.Medium)} ({PortName(b)}).",
                        a.Id, b.Id));
                break;
            case TopologyConnectionKind.StructuredCabling:
                var p = _ports[edge.A.Ref.Id];
                if (p.Medium != PortMedium.Rj45)
                    issues.Add(TopologyIssue.Error(TopologyRuleCode.IncompatiblePortTypes,
                        $"No se puede conectar un puerto {MediumLabel(p.Medium)} ({PortName(p)}) con la roseta RJ45 {_outlets[edge.B.Ref.Id].Code}: el cableado estructurado es UTP RJ45.",
                        p.Id, edge.B.Ref.Id));
                break;
        }
    }

    /// <summary>La candidata cierra un ciclo si sus extremos ya están unidos (por vértice o por patch panel).</summary>
    private void CheckCandidateLoop(Edge candidate, Guid? exclude, List<TopologyIssue> issues)
    {
        if (candidate.VA == candidate.VB) return; // ya cubierto por CheckSameDevice
        var path = FindVertexPath(candidate.VA, candidate.VB, exclude);
        if (path is null && PanelDevicesOf(candidate) is { } panels && panels.Item1 != panels.Item2)
            path = FindPanelPath(panels.Item1, panels.Item2, exclude);
        if (path is null) return;

        issues.Add(TopologyIssue.Error(TopologyRuleCode.PatchPanelLoop,
            $"La conexión entre {Describe(candidate.A.Ref)} y {Describe(candidate.B.Ref)} cerraría un bucle entre patch panels ({string.Join(" ↔ ", path)}).",
            candidate.A.Ref.Id, candidate.B.Ref.Id));
    }

    private List<string>? FindVertexPath(Vertex from, Vertex to, Guid? exclude)
    {
        var parent = new Dictionary<Vertex, Vertex> { [from] = from };
        var queue = new Queue<Vertex>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var v = queue.Dequeue();
            if (v == to) break;
            if (!_adjacency.TryGetValue(v, out var edges)) continue;
            foreach (var e in edges)
            {
                if (e.C.Id == exclude) continue;
                var next = e.VA == v ? e.VB : e.VA;
                if (parent.TryAdd(next, v)) queue.Enqueue(next);
            }
        }

        if (!parent.ContainsKey(to)) return null;
        var names = new List<string>();
        for (var v = to; ; v = parent[v])
        {
            var name = VertexDeviceName(v);
            if (names.Count == 0 || names[^1] != name) names.Add(name);
            if (v == from) break;
        }

        names.Reverse();
        names.Add(names[0]);
        return names;
    }

    private List<string>? FindPanelPath(Guid from, Guid to, Guid? exclude)
    {
        var parent = new Dictionary<Guid, Guid> { [from] = from };
        var queue = new Queue<Guid>();
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            if (d == to) break;
            foreach (var e in _edges)
            {
                if (e.C.Id == exclude || PanelDevicesOf(e) is not { } pair || pair.Item1 == pair.Item2) continue;
                var next = pair.Item1 == d ? pair.Item2 : pair.Item2 == d ? pair.Item1 : Guid.Empty;
                if (next != Guid.Empty && parent.TryAdd(next, d)) queue.Enqueue(next);
            }
        }

        if (!parent.ContainsKey(to)) return null;
        var names = new List<string>();
        for (var d = to; ; d = parent[d])
        {
            names.Add(_devices[d].Name);
            if (d == from) break;
        }

        names.Reverse();
        names.Add(names[0]);
        return names;
    }

    private void CheckBounds(TopologyDevice d, TopologyRack rack, List<TopologyIssue> issues)
    {
        if (d.HeightU < 1)
        {
            issues.Add(TopologyIssue.Error(TopologyRuleCode.RackUOutOfBounds,
                $"La altura del equipo '{d.Name}' debe ser de al menos 1 U.", NullIfEmpty(d.Id), rack.Id));
            return;
        }

        if (d.StartU < 1 || d.EndU > rack.TotalU)
            issues.Add(TopologyIssue.Error(TopologyRuleCode.RackUOutOfBounds,
                $"El equipo '{d.Name}' (U{d.StartU}–U{d.EndU}) se sale del rack '{rack.Name}' (U1–U{rack.TotalU}).", NullIfEmpty(d.Id), rack.Id));
    }

    private static bool Overlaps(TopologyDevice a, TopologyDevice b) => a.StartU <= b.EndU && b.StartU <= a.EndU;

    private static TopologyIssue OverlapIssue(TopologyDevice d, TopologyDevice other, TopologyRack rack)
        => TopologyIssue.Error(TopologyRuleCode.RackUOverlap,
            $"El equipo '{d.Name}' (U{d.StartU}–U{d.EndU}) solapa con '{other.Name}' (U{other.StartU}–U{other.EndU}) en el rack '{rack.Name}'.",
            NullIfEmpty(d.Id), other.Id);

    // --------------------------------------------------------------------------------------------- PoE

    /// <summary>Avisos PoE de los equipos finales que lo requieren y cuya cadena cumple <paramref name="pathFilter"/>.</summary>
    private IEnumerable<TopologyIssue> PoeIssues(Func<IReadOnlyCollection<Guid>, bool> pathFilter, Guid? onlyEndpoint = null)
    {
        var supplies = new List<(TopologyEndpoint Endpoint, TopologyPort Port, HashSet<Guid> Path)>();
        foreach (var e in _endpoints.Values.OrderBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Id))
        {
            if (!(e.RequiresPoe || e.PoeDrawWatts is > 0)) continue;
            if (TraceSupply(e.Id) is { } s) supplies.Add((e, s.Port, s.Path));
        }

        var budgetDevices = new SortedSet<Guid>();
        foreach (var (endpoint, port, path) in supplies)
        {
            if ((onlyEndpoint is { } only && endpoint.Id != only) || !pathFilter(path)) continue;
            if (!port.PoE)
                yield return TopologyIssue.Warning(TopologyRuleCode.PoeUnsupported,
                    $"Aviso PoE: el equipo '{endpoint.Name}' requiere PoE, pero el puerto {PortName(port)} no suministra PoE.", endpoint.Id, port.Id);
            else
                budgetDevices.Add(port.DeviceId);
        }

        foreach (var deviceId in budgetDevices)
        {
            if (!_devices.TryGetValue(deviceId, out var device) || device.PoeBudgetWatts is not { } budget) continue;
            var draw = supplies.Where(s => s.Port.DeviceId == deviceId && s.Port.PoE).Sum(s => s.Endpoint.PoeDrawWatts ?? 0);
            if (draw > budget)
                yield return TopologyIssue.Warning(TopologyRuleCode.PoeBudgetExceeded,
                    $"Aviso PoE: el consumo PoE conectado a '{device.Name}' ({draw.ToString("0.#", CultureInfo.InvariantCulture)} W) supera su presupuesto de {budget} W.",
                    device.Id);
        }
    }

    /// <summary>Equipo final → roseta → panel(es) → primer puerto activo (no panel). Nulo si la cadena no llega.</summary>
    private (TopologyPort Port, HashSet<Guid> Path)? TraceSupply(Guid endpointId)
    {
        var path = new HashSet<Guid>();
        var current = new Vertex(TopologyNodeKind.Endpoint, endpointId, -1);
        for (var guard = 0; guard < _edges.Count + 2; guard++)
        {
            if (!_adjacency.TryGetValue(current, out var edges)) return null;
            var next = edges.FirstOrDefault(e => !path.Contains(e.C.Id));
            if (next is null) return null;
            path.Add(next.C.Id);
            var (end, vertex) = next.VA == current ? (next.B, next.VB) : (next.A, next.VA);
            if (end.Ref.Kind == TopologyNodeKind.Port)
            {
                var port = _ports[end.Ref.Id];
                if (_devices[port.DeviceId].Kind != DeviceKind.PatchPanel) return (port, path);
            }

            current = vertex;
        }

        return null;
    }

    // --------------------------------------------------------------------------------------------- IP / MAC

    private IEnumerable<Identity> Identities()
    {
        foreach (var e in _endpoints.Values) yield return new Identity(e.Id, e.Name, NormalizeIp(e.Ip), NormalizeMac(e.Mac), e.Ip, e.Mac);
        foreach (var d in _devices.Values) yield return new Identity(d.Id, d.Name, NormalizeIp(d.Ip), NormalizeMac(d.Mac), d.Ip, d.Mac);
    }

    private IEnumerable<TopologyIssue> AddressIssues(Guid selfId, string name, string? ip, string? mac)
    {
        var nip = NormalizeIp(ip);
        var nmac = NormalizeMac(mac);
        var others = Identities().Where(i => i.Id != selfId).OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id).ToList();
        if (nip is not null)
            foreach (var o in others.Where(o => o.Ip == nip))
                yield return TopologyIssue.Warning(TopologyRuleCode.DuplicateIpAddress,
                    $"Aviso: la IP {ip!.Trim()} de '{name}' ya está asignada a '{o.Name}'.", NullIfEmpty(selfId), o.Id);
        if (nmac is not null)
            foreach (var o in others.Where(o => o.Mac == nmac))
                yield return TopologyIssue.Warning(TopologyRuleCode.DuplicateMacAddress,
                    $"Aviso: la MAC {nmac} de '{name}' ya está asignada a '{o.Name}'.", NullIfEmpty(selfId), o.Id);
    }

    private IEnumerable<TopologyIssue> DuplicateAddressIssues()
    {
        var all = Identities().OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id).ToList();
        foreach (var group in all.Where(i => i.Ip is not null).GroupBy(i => i.Ip).Where(g => g.Count() > 1))
        {
            var first = group.First();
            foreach (var o in group.Skip(1))
                yield return TopologyIssue.Warning(TopologyRuleCode.DuplicateIpAddress,
                    $"Aviso: la IP {first.RawIp!.Trim()} de '{o.Name}' ya está asignada a '{first.Name}'.", o.Id, first.Id);
        }

        foreach (var group in all.Where(i => i.Mac is not null).GroupBy(i => i.Mac).Where(g => g.Count() > 1))
        {
            var first = group.First();
            foreach (var o in group.Skip(1))
                yield return TopologyIssue.Warning(TopologyRuleCode.DuplicateMacAddress,
                    $"Aviso: la MAC {first.Mac} de '{o.Name}' ya está asignada a '{first.Name}'.", o.Id, first.Id);
        }
    }

    // =====================================================================================================
    // Grafo
    // =====================================================================================================

    private const int OutletStructuredSlot = 0;
    private const int OutletDropSlot = 1;

    private bool TryBuildEdge(TopologyConnection c, out Edge edge)
    {
        edge = null!;
        End a, b;
        switch (c.Kind)
        {
            case TopologyConnectionKind.PatchCable when c.FromPortId is { } f && c.ToPortId is { } t:
                a = new End(new TopologyNodeRef(TopologyNodeKind.Port, f), c.FromFace);
                b = new End(new TopologyNodeRef(TopologyNodeKind.Port, t), c.ToFace);
                break;
            case TopologyConnectionKind.StructuredCabling when c.FromPortId is { } f && c.ToOutletId is { } o:
                a = new End(new TopologyNodeRef(TopologyNodeKind.Port, f), c.FromFace ?? RackFace.Back);
                b = new End(new TopologyNodeRef(TopologyNodeKind.Outlet, o), null);
                break;
            case TopologyConnectionKind.UserDrop when c.FromOutletId is { } o && c.ToEndpointId is { } e:
                a = new End(new TopologyNodeRef(TopologyNodeKind.Outlet, o), null);
                b = new End(new TopologyNodeRef(TopologyNodeKind.Endpoint, e), null);
                break;
            default:
                return false;
        }

        if (!Exists(a.Ref) || !Exists(b.Ref)) return false;
        edge = new Edge(c, a, b, VertexOf(a.Ref), VertexOf(b.Ref), SlotOf(c.Kind, a), SlotOf(c.Kind, b));
        return true;
    }

    private bool Exists(TopologyNodeRef r) => r.Kind switch
    {
        TopologyNodeKind.Port => _ports.TryGetValue(r.Id, out var p) && _devices.ContainsKey(p.DeviceId),
        TopologyNodeKind.Outlet => _outlets.ContainsKey(r.Id),
        TopologyNodeKind.Endpoint => _endpoints.ContainsKey(r.Id),
        _ => false,
    };

    private Vertex VertexOf(TopologyNodeRef r)
    {
        if (r.Kind == TopologyNodeKind.Port)
        {
            var p = _ports[r.Id];
            if (_devices[p.DeviceId].Kind == DeviceKind.PatchPanel) return new Vertex(TopologyNodeKind.Port, p.DeviceId, p.Number);
        }

        return new Vertex(r.Kind, r.Id, -1);
    }

    private Slot SlotOf(TopologyConnectionKind kind, End end) => end.Ref.Kind switch
    {
        TopologyNodeKind.Port => new Slot(TopologyNodeKind.Port, end.Ref.Id, (int)(end.Face ?? _ports[end.Ref.Id].Face)),
        TopologyNodeKind.Outlet => new Slot(TopologyNodeKind.Outlet, end.Ref.Id, kind == TopologyConnectionKind.StructuredCabling ? OutletStructuredSlot : OutletDropSlot),
        _ => new Slot(TopologyNodeKind.Endpoint, end.Ref.Id, 0),
    };

    private (Guid, Guid)? PanelDevicesOf(Edge e)
    {
        if (e.C.Kind != TopologyConnectionKind.PatchCable) return null;
        var da = _devices[_ports[e.A.Ref.Id].DeviceId];
        var db = _devices[_ports[e.B.Ref.Id].DeviceId];
        return da.Kind == DeviceKind.PatchPanel && db.Kind == DeviceKind.PatchPanel ? (da.Id, db.Id) : null;
    }

    private IEnumerable<TopologyDevice> DevicesOfRack(Guid rackId)
        => _devices.Values.Where(d => d.RackId == rackId).OrderBy(d => d.StartU).ThenBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.Id);

    // =====================================================================================================
    // Textos
    // =====================================================================================================

    private string PortName(TopologyPort p)
        => _devices.TryGetValue(p.DeviceId, out var d) ? $"{d.Name} p.{p.Number}" : $"p.{p.Number}";

    private string VertexDeviceName(Vertex v) => v.Kind switch
    {
        TopologyNodeKind.Port when v.Number >= 0 => _devices[v.Id].Name,
        TopologyNodeKind.Port => _ports.TryGetValue(v.Id, out var p) && _devices.TryGetValue(p.DeviceId, out var d) ? d.Name : "?",
        TopologyNodeKind.Outlet => _outlets.TryGetValue(v.Id, out var o) ? o.Code : "?",
        _ => EndpointName(v.Id),
    };

    private string EndpointName(Guid? id) => id is { } g && _endpoints.TryGetValue(g, out var e) ? e.Name : "?";

    private string Describe(TopologyNodeRef r) => r.Kind switch
    {
        TopologyNodeKind.Port when _ports.TryGetValue(r.Id, out var p) => $"el puerto {PortName(p)}",
        TopologyNodeKind.Outlet when _outlets.TryGetValue(r.Id, out var o) => $"la roseta {o.Code}",
        TopologyNodeKind.Endpoint when _endpoints.TryGetValue(r.Id, out var e) => $"el equipo final '{e.Name}'",
        _ => KindLabel(r.Kind).ToLowerInvariant(),
    };

    private string DescribeOther(Edge existing, Slot slot)
    {
        var other = existing.SlotA == slot ? existing.B.Ref : existing.A.Ref;
        var text = Describe(other);
        return text.StartsWith("el ", StringComparison.Ordinal) ? $"conectado al {text[3..]}" : $"conectado a {text}";
    }

    private TopologyIssue DescribeBrokenConnection(TopologyConnection c)
    {
        var refs = new[]
        {
            (TopologyNodeKind.Port, c.FromPortId), (TopologyNodeKind.Port, c.ToPortId), (TopologyNodeKind.Outlet, c.FromOutletId),
            (TopologyNodeKind.Outlet, c.ToOutletId), (TopologyNodeKind.Endpoint, c.ToEndpointId),
        };
        var missing = refs.FirstOrDefault(x => x.Item2 is { } id && !Exists(new TopologyNodeRef(x.Item1, id)));
        return missing.Item2 is { } missingId
            ? TopologyIssue.Error(TopologyRuleCode.NodeNotFound, $"La conexión referencia {KindLabel(missing.Item1).ToLowerInvariant()} inexistente.", c.Id, missingId)
            : TopologyIssue.Error(TopologyRuleCode.InvalidConnectionShape, "La conexión no tiene los extremos que exige su tipo.", c.Id);
    }

    private static string KindLabel(TopologyNodeKind kind) => kind switch
    {
        TopologyNodeKind.Port => "El puerto",
        TopologyNodeKind.Outlet => "La roseta",
        _ => "El equipo final",
    };

    private static string MediumLabel(PortMedium m) => m == PortMedium.SfpPlus ? "SFP+" : "RJ45";

    private static Guid? NullIfEmpty(Guid id) => id == Guid.Empty ? null : id;

    private static void Add<TKey>(Dictionary<TKey, List<Edge>> map, TKey key, Edge edge) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<Edge>();
        list.Add(edge);
    }

    // =====================================================================================================
    // Tipos internos
    // =====================================================================================================

    private readonly record struct End(TopologyNodeRef Ref, RackFace? Face);

    /// <summary>Vértice del grafo: panel → (Port, DeviceId, Number) une frontal y trasero; resto → (Kind, Id, -1).</summary>
    private readonly record struct Vertex(TopologyNodeKind Kind, Guid Id, int Number);

    /// <summary>Hueco de ocupación: puerto+cara, roseta+tipo (estructurado/usuario) o equipo final.</summary>
    private readonly record struct Slot(TopologyNodeKind Kind, Guid Id, int Sub);

    private sealed record Edge(TopologyConnection C, End A, End B, Vertex VA, Vertex VB, Slot SlotA, Slot SlotB);

    private sealed record Identity(Guid Id, string Name, string? Ip, string? Mac, string? RawIp, string? RawMac);

    private sealed class UnionFind<T> where T : notnull
    {
        private readonly Dictionary<T, T> _parent = new();

        public bool Union(T a, T b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (EqualityComparer<T>.Default.Equals(ra, rb)) return false;
            _parent[ra] = rb;
            return true;
        }

        private T Find(T x)
        {
            while (_parent.TryGetValue(x, out var p) && !EqualityComparer<T>.Default.Equals(p, x))
            {
                if (_parent.TryGetValue(p, out var gp)) _parent[x] = gp;
                x = p;
            }

            return x;
        }
    }
}
