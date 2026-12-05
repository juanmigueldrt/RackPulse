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
    public HashSet<Guid> Furniture { get; init; } = new();
    public HashSet<Guid> Walls { get; init; } = new();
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
            return UnreadableAnalysis(read, mode, errors);
        }

        CheckMode(incoming, mode, errors);

        // --- Estado final proyectado (orden de secciones = orden de «Changes» y de los errores).
        var changes = new List<InfrastructureEntityChangeDto>();
        var state = ProjectedState.Create(current, incoming, mode == InfrastructureImportMode.ReplaceAll, errors, changes);

        CheckEmptyIds(incoming, errors);

        // --- Referencias rotas sobre el estado proyectado.
        CheckHierarchyReferences(state, errors);
        CheckInventoryReferences(state, errors);
        CheckCablingReferences(state, errors);

        // --- Restricciones únicas de SQLite (evitan que la transacción falle a mitad).
        CheckUniqueConstraints(state, errors);

        // --- Validación topológica del estado proyectado (antes de tocar SQLite).
        var snapshot = BuildSnapshot(state.Racks.Values, state.Devices.Values, state.Ports.Values, state.Outlets.Values, state.Endpoints.Values, state.Connections.Values);
        var validation = new TopologyValidator(snapshot).ValidateSnapshot();

        TruncateErrors(errors);

        var summary = BuildSummary(read, incoming, mode, changes, errors, validation);
        return new InfrastructureImportAnalysis(summary, incoming, state.Existing);
    }

    /// <summary>Documento ilegible: solo errores de formato, sin cambios ni claves existentes.</summary>
    private static InfrastructureImportAnalysis UnreadableAnalysis(InfrastructurePackageReadResult read, InfrastructureImportMode mode, List<string> errors)
        => new(
            new InfrastructureImportSummaryDto
            {
                SourceFormat = read.SourceFormat,
                SchemaVersion = read.SchemaVersion,
                Mode = mode,
                FormatErrors = errors,
            },
            null,
            new InfrastructureExistingKeys());

    private static void CheckMode(InfrastructureExportPackage incoming, InfrastructureImportMode mode, List<string> errors)
    {
        if (!Enum.IsDefined(mode))
        {
            errors.Add($"Modo de importación «{mode}» no válido.");
        }

        if (mode == InfrastructureImportMode.ReplaceAll && incoming.Scope != InfrastructureExportScope.FullInfrastructure)
        {
            errors.Add("«Reemplazar toda la infraestructura» solo admite un backup completo: este archivo contiene un único rack. Usa «Combinar y sobrescribir».");
        }
    }

    /// <summary>Locales → plantas → habitaciones, plantillas, redes y racks.</summary>
    private static void CheckHierarchyReferences(ProjectedState s, List<string> errors)
    {
        foreach (var f in s.Floors.Values) Ref(errors, s.Sites.ContainsKey(f.SiteId), $"La planta «{f.Name}» referencia un local inexistente ({f.SiteId}).");
        foreach (var r in s.Rooms.Values) Ref(errors, s.Floors.ContainsKey(r.FloorId), $"La habitación «{r.Name}» referencia una planta inexistente ({r.FloorId}).");
        foreach (var fu in s.Furniture.Values)
        {
            Ref(errors, s.Floors.ContainsKey(fu.FloorId), $"El mueble «{fu.Kind}» referencia una planta inexistente ({fu.FloorId}).");
            RefOpt(errors, fu.RoomId, s.Rooms, $"El mueble «{fu.Kind}» referencia una habitación inexistente");
        }
        foreach (var wl in s.Walls.Values) Ref(errors, s.Floors.ContainsKey(wl.FloorId), $"Una pared referencia una planta inexistente ({wl.FloorId}).");
        foreach (var tp in s.TemplatePorts.Values) Ref(errors, s.Templates.ContainsKey(tp.TemplateId), $"Un puerto de plantilla referencia una plantilla inexistente ({tp.TemplateId}).");
        foreach (var w in s.Wlans.Values) Ref(errors, s.Networks.ContainsKey(w.NetworkId), $"La WLAN «{w.Ssid}» referencia una red inexistente ({w.NetworkId}).");
        foreach (var r in s.Racks.Values) RefOpt(errors, r.FloorId, s.Floors, $"El rack «{r.Name}» referencia una planta inexistente");
    }

    /// <summary>Equipos, puertos y rosetas.</summary>
    private static void CheckInventoryReferences(ProjectedState s, List<string> errors)
    {
        foreach (var d in s.Devices.Values)
        {
            Ref(errors, s.Racks.ContainsKey(d.RackId), $"El equipo «{d.Name}» referencia un rack inexistente ({d.RackId}).");
            RefOpt(errors, d.TemplateId, s.Templates, $"El equipo «{d.Name}» referencia una plantilla inexistente");
        }

        foreach (var p in s.Ports.Values) Ref(errors, s.Devices.ContainsKey(p.DeviceId), $"El puerto {p.Number.ToString(CultureInfo.InvariantCulture)} ({p.Id}) referencia un equipo inexistente ({p.DeviceId}).");
        foreach (var o in s.Outlets.Values)
        {
            RefOpt(errors, o.FloorId, s.Floors, $"La roseta «{o.Code}» referencia una planta inexistente");
            RefOpt(errors, o.RoomId, s.Rooms, $"La roseta «{o.Code}» referencia una habitación inexistente");
        }
    }

    /// <summary>Conexiones, cables de plano y asignaciones de red.</summary>
    private static void CheckCablingReferences(ProjectedState s, List<string> errors)
    {
        foreach (var c in s.Connections.Values)
        {
            var who = $"La conexión {c.Id}";
            RefOpt(errors, c.FromPortId, s.Ports, $"{who} referencia un puerto de origen inexistente");
            RefOpt(errors, c.ToPortId, s.Ports, $"{who} referencia un puerto de destino inexistente");
            RefOpt(errors, c.FromOutletId, s.Outlets, $"{who} referencia una roseta de origen inexistente");
            RefOpt(errors, c.ToOutletId, s.Outlets, $"{who} referencia una roseta de destino inexistente");
            RefOpt(errors, c.ToEndpointId, s.Endpoints, $"{who} referencia un equipo final inexistente");
        }

        foreach (var cr in s.Cables.Values)
        {
            Ref(errors, s.Floors.ContainsKey(cr.FloorId), $"El cable de plano «{cr.Label}» referencia una planta inexistente ({cr.FloorId}).");
            RefOpt(errors, cr.FromPortId, s.Ports, $"El cable de plano «{cr.Label}» referencia un puerto inexistente");
            RefOpt(errors, cr.ToOutletId, s.Outlets, $"El cable de plano «{cr.Label}» referencia una roseta inexistente");
        }

        foreach (var a in s.Assignments.Values)
        {
            Ref(errors, s.Floors.ContainsKey(a.FloorId), $"La asignación de red «{a.Label}» referencia una planta inexistente ({a.FloorId}).");
            Ref(errors, s.Networks.ContainsKey(a.NetworkId), $"La asignación de red «{a.Label}» referencia una red inexistente ({a.NetworkId}).");
            RefOpt(errors, a.PortId, s.Ports, $"La asignación de red «{a.Label}» referencia un puerto inexistente");
            RefOpt(errors, a.OutletId, s.Outlets, $"La asignación de red «{a.Label}» referencia una roseta inexistente");
        }
    }

    private static void CheckUniqueConstraints(ProjectedState s, List<string> errors)
    {
        Unique(errors, "Locales", s.Sites.Values, x => x.Name, x => x.Id, k => $"nombre «{k}»");
        Unique(errors, "Plantas", s.Floors.Values, x => (x.SiteId, x.Level), x => x.Id, k => $"nivel {k.Level} del local {k.SiteId}");
        Unique(errors, "Habitaciones", s.Rooms.Values, x => (x.FloorId, x.Name), x => x.Id, k => $"nombre «{k.Name}» en la planta {k.FloorId}");
        Unique(errors, "Plantillas de librería", s.Templates.Values, x => (x.Vendor, x.Model), x => x.Id, k => $"«{k.Vendor} {k.Model}»");
        Unique(errors, "Redes", s.Networks.Values.Where(x => x.VlanTag is not null), x => x.VlanTag!.Value, x => x.Id, k => $"VLAN {k}");
        Unique(errors, "WLAN", s.Wlans.Values, x => x.Ssid, x => x.Id, k => $"SSID «{k}»");
        Unique(errors, "Racks", s.Racks.Values, x => x.Name, x => x.Id, k => $"nombre «{k}»");
        Unique(errors, "Equipos", s.Devices.Values, x => (x.RackId, x.Name), x => x.Id, k => $"nombre «{k.Name}» en el rack {RackName(s.Racks, k.RackId)}");
        Unique(errors, "Puertos", s.Ports.Values, x => (x.DeviceId, x.Face, x.Number), x => x.Id, k => $"puerto {k.Face} {k.Number} del equipo {DeviceName(s.Devices, k.DeviceId)}");
        Unique(errors, "Rosetas", s.Outlets.Values, x => x.Code, x => x.Id, k => $"código «{k}»");
        Unique(errors, "Equipos finales", s.Endpoints.Values, x => x.Name, x => x.Id, k => $"nombre «{k}»");
        CheckUniqueConnectionEnds(s.Connections.Values, errors);
    }

    /// <summary>Cada extremo (puerto, roseta o equipo final) admite una sola conexión por sentido.</summary>
    private static void CheckUniqueConnectionEnds(IEnumerable<ConnectionExportDto> connections, List<string> errors)
    {
        Unique(errors, "Conexiones", connections.Where(x => x.FromPortId is not null), x => x.FromPortId!.Value, x => x.Id, k => $"puerto de origen {k}");
        Unique(errors, "Conexiones", connections.Where(x => x.ToPortId is not null), x => x.ToPortId!.Value, x => x.Id, k => $"puerto de destino {k}");
        Unique(errors, "Conexiones", connections.Where(x => x.FromOutletId is not null), x => x.FromOutletId!.Value, x => x.Id, k => $"roseta de origen {k}");
        Unique(errors, "Conexiones", connections.Where(x => x.ToOutletId is not null), x => x.ToOutletId!.Value, x => x.Id, k => $"roseta de destino {k}");
        Unique(errors, "Conexiones", connections.Where(x => x.ToEndpointId is not null), x => x.ToEndpointId!.Value, x => x.Id, k => $"equipo final {k}");
    }

    /// <summary>Limita la lista a <see cref="MaxFormatErrors"/> entradas más una línea con el número omitido.</summary>
    private static void TruncateErrors(List<string> errors)
    {
        if (errors.Count <= MaxFormatErrors) return;

        var extra = errors.Count - MaxFormatErrors;
        errors.RemoveRange(MaxFormatErrors, extra);
        errors.Add(string.Create(CultureInfo.InvariantCulture, $"… y {extra} error(es) más."));
    }

    private static InfrastructureImportSummaryDto BuildSummary(
        InfrastructurePackageReadResult read,
        InfrastructureExportPackage incoming,
        InfrastructureImportMode mode,
        List<InfrastructureEntityChangeDto> changes,
        List<string> errors,
        TopologyValidationResult validation)
    {
        InfrastructureEntityChangeDto Row(string label) => changes.First(c => c.Entity == label);
        var rackRow = Row("Racks");
        var deviceRow = Row("Equipos");
        var portRow = Row("Puertos");
        var outletRow = Row("Rosetas");
        var endpointRow = Row("Equipos finales");
        var connectionRow = Row("Conexiones");

        return new InfrastructureImportSummaryDto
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
    }

    /// <summary>
    /// Estado final proyectado por sección (BD + paquete, o solo paquete en «Reemplazar») y claves ya existentes en BD.
    /// </summary>
    private sealed class ProjectedState
    {
        public required Dictionary<Guid, SiteExportDto> Sites { get; init; }
        public required Dictionary<Guid, FloorExportDto> Floors { get; init; }
        public required Dictionary<Guid, RoomExportDto> Rooms { get; init; }
        public required Dictionary<Guid, FurnitureExportDto> Furniture { get; init; }
        public required Dictionary<Guid, FloorPlanWallExportDto> Walls { get; init; }
        public required Dictionary<Guid, DeviceTemplateExportDto> Templates { get; init; }
        public required Dictionary<(Guid TemplateId, RackFace Face, int Number), TemplatePortExportDto> TemplatePorts { get; init; }
        public required Dictionary<Guid, NetworkExportDto> Networks { get; init; }
        public required Dictionary<Guid, WlanExportDto> Wlans { get; init; }
        public required Dictionary<Guid, RackExportDto> Racks { get; init; }
        public required Dictionary<Guid, DeviceExportDto> Devices { get; init; }
        public required Dictionary<Guid, PortExportDto> Ports { get; init; }
        public required Dictionary<Guid, OutletExportDto> Outlets { get; init; }
        public required Dictionary<Guid, EndpointExportDto> Endpoints { get; init; }
        public required Dictionary<Guid, ConnectionExportDto> Connections { get; init; }
        public required Dictionary<Guid, CableRunExportDto> Cables { get; init; }
        public required Dictionary<Guid, PortAssignmentExportDto> Assignments { get; init; }
        public required InfrastructureExistingKeys Existing { get; init; }

        /// <summary>Proyecta todas las secciones en el orden canónico (añade una fila de cambios por sección).</summary>
        public static ProjectedState Create(
            InfrastructureExportPackage current,
            InfrastructureExportPackage incoming,
            bool replace,
            List<string> errors,
            List<InfrastructureEntityChangeDto> changes)
        {
            var sites = Project("Locales", current.Sites, incoming.Sites, x => x.Id, replace, errors, changes, out var exSites);
            var floors = Project("Plantas", current.Floors, incoming.Floors, x => x.Id, replace, errors, changes, out var exFloors);
            var rooms = Project("Habitaciones", current.Rooms, incoming.Rooms, x => x.Id, replace, errors, changes, out var exRooms);
            var furniture = Project("Mobiliario", current.Furniture, incoming.Furniture, x => x.Id, replace, errors, changes, out var exFurniture);
            var walls = Project("Paredes", current.Walls, incoming.Walls, x => x.Id, replace, errors, changes, out var exWalls);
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

            return new ProjectedState
            {
                Sites = sites, Floors = floors, Rooms = rooms, Furniture = furniture, Walls = walls, Templates = templates, TemplatePorts = templatePorts,
                Networks = networks, Wlans = wlans, Racks = racks, Devices = devices, Ports = ports, Outlets = outlets,
                Endpoints = endpoints, Connections = connections, Cables = cables, Assignments = assignments,
                Existing = new InfrastructureExistingKeys
                {
                    Sites = exSites, Floors = exFloors, Rooms = exRooms, Furniture = exFurniture, Walls = exWalls, DeviceTemplates = exTemplates, TemplatePorts = exTemplatePorts,
                    Networks = exNetworks, Wlans = exWlans, Racks = exRacks, Devices = exDevices, Ports = exPorts, Outlets = exOutlets,
                    Endpoints = exEndpoints, Connections = exConnections, FloorPlanCables = exCables, PortAssignments = exAssignments,
                },
            };
        }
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
        Check("Mobiliario", p.Furniture.Select(x => x.Id));
        Check("Paredes", p.Walls.Select(x => x.Id));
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
