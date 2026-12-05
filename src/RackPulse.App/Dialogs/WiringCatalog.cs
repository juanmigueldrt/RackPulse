using RackPulse.App.Services;
using System.Globalization;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Dialogs;

/// <summary>Destino seleccionable en los selectores de cableado (puerto, roseta o equipo final).</summary>
public sealed class WiringTarget
{
    public WiringTarget(TopologyNodeRef node, string title, string subtitle, string badge, bool isOccupied, string occupancyText, int sortGroup)
    {
        Node = node;
        Title = title;
        Subtitle = subtitle;
        Badge = badge;
        IsOccupied = isOccupied;
        OccupancyText = occupancyText;
        SortGroup = sortGroup;
        SearchText = string.Join(' ', title, subtitle, badge, occupancyText);
    }

    /// <summary>Nodo topológico del destino.</summary>
    public TopologyNodeRef Node { get; }

    /// <summary>«SW-CORE-01 · p12».</summary>
    public string Title { get; }

    /// <summary>«RACK-01 · Switch» o la ubicación de la roseta.</summary>
    public string Subtitle { get; }

    /// <summary>«RJ-45», «SFP+», «Roseta», «Equipo».</summary>
    public string Badge { get; }

    public bool IsOccupied { get; }

    public bool IsFree => !IsOccupied;

    /// <summary>«Libre» u «Ocupado · …».</summary>
    public string OccupancyText { get; }

    /// <summary>Grupo de orden: los destinos recomendados para el contexto van primero (0).</summary>
    public int SortGroup { get; internal set; }

    public string SearchText { get; }

    /// <summary>Texto para <c>ComboBox</c> sin plantilla.</summary>
    public override string ToString() => $"{Title}  ·  {Subtitle}  ·  {Badge}  ·  {OccupancyText}";

    public bool Matches(string query) =>
        query.Length == 0
        || CultureInfo.CurrentCulture.CompareInfo.IndexOf(SearchText, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}

/// <summary>
/// Inventario en memoria para los selectores de cableado (ORC-198): todos los racks con sus equipos y puertos, las
/// rosetas y los equipos finales, leídos una vez de SQLite al abrir el diálogo.
/// </summary>
public sealed class WiringCatalog
{
    private readonly LocationBreadcrumbIndex _locations;

    private WiringCatalog(
        IReadOnlyList<RackDetailDto> racks,
        IReadOnlyList<WallOutletDto> outlets,
        IReadOnlyList<EndpointDeviceDto> endpoints,
        LocationBreadcrumbIndex? locations)
    {
        Racks = racks;
        Outlets = outlets;
        Endpoints = endpoints;
        _locations = locations ?? LocationBreadcrumbIndex.Empty;
    }

    public IReadOnlyList<RackDetailDto> Racks { get; }

    public IReadOnlyList<WallOutletDto> Outlets { get; }

    public IReadOnlyList<EndpointDeviceDto> Endpoints { get; }

    /// <summary>Carga racks (en paralelo), rosetas y equipos finales.</summary>
    /// <param name="query">Lecturas de racks, rosetas y equipos finales.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <param name="locations">
    /// Índice «Sitio › Planta › Sala» ya resuelto (ORC-220): si se pasa, el subtítulo de cada destino añade su
    /// ubicación (y el filtro también busca por ella). Sin él, los destinos quedan como antes.
    /// </param>
    public static async Task<WiringCatalog> LoadAsync(IRackQueryService query, CancellationToken ct = default, LocationBreadcrumbIndex? locations = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var summariesTask = query.GetRacksAsync(ct);
        var outletsTask = query.GetWallOutletsAsync(ct);
        var endpointsTask = query.GetEndpointsAsync(ct);
        var summaries = await summariesTask.ConfigureAwait(false);
        var details = await Task.WhenAll(summaries.Select(s => query.GetRackAsync(s.Id, ct))).ConfigureAwait(false);
        return new WiringCatalog(
            details.Where(d => d is not null).Select(d => d!).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            await outletsTask.ConfigureAwait(false),
            await endpointsTask.ConfigureAwait(false),
            locations);
    }

    /// <summary>Subtítulo del destino con su ubicación al final («… · Sitio › Planta › Sala»), si se conoce.</summary>
    private static string WithLocation(string subtitle, string? locationPath)
    {
        if (string.IsNullOrWhiteSpace(locationPath))
        {
            return subtitle;
        }

        return string.IsNullOrWhiteSpace(subtitle) ? locationPath : $"{subtitle} · {locationPath}";
    }

    /// <summary>Equipo y rack que contienen un puerto, o nulo.</summary>
    public (RackDetailDto Rack, RackDeviceDto Device, PortDto Port)? FindPort(PortId portId)
    {
        foreach (var rack in Racks)
        {
            foreach (var device in rack.Devices)
            {
                foreach (var port in device.Ports)
                {
                    if (port.Id == portId)
                    {
                        return (rack, device, port);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Puertos de todos los racks como destinos; <paramref name="preferred"/> decide los recomendados.</summary>
    public List<WiringTarget> PortTargets(PortId? exclude, Func<RackDeviceDto, bool>? preferred = null)
    {
        var list = new List<WiringTarget>();
        foreach (var rack in Racks)
        {
            var rackLocation = _locations.ForRack(rack.Id);
            foreach (var device in rack.Devices.OrderByDescending(d => d.PositionU))
            {
                var group = preferred is null || preferred(device) ? 0 : 1;
                foreach (var port in device.Ports.OrderBy(p => p.Number))
                {
                    if (exclude is PortId ex && port.Id == ex)
                    {
                        continue;
                    }

                    var occupied = port.State != PortLinkState.Free;
                    list.Add(new WiringTarget(
                        TopologyNodeRef.Port(port.Id),
                        string.Create(CultureInfo.CurrentCulture, $"{device.Name} · p{port.Number}"),
                        WithLocation($"{rack.Name} · {CommandFeedback.DeviceKindLabel(device.Kind)} · U{device.PositionU}", rackLocation),
                        port.Medium == PortMedium.SfpPlus ? "SFP+" : "RJ-45",
                        occupied,
                        occupied ? StateText(port.State) : "Libre",
                        group));
                }
            }
        }

        return list.OrderBy(t => t.SortGroup).ToList();
    }

    /// <summary>Puertos de patch panels (cableado estructurado).</summary>
    public List<WiringTarget> PatchPanelPortTargets() =>
        PortTargets(null, d => d.Kind == DeviceKind.PatchPanel).Where(t => t.SortGroup == 0).ToList();

    /// <summary>Rosetas como destinos; <paramref name="forUserDrop"/> mide la ocupación del lado del equipo final.</summary>
    public List<WiringTarget> OutletTargets(bool forUserDrop)
    {
        return Outlets
            .OrderBy(o => o.Code, StringComparer.CurrentCultureIgnoreCase)
            .Select(o =>
            {
                var occupied = forUserDrop ? !string.IsNullOrWhiteSpace(o.EndpointName) : o.PatchPanelName is not null;
                var occupancy = forUserDrop
                    ? occupied ? $"Ocupada · {o.EndpointName}" : "Sin equipo"
                    : occupied ? string.Create(CultureInfo.CurrentCulture, $"Cableada · {o.PatchPanelName} p{o.PatchPanelPort}") : "Sin cablear";
                return new WiringTarget(TopologyNodeRef.Outlet(o.Id), o.Code, WithLocation(o.Location, _locations.ForOutlet(o.Id)), "Roseta", occupied, occupancy, occupied ? 1 : 0);
            })
            .OrderBy(t => t.SortGroup)
            .ToList();
    }

    /// <summary>Equipos finales como destinos.</summary>
    public List<WiringTarget> EndpointTargets()
    {
        return Endpoints
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e =>
            {
                var occupied = !string.IsNullOrWhiteSpace(e.OutletCode);
                var subtitle = WithLocation(
                    string.Join(" · ", new[] { EndpointKindLabel(e.Kind), e.Ip, e.AssignedTo }.Where(s => !string.IsNullOrWhiteSpace(s))),
                    _locations.ForEndpoint(e));
                return new WiringTarget(TopologyNodeRef.Endpoint(e.Id), e.Name, subtitle, "Equipo", occupied, occupied ? $"En roseta {e.OutletCode}" : "Sin conectar", occupied ? 1 : 0);
            })
            .OrderBy(t => t.SortGroup)
            .ToList();
    }

    /// <summary>Etiqueta localizada del tipo de equipo final (ORC-236: catálogo único + idioma activo).</summary>
    public static string EndpointKindLabel(EndpointKind kind)
        => RackPulse.Contracts.Catalogs.EndpointKindCatalog.Label(kind, RackPulse.App.Services.UiCulture.CurrentLanguage);

    public static string StateText(PortLinkState state) => state switch
    {
        PortLinkState.Up => UiText.Get("PortState_OccupiedConnected", "Ocupado · conectado"),
        PortLinkState.Down => UiText.Get("PortState_OccupiedIncomplete", "Ocupado · incompleto"),
        PortLinkState.Planned => UiText.Get("PortState_OccupiedPlanned", "Ocupado · planificado"),
        PortLinkState.Faulty => UiText.Get("PortState_OccupiedFaulty", "Ocupado · averiado"),
        PortLinkState.Disabled => UiText.Get("PortState_Disabled", "Deshabilitado"),
        _ => UiText.Get("PortState_Free", "Libre"),
    };
}
