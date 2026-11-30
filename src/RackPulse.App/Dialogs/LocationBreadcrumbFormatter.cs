using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Migas de ubicación «Sitio › Planta › Sala» (P2 · ORC-220) para el diálogo de cableado: un único formato y un
/// índice en memoria resuelto con <see cref="ISiteQueryService"/> (locales → plantas → plano de cada planta).
/// </summary>
public static class LocationBreadcrumbFormatter
{
    /// <summary>Separador uniforme entre segmentos.</summary>
    public const string Separator = " › ";

    /// <summary>
    /// Une los segmentos no vacíos (recortados) con <see cref="Separator"/>; nulo si no queda ninguno.
    /// </summary>
    public static string? Format(params string?[] segments)
    {
        if (segments is null || segments.Length == 0)
        {
            return null;
        }

        var parts = segments
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .ToArray();
        return parts.Length == 0 ? null : string.Join(Separator, parts);
    }

    /// <summary>
    /// Lee la jerarquía completa y construye el índice de rutas. Nunca lanza por un fallo de lectura: sin servicio o
    /// con error devuelve lo que se haya podido resolver (como mínimo <see cref="LocationBreadcrumbIndex.Empty"/>),
    /// para que el diálogo de cableado se abra igualmente, solo que sin migas.
    /// </summary>
    public static async Task<LocationBreadcrumbIndex> LoadIndexAsync(ISiteQueryService? sites, CancellationToken ct = default)
    {
        if (sites is null)
        {
            return LocationBreadcrumbIndex.Empty;
        }

        var index = new LocationBreadcrumbIndex();
        try
        {
            foreach (var site in await sites.GetSitesAsync(ct).ConfigureAwait(false))
            {
                index.AddSite(site.Id, Format(site.Name));
                foreach (var floor in await sites.GetFloorsAsync(site.Id, ct).ConfigureAwait(false))
                {
                    index.AddFloor(floor.Id, Format(site.Name, floor.Name));
                    var plan = await sites.GetFloorPlanAsync(floor.Id, ct).ConfigureAwait(false);
                    if (plan is null)
                    {
                        continue;
                    }

                    // La sala DEFAULT no va en Rooms (ni aporta contexto): esos elementos quedan en «Sitio › Planta».
                    var roomNames = new Dictionary<RoomId, string>();
                    foreach (var room in plan.Rooms)
                    {
                        if (!room.IsDefault && !string.IsNullOrWhiteSpace(room.Name))
                        {
                            roomNames[room.Id] = room.Name;
                            index.AddRoom(room.Id, Format(site.Name, floor.Name, room.Name));
                        }
                    }

                    string? PathFor(RoomId? roomId) => Format(
                        site.Name,
                        floor.Name,
                        roomId is RoomId id && roomNames.TryGetValue(id, out var roomName) ? roomName : null);

                    foreach (var rack in plan.Racks)
                    {
                        index.AddRack(rack.RackId, PathFor(rack.RoomId));
                    }

                    foreach (var outlet in plan.Outlets)
                    {
                        index.AddOutlet(outlet.OutletId, outlet.Code, PathFor(outlet.RoomId));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LocationBreadcrumbFormatter: no se pudo resolver la ubicación: {ex.Message}");
        }

        return index;
    }
}

/// <summary>Rutas «Sitio › Planta › Sala» ya formateadas, por identificador; nulo si el elemento no está ubicado.</summary>
public sealed class LocationBreadcrumbIndex
{
    private readonly Dictionary<SiteId, string> _sites = new();
    private readonly Dictionary<FloorId, string> _floors = new();
    private readonly Dictionary<RoomId, string> _rooms = new();
    private readonly Dictionary<RackId, string> _racks = new();
    private readonly Dictionary<OutletId, string> _outlets = new();
    private readonly Dictionary<string, string> _outletsByCode = new(StringComparer.OrdinalIgnoreCase);

    internal LocationBreadcrumbIndex()
    {
    }

    /// <summary>Índice vacío (sin <see cref="ISiteQueryService"/> o sin datos).</summary>
    public static LocationBreadcrumbIndex Empty { get; } = new();

    /// <summary>«Sitio».</summary>
    public string? ForSite(SiteId siteId) => _sites.GetValueOrDefault(siteId);

    /// <summary>«Sitio › Planta».</summary>
    public string? ForFloor(FloorId floorId) => _floors.GetValueOrDefault(floorId);

    /// <summary>«Sitio › Planta › Sala».</summary>
    public string? ForRoom(RoomId roomId) => _rooms.GetValueOrDefault(roomId);

    /// <summary>Ruta del rack colocado en un plano.</summary>
    public string? ForRack(RackId rackId) => _racks.GetValueOrDefault(rackId);

    /// <summary>Ruta de la roseta colocada en un plano.</summary>
    public string? ForOutlet(OutletId outletId) => _outlets.GetValueOrDefault(outletId);

    /// <summary>Ruta de la roseta por su código (los equipos finales solo conocen el código de su roseta).</summary>
    public string? ForOutletCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : _outletsByCode.GetValueOrDefault(code.Trim());

    /// <summary>Ruta del equipo final: la de la roseta a la que está conectado, o nulo si no lo está.</summary>
    public string? ForEndpoint(EndpointDeviceDto endpoint) => ForOutletCode(endpoint?.OutletCode);

    internal void AddSite(SiteId id, string? path) => Add(_sites, id, path);

    internal void AddFloor(FloorId id, string? path) => Add(_floors, id, path);

    internal void AddRoom(RoomId id, string? path) => Add(_rooms, id, path);

    internal void AddRack(RackId id, string? path) => Add(_racks, id, path);

    internal void AddOutlet(OutletId id, string? code, string? path)
    {
        Add(_outlets, id, path);
        if (path is not null && !string.IsNullOrWhiteSpace(code))
        {
            _outletsByCode.TryAdd(code.Trim(), path);
        }
    }

    private static void Add<TKey>(Dictionary<TKey, string> map, TKey id, string? path)
        where TKey : notnull
    {
        if (path is not null)
        {
            map.TryAdd(id, path);
        }
    }
}
