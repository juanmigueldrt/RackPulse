using System.Security.Cryptography;
using System.Text;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Mock;

/// <summary>
/// Estado compartido en memoria de los módulos de la Fase 1 UI (locales, planos, racks por caras, redes,
/// librería, proyectos, usuarios, configuración, pagos y actividad). Se siembra de forma determinista
/// (GUID derivados de claves estables, sin <see cref="Random"/>) a partir de los racks, puertos, rosetas
/// y trazas de <see cref="MockNetworkDataService"/>, para que todas las pantallas cuadren entre sí.
/// Todo acceso al estado debe hacerse dentro de <c>lock (store.Gate)</c>. Nunca toca disco ni base de datos.
/// </summary>
public sealed partial class MockWorkspaceStore
{
    /// <summary>Usuario que firma los cambios hechos desde la UI en la Fase 1 (Laura Gómez, administradora).</summary>
    internal const string ActingUserName = "Laura Gómez";

    /// <summary>Cerrojo único que protege todo el estado.</summary>
    public object Gate { get; } = new();

    internal List<SiteState> Sites { get; } = new();
    internal List<FloorDto> Floors { get; } = new();
    internal List<RoomDto> Rooms { get; } = new();
    internal Dictionary<FloorId, List<RackPlacementDto>> RackPlacements { get; } = new();
    internal Dictionary<FloorId, List<OutletPlacementDto>> OutletPlacements { get; } = new();
    internal Dictionary<FloorId, List<CableRunDto>> CableRuns { get; } = new();
    internal List<RackState> Racks { get; } = new();
    internal Dictionary<PortId, PortTraceDto> Traces { get; } = new();
    internal List<WallOutletDto> Outlets { get; } = new();
    internal List<EndpointDeviceDto> Endpoints { get; } = new();
    internal List<NetworkDto> Networks { get; } = new();
    internal List<WlanDto> Wlans { get; } = new();
    internal Dictionary<FloorId, List<PortAssignmentDto>> PortAssignments { get; } = new();
    internal List<DeviceTemplateDto> Templates { get; } = new();
    internal List<ProjectDto> Projects { get; } = new();
    internal List<UserDto> Users { get; } = new();
    internal List<RoleDto> Roles { get; } = new();
    internal MapSettingsDto MapSettings { get; set; }
    internal List<PlanDto> Plans { get; } = new();
    internal List<CustomerDto> Customers { get; } = new();
    internal List<InvoiceDto> Invoices { get; } = new();
    internal List<ActivityEntryDto> Activity { get; } = new();

    /// <summary>Crea el almacén con un servicio de red propio (mismos datos deterministas que el registrado en DI).</summary>
    public MockWorkspaceStore() : this(new MockNetworkDataService())
    {
    }

    /// <summary>Crea el almacén sembrado a partir de los racks, rosetas y trazas del servicio de red simulado.</summary>
    /// <param name="network">Servicio de red simulado de la Fase 1.</param>
    public MockWorkspaceStore(MockNetworkDataService network)
    {
        ArgumentNullException.ThrowIfNull(network);
        MapSettings = DefaultMapSettings();
        SeedRacks(network);
        SeedSites();
        SeedNetworks();
        SeedPortAssignments();
        SeedTemplates();
        SeedUsers();
        SeedProjects();
        SeedBilling();
        SeedActivity();
    }

    // ------------------------------------------------------------------ estado mutable interno

    /// <summary>Local con sus datos editables.</summary>
    internal sealed record SiteState(SiteId Id, string Name, string Address, string City, string Status, GeoPoint Location, string? Notes);

    /// <summary>Rack con sus dos caras. Un mismo equipo aparece en ambas caras con el mismo <see cref="DeviceId"/>.</summary>
    internal sealed class RackState
    {
        public RackState(RackId id, string name, string location, int heightU)
        {
            Id = id;
            Name = name;
            Location = location;
            HeightU = heightU;
        }

        public RackId Id { get; }
        public string Name { get; }
        public string Location { get; set; }
        public int HeightU { get; }
        public List<RackDeviceDto> Front { get; } = new();
        public List<RackDeviceDto> Back { get; } = new();

        public List<RackDeviceDto> FaceList(RackFace face) => face == RackFace.Front ? Front : Back;
    }

    // ------------------------------------------------------------------ utilidades compartidas por los servicios

    /// <summary>Añade una entrada de actividad firmada por el usuario actual. Llamar dentro del cerrojo.</summary>
    internal ActivityEntryDto Log(ActivitySeverity severity, ActivityCategory category, string message, string? target = null, string? userName = null)
    {
        var name = userName ?? ActingUserName;
        var user = Users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.Ordinal));
        var entry = new ActivityEntryDto(
            new ActivityEntryId(Guid.NewGuid()), DateTimeOffset.Now, severity, category, user?.Id, name, message, target);
        Activity.Add(entry);
        return entry;
    }

    /// <summary>Busca el rack de un identificador o lanza <see cref="KeyNotFoundException"/>.</summary>
    internal RackState RackOf(RackId id)
        => Racks.FirstOrDefault(r => r.Id == id) ?? throw new KeyNotFoundException($"No existe el rack {id.Value}.");

    /// <summary>Planta donde está colocado un rack, o nulo.</summary>
    internal FloorId? FloorOfRack(RackId id)
    {
        foreach (var (floor, list) in RackPlacements)
        {
            if (list.Any(p => p.RackId == id)) return floor;
        }
        return null;
    }

    /// <summary>Habitación que contiene un punto de una planta, o nulo.</summary>
    internal RoomDto? RoomAt(FloorId floor, PlanPoint p)
        => Rooms.FirstOrDefault(r => r.FloorId == floor && Contains(r.Outline, p));

    /// <summary>Superficie de una habitación en m² (fórmula del área de Gauss).</summary>
    internal double AreaM2(RoomDto room)
    {
        var floor = Floors.First(f => f.Id == room.FloorId);
        double sum = 0;
        var pts = room.Outline;
        for (var i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Round(Math.Abs(sum) / 2 / (floor.PxPerMeter * floor.PxPerMeter), 1);
    }

    /// <summary>Resuelve "Equipo · Puerto N" de cualquier puerto de cualquier cara.</summary>
    internal string? PortLabel(PortId id)
    {
        foreach (var rack in Racks)
        {
            foreach (var device in rack.Front.Concat(rack.Back))
            {
                var port = device.Ports.FirstOrDefault(p => p.Id == id);
                if (port is not null) return $"{device.Name} · Puerto {port.Number}";
            }
        }
        return null;
    }

    private static bool Contains(IReadOnlyList<PlanPoint> poly, PlanPoint p)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>GUID determinista derivado de una clave estable (SHA-256 truncado a 128 bits).</summary>
    internal static Guid Det(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("rackpulse/workspace/" + key));
        return new Guid(hash[..16]);
    }

    /// <summary>Rectángulo ortogonal como contorno de habitación.</summary>
    private static IReadOnlyList<PlanPoint> Rect(double x, double y, double w, double h)
        => new[] { new PlanPoint(x, y), new PlanPoint(x + w, y), new PlanPoint(x + w, y + h), new PlanPoint(x, y + h) };

    /// <summary>Configuración de mapa libre por defecto (MapLibre GL + OpenStreetMap, centrado en Madrid).</summary>
    internal static MapSettingsDto DefaultMapSettings() => new(
        MapProvider.MapLibreVector,
        "https://demotiles.maplibre.org/style.json",
        "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
        "© OpenStreetMap contributors",
        new GeoPoint(40.4168, -3.7038),
        6);
}
