using System.Globalization;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Validation;

namespace RackPulse.Data.Export;

/// <summary>Claves existentes en la base de datos (para decidir insertar o sobrescribir al aplicar).</summary>
internal sealed class InfrastructureExistingKeys
{
    public HashSet<Guid> Sites { get; init; } = new();
    public HashSet<Guid> Floors { get; init; } = new();
    public HashSet<Guid> Rooms { get; init; } = new();
    public HashSet<Guid> DeviceTemplates { get; init; } = new();
    public HashSet<(Guid TemplateId, RackFace Face, int Number)> TemplatePorts { get; init; } = new();
    public HashSet<Guid> Networks { get; init; } = new();
    public HashSet<Guid> Wlans { get; init; } = new();
    public HashSet<Guid> Racks { get; init; } = new();
    public HashSet<Guid> Devices { get; init; } = new();
    public HashSet<Guid> Ports { get; init; } = new();
    public HashSet<Guid> Outlets { get; init; } = new();
    public HashSet<Guid> Endpoints { get; init; } = new();
    public HashSet<Guid> Connections { get; init; } = new();
    public HashSet<Guid> FloorPlanCables { get; init; } = new();
    public HashSet<Guid> PortAssignments { get; init; } = new();
}

/// <summary>Resultado del análisis: resumen para la UI + datos necesarios para aplicar.</summary>
/// <param name="Summary">Resumen.</param>
/// <param name="Incoming">Paquete normalizado (nulo si no se pudo leer).</param>
/// <param name="Existing">Claves ya presentes en la base de datos.</param>
internal sealed record InfrastructureImportAnalysis(
    InfrastructureImportSummaryDto Summary,
    InfrastructureExportPackage? Incoming,
    InfrastructureExistingKeys Existing);

/// <summary>
/// Cálculo puro (sin E/S) de una importación: proyecta el estado final en memoria (BD + paquete en
/// <see cref="InfrastructureImportMode.MergeAndOverwrite"/>, o solo el paquete en <see cref="InfrastructureImportMode.ReplaceAll"/>),
/// cuenta crear/sobrescribir/eliminar, comprueba IDs duplicados, referencias rotas y restricciones únicas de SQLite, y
/// ejecuta <see cref="TopologyValidator.ValidateSnapshot"/> sobre el estado proyectado.
/// </summary>
internal static class InfrastructureImportAnalyzer
{
    private const int MaxFormatErrors = 200;

    /// <summary>Analiza una importación.</summary>
    /// <param name="current">Estado actual de la base de datos (paquete completo).</param>
    /// <param name="read">Documento leído.</param>
    /// <param name="mode">Modo.</param>
    /// <returns>Análisis.</returns>
    public static InfrastructureImportAnalysis Analyze(InfrastructureExportPackage current, InfrastructurePackageReadResult read, InfrastructureImportMode mode)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(read);

        var errors = new List<string>(read.Errors);
        var incoming = read.Package;
        if (incoming is null)
        {
            return new InfrastructureImportAnalysis(
                new InfrastructureImportSummaryDto
                {
                    SourceFormat = read.SourceFormat,
                    SchemaVersion = read.SchemaVersion,
                    Mode = mode,
                    FormatErrors = errors,
                },
                null,
                new InfrastructureExistingKeys());
        }

        if (!Enum.IsDefined(mode))
        {
            errors.Add($"Modo de importación «{mode}» no válido.");
        }

        if (mode == InfrastructureImportMode.ReplaceAll && incoming.Scope != InfrastructureExportScope.FullInfrastructure)
        {
            errors.Add("«Reemplazar toda la infraestructura» solo admite un backup completo: este archivo contiene un único rack. Usa «Combinar y sobrescribir».");
        }

        var replace = mode == InfrastructureImportMode.ReplaceAll;
        var changes = new List<InfrastructureEntityChangeDto>();

        var sites = Project("Locales", current.Sites, incoming.Sites, x => x.Id, replace, errors, changes, out var exSites);
        var floors = Project("Plantas", current.Floors, incoming.Floors, x => x.Id, replace, errors, changes, out var exFloors);
        var rooms = Project("Habitaciones", current.Rooms, incoming.Rooms, x => x.Id, replace, errors, changes, out var exRooms);
        var templates = Project("Plantillas de librería", current.DeviceTemplates, incoming.DeviceTemplates, x => x.Id, replace, errors, changes, out var exTemplates);
        var templatePorts = Project("Puertos de plantilla", current.TemplatePorts, incoming.TemplatePorts, x => (x.TemplateId, x.Face, x.Number), replace, errors, changes, out var exTemplatePorts);
        var networks = Project("Redes", current.Networks, incoming.Networks, x => x.Id, replace, errors, changes, out var exNetworks);
        var wlans = Project("WLAN", current.Wlans, incoming.Wlans, x => x.Id, replace, errors, changes, out var exWlans);
        var racks = Project("Racks", current.Racks, incoming.Racks, x => x.Id, replace, errors, changes, out var exRacks);
        var devices = Project("Equipos", current.Devices, incoming.Devices, x => x.Id, replace, errors, changes, out var exDevices);
        var ports = Project("Puertos", current.Ports, incoming.Ports, x => x.Id, replace, errors, changes, out var exPorts);
        var outlets = Project("Rosetas", current.Outlets, incoming.Outlets, x => x.Id, replace, errors, changes, out var exOutlets);
        var endpoints = Project("Equipos finales", current.Endpoints, incoming.Endpoints, x => x.Id, replace, errors, changes, out var exEndpoints);
        var connections = Project("Conexiones", current.Connections, incoming.Connections, x => x.Id, replace, errors, changes, out var exConnections);
        var cables = Project("Cables de plano", current.FloorPlanCables, incoming.FloorPlanCables, x => x.Id, replace, errors, changes, out var exCables);
        var assignments = Project("Asignaciones de red", current.PortAssignments, incoming.PortAssignments, x => x.Id, replace, errors, changes, out var exAssignments);

        CheckEmptyIds(incoming, errors);

        // --- Referencias rotas sobre el estado proyectado.
        foreach (var f in floors.Values) Ref(errors, sites.ContainsKey(f.SiteId), $"La planta «{f.Name}» referencia un local inexistente ({f.SiteId}).");
        foreach (var r in rooms.Values) Ref(errors, floors.ContainsKey(r.FloorId), $"La habitación «{r.Name}» referencia una planta inexistente ({r.FloorId}).");
        foreach (var tp in templatePorts.Values) Ref(errors, templates.ContainsKey(tp.TemplateId), $"Un puerto de plantilla referencia una plantilla inexistente ({tp.TemplateId}).");
        foreach (var w in wlans.Values) Ref(errors, networks.ContainsKey(w.NetworkId), $"La WLAN «{w.Ssid}» referencia una red inexistente ({w.NetworkId}).");
        foreach (var r in racks.Values) RefOpt(errors, r.FloorId, floors, $"El rack «{r.Name}» referencia una planta inexistente");
        foreach (var d in devices.Values)
        {
            Ref(errors, racks.ContainsKey(d.RackId), $"El equipo «{d.Name}» referencia un rack inexistente ({d.RackId}).");
            RefOpt(errors, d.TemplateId, templates, $"El equipo «{d.Name}» referencia una plantilla inexistente");
        }

        foreach (var p in ports.Values) Ref(errors, devices.ContainsKey(p.DeviceId), $"El puerto {p.Number.ToString(CultureInfo.InvariantCulture)} ({p.Id}) referencia un equipo inexistente ({p.DeviceId}).");
        foreach (var o in outlets.Values)
        {
            RefOpt(errors, o.FloorId, floors, $"La roseta «{o.Code}» referencia una planta inexistente");
            RefOpt(errors, o.RoomId, rooms, $"La roseta «{o.Code}» referencia una habitación inexistente");
        }

        foreach (var c in connections.Values)
        {
            var who = $"La conexión {c.Id}";
            RefOpt(errors, c.FromPortId, ports, $"{who} referencia un puerto de origen inexistente");
            RefOpt(errors, c.ToPortId, ports, $"{who} referencia un puerto de destino inexistente");
            RefOpt(errors, c.FromOutletId, outlets, $"{who} referencia una roseta de origen inexistente");
            RefOpt(errors, c.ToOutletId, outlets, $"{who} referencia una roseta de destino inexistente");
            RefOpt(errors, c.ToEndpointId, endpoints, $"{who} referencia un equipo final inexistente");
        }

        foreach (var cr in cables.Values)
        {
            Ref(errors, floors.ContainsKey(cr.FloorId), $"El cable de plano «{cr.Label}» referencia una planta inexistente ({cr.FloorId}).");
            RefOpt(errors, cr.FromPortId, ports, $"El cable de plano «{cr.Label}» referencia un puerto inexistente");
            RefOpt(errors, cr.ToOutletId, outlets, $"El cable de plano «{cr.Label}» referencia una roseta inexistente");
        }

        foreach (var a in assignments.Values)
        {
            Ref(errors, floors.ContainsKey(a.FloorId), $"La asignación de red «{a.Label}» referencia una planta inexistente ({a.FloorId}).");
            Ref(errors, networks.ContainsKey(a.NetworkId), $"La asignación de red «{a.Label}» referencia una red inexistente ({a.NetworkId}).");
            RefOpt(errors, a.PortId, ports, $"La asignación de red «{a.Label}» referencia un puerto inexistente");
            RefOpt(errors, a.OutletId, outlets, $"La asignación de red «{a.Label}» referencia una roseta inexistente");
        }

        // --- Restricciones únicas de SQLite (evitan que la transacción falle a mitad).
        Unique(errors, "Locales", sites.Values, x => x.Name, x => x.Id, k => $"nombre «{k}»");
        Unique(errors, "Plantas", floors.Values, x => (x.SiteId, x.Level), x => x.Id, k => $"nivel {k.Level} del local {k.SiteId}");
        Unique(errors, "Habitaciones", rooms.Values, x => (x.FloorId, x.Name), x => x.Id, k => $"nombre «{k.Name}» en la planta {k.FloorId}");
        Unique(errors, "Plantillas de librería", templates.Values, x => (x.Vendor, x.Model), x => x.Id, k => $"«{k.Vendor} {k.Model}»");
        Unique(errors, "Redes", networks.Values.Where(x => x.VlanTag is not null), x => x.VlanTag!.Value, x => x.Id, k => $"VLAN {k}");
        Unique(errors, "WLAN", wlans.Values, x => x.Ssid, x => x.Id, k => $"SSID «{k}»");
        Unique(errors, "Racks", racks.Values, x => x.Name, x => x.Id, k => $"nombre «{k}»");
        Unique(errors, "Equipos", devices.Values, x => (x.RackId, x.Name), x => x.Id, k => $"nombre «{k.Name}» en el rack {RackName(racks, k.RackId)}");
        Unique(errors, "Puertos", ports.Values, x => (x.DeviceId, x.Face, x.Number), x => x.Id, k => $"puerto {k.Face} {k.Number} del equipo {DeviceName(devices, k.DeviceId)}");
        Unique(errors, "Rosetas", outlets.Values, x => x.Code, x => x.Id, k => $"código «{k}»");
        Unique(errors, "Equipos finales", endpoints.Values, x => x.Name, x => x.Id, k => $"nombre «{k}»");
        Unique(errors, "Conexiones", connections.Values.Where(x => x.FromPortId is not null), x => x.FromPortId!.Value, x => x.Id, k => $"puerto de origen {k}");
        Unique(errors, "Conexiones", connections.Values.Where(x => x.ToPortId is not null), x => x.ToPortId!.Value, x => x.Id, k => $"puerto de destino {k}");
        Unique(errors, "Conexiones", connections.Values.Where(x => x.FromOutletId is not null), x => x.FromOutletId!.Value, x => x.Id, k => $"roseta de origen {k}");
        Unique(errors, "Conexiones", connections.Values.Where(x => x.ToOutletId is not null), x => x.ToOutletId!.Value, x => x.Id, k => $"roseta de destino {k}");
        Unique(errors, "Conexiones", connections.Values.Where(x => x.ToEndpointId is not null), x => x.ToEndpointId!.Value, x => x.Id, k => $"equipo final {k}");

        // --- Validación topológica del estado proyectado (antes de tocar SQLite).
        var snapshot = BuildSnapshot(racks.Values, devices.Values, ports.Values, outlets.Values, endpoints.Values, connections.Values);
        var validation = new TopologyValidator(snapshot).ValidateSnapshot();

        if (errors.Count > MaxFormatErrors)
        {
            var extra = errors.Count - MaxFormatErrors;
            errors.RemoveRange(MaxFormatErrors, extra);
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"… y {extra} error(es) más."));
        }

        InfrastructureEntityChangeDto Row(string label) => changes.First(c => c.Entity == label);
        var rackRow = Row("Racks");
        var deviceRow = Row("Equipos");
        var portRow = Row("Puertos");
        var outletRow = Row("Rosetas");
        var endpointRow = Row("Equipos finales");
        var connectionRow = Row("Conexiones");

        var summary = new InfrastructureImportSummaryDto
        {
            SourceFormat = read.SourceFormat,
            SchemaVersion = read.SchemaVersion,
            Scope = incoming.Scope,
            Mode = mode,
            ExportedAtUtc = incoming.ExportedAtUtc == default ? null : incoming.ExportedAtUtc,
            SourceRackId = incoming.SourceRackId,
            SourceRackName = incoming.SourceRackId is { } srid ? incoming.Racks.FirstOrDefault(r => r.Id == srid)?.Name : null,
            RacksToCreate = rackRow.ToCreate,
            RacksToOverwrite = rackRow.ToOverwrite,
            DevicesToCreate = deviceRow.ToCreate,
            DevicesToOverwrite = deviceRow.ToOverwrite,
            PortsToCreate = portRow.ToCreate,
            PortsToOverwrite = portRow.ToOverwrite,
            OutletsToCreate = outletRow.ToCreate,
            OutletsToOverwrite = outletRow.ToOverwrite,
            EndpointsToCreate = endpointRow.ToCreate,
            EndpointsToOverwrite = endpointRow.ToOverwrite,
            ConnectionsToCreate = connectionRow.ToCreate,
            ConnectionsToOverwrite = connectionRow.ToOverwrite,
            Changes = changes,
            FormatErrors = errors,
            Validation = validation,
        };

        var existing = new InfrastructureExistingKeys
        {
            Sites = exSites, Floors = exFloors, Rooms = exRooms, DeviceTemplates = exTemplates, TemplatePorts = exTemplatePorts,
            Networks = exNetworks, Wlans = exWlans, Racks = exRacks, Devices = exDevices, Ports = exPorts, Outlets = exOutlets,
            Endpoints = exEndpoints, Connections = exConnections, FloorPlanCables = exCables, PortAssignments = exAssignments,
        };

        return new InfrastructureImportAnalysis(summary, incoming, existing);
    }

    /// <summary>Construye el snapshot de validación con el mismo criterio que <c>SqliteTopologyValidationSource</c>.</summary>
    internal static TopologyValidationSnapshot BuildSnapshot(
        IEnumerable<RackExportDto> racks,
        IEnumerable<DeviceExportDto> devices,
        IEnumerable<PortExportDto> ports,
        IEnumerable<OutletExportDto> outlets,
        IEnumerable<EndpointExportDto> endpoints,
        IEnumerable<ConnectionExportDto> connections)
        => new(
            racks.Select(r => new TopologyRack(r.Id, r.Name, r.HeightU)).ToList(),
            devices.Select(d => new TopologyDevice(d.Id, d.RackId, d.Name, d.Kind, d.PositionU, d.HeightU, d.PoeBudgetWatts, null, null)).ToList(),
            ports.Select(p => new TopologyPort(p.Id, p.DeviceId, p.Face, p.Number, p.Medium, p.PoE, p.State, p.Label)).ToList(),
            outlets.Select(o => new TopologyOutlet(o.Id, o.Code)).ToList(),
            endpoints.Select(e => new TopologyEndpoint(e.Id, e.Name, e.Ip, e.Mac, e.PoeDrawWatts, e.PoeDrawWatts is > 0)).ToList(),
            connections.Select(c => new TopologyConnection(c.Id, Map(c.Kind), c.FromPortId, c.ToPortId, c.FromOutletId, c.ToOutletId, c.ToEndpointId)).ToList());

    private static TopologyConnectionKind Map(InfrastructureConnectionKind kind) => kind switch
    {
        InfrastructureConnectionKind.StructuredCabling => TopologyConnectionKind.StructuredCabling,
        InfrastructureConnectionKind.UserDrop => TopologyConnectionKind.UserDrop,
        _ => TopologyConnectionKind.PatchCable,
    };

    private static Dictionary<TKey, T> Project<TKey, T>(
        string label,
        IReadOnlyList<T> current,
        IReadOnlyList<T> incoming,
        Func<T, TKey> key,
        bool replaceAll,
        List<string> errors,
        List<InfrastructureEntityChangeDto> changes,
        out HashSet<TKey> existing)
        where TKey : notnull
    {
        existing = new HashSet<TKey>(current.Select(key));
        var projected = new Dictionary<TKey, T>();
        if (!replaceAll)
        {
            foreach (var row in current) projected[key(row)] = row;
        }

        var seen = new HashSet<TKey>();
        int create = 0, overwrite = 0;
        foreach (var row in incoming)
        {
            var k = key(row);
            if (!seen.Add(k))
            {
                errors.Add($"{label}: la clave {k} aparece más de una vez en el archivo.");
                continue;
            }

            if (existing.Contains(k)) overwrite++;
            else create++;
            projected[k] = row;
        }

        var delete = replaceAll ? existing.Count(k => !seen.Contains(k)) : 0;
        changes.Add(new InfrastructureEntityChangeDto(label, create, overwrite, delete));
        return projected;
    }

    private static void CheckEmptyIds(InfrastructureExportPackage p, List<string> errors)
    {
        void Check(string label, IEnumerable<Guid> ids)
        {
            var count = ids.Count(id => id == Guid.Empty);
            if (count > 0) errors.Add(string.Create(CultureInfo.InvariantCulture, $"{label}: {count} elemento(s) sin ID."));
        }

        Check("Locales", p.Sites.Select(x => x.Id));
        Check("Plantas", p.Floors.Select(x => x.Id));
        Check("Habitaciones", p.Rooms.Select(x => x.Id));
        Check("Plantillas de librería", p.DeviceTemplates.Select(x => x.Id));
        Check("Redes", p.Networks.Select(x => x.Id));
        Check("WLAN", p.Wlans.Select(x => x.Id));
        Check("Racks", p.Racks.Select(x => x.Id));
        Check("Equipos", p.Devices.Select(x => x.Id));
        Check("Puertos", p.Ports.Select(x => x.Id));
        Check("Rosetas", p.Outlets.Select(x => x.Id));
        Check("Equipos finales", p.Endpoints.Select(x => x.Id));
        Check("Conexiones", p.Connections.Select(x => x.Id));
        Check("Cables de plano", p.FloorPlanCables.Select(x => x.Id));
        Check("Asignaciones de red", p.PortAssignments.Select(x => x.Id));
    }

    private static void Ref(List<string> errors, bool ok, string message)
    {
        if (!ok) errors.Add(message);
    }

    private static void RefOpt<T>(List<string> errors, Guid? id, Dictionary<Guid, T> targets, string message)
    {
        if (id is { } value && !targets.ContainsKey(value)) errors.Add($"{message} ({value}).");
    }

    private static void Unique<T, TKey>(List<string> errors, string label, IEnumerable<T> rows, Func<T, TKey> key, Func<T, Guid> id, Func<TKey, string> describe)
        where TKey : notnull
    {
        foreach (var group in rows.GroupBy(key).Where(g => g.Count() > 1))
        {
            var ids = string.Join(", ", group.Select(id).OrderBy(g => g));
            errors.Add($"{label}: {describe(group.Key)} está repetido (IDs {ids}).");
        }
    }

    private static string RackName(Dictionary<Guid, RackExportDto> racks, Guid id) => racks.TryGetValue(id, out var r) ? $"«{r.Name}»" : id.ToString();

    private static string DeviceName(Dictionary<Guid, DeviceExportDto> devices, Guid id) => devices.TryGetValue(id, out var d) ? $"«{d.Name}»" : id.ToString();
}
