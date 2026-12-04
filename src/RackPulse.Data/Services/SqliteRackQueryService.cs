using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Repositories;

namespace RackPulse.Data.Services;

/// <summary>
/// <see cref="IRackQueryService"/> sobre SQLite. Mismo contrato visible que el mock de la Fase 1: resúmenes por nombre,
/// equipos de mayor a menor U con sus puertos frontales, rosetas por código y equipos finales por nombre.
/// </summary>
/// <remarks>
/// <see cref="GetRackAsync"/> hace tres consultas planas (rack, equipos, puertos frontales del rack) sin N+1:
/// RACK-PERF-42U (34 equipos, 1.616 puertos) se carga en pocos milisegundos y deja margen a <c>rack.load &lt; 500 ms</c>.
/// </remarks>
public sealed class SqliteRackQueryService : IRackQueryService
{
    private readonly IRackRepository _racks;
    private readonly IOutletRepository _outlets;
    private readonly IEndpointRepository _endpoints;
    private readonly IConnectionRepository _connections;
    private readonly IDbContextFactory<RackPulseDbContext>? _factory;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="racks">Repositorio de racks.</param>
    /// <param name="outlets">Repositorio de rosetas.</param>
    /// <param name="endpoints">Repositorio de equipos finales.</param>
    /// <param name="connections">Repositorio de conexiones.</param>
    /// <param name="factory">Fábrica de contextos para resolver el responsable heredado de la planta (P3 · ORC-228) y el
    /// ámbito de organización (P3 · ORC-229); nulo = sin herencia ni filtro.</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    public SqliteRackQueryService(IRackRepository racks, IOutletRepository outlets, IEndpointRepository endpoints, IConnectionRepository connections,
        IDbContextFactory<RackPulseDbContext>? factory = null, IActiveOrganizationContext? activeOrg = null)
    {
        _factory = factory;
        _activeOrg = activeOrg;
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
        _outlets = outlets ?? throw new ArgumentNullException(nameof(outlets));
        _endpoints = endpoints ?? throw new ArgumentNullException(nameof(endpoints));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RackSummaryDto>> GetRacksAsync(CancellationToken ct = default)
    {
        var racksTask = _racks.ListAsync(ct);
        var usageTask = _racks.GetUsageAsync(ct);
        var allowedTask = ScopedIdsAsync((db, scope) => db.Racks.ForOrganization(scope).Select(r => r.Id), ct);
        await Task.WhenAll(racksTask, usageTask, allowedTask).ConfigureAwait(false);
        var usage = usageTask.Result;
        var allowed = allowedTask.Result;
        return racksTask.Result
            .Where(r => allowed is null || allowed.Contains(r.Id))
            .Select(r =>
            {
                var u = usage.GetValueOrDefault(r.Id);
                return new RackSummaryDto(new RackId(r.Id), r.Name, r.Location, r.HeightU, u?.DeviceCount ?? 0, u?.UsedPorts ?? 0, u?.TotalPorts ?? 0);
            })
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<RackDetailDto?> GetRackAsync(RackId id, CancellationToken ct = default)
    {
        var rackTask = _racks.GetWithDevicesAsync(id.Value, RackFace.Front, ct);
        var cablesTask = _connections.GetRackPortCablesAsync(id.Value, ct);
        var floorResponsibleTask = _factory is null
            ? Task.FromResult<string?>(null)
            : _factory.ReadAsync((db, token) => FloorResponsibleOfRackAsync(db, id.Value, token), ct);
        await Task.WhenAll(rackTask, cablesTask, floorResponsibleTask).ConfigureAwait(false);
        var rack = rackTask.Result;
        if (rack is null) return null;

        var cables = PortCables.Build(cablesTask.Result);
        var floorResponsible = floorResponsibleTask.Result;
        return new RackDetailDto(
            new RackId(rack.Id),
            rack.Name,
            rack.Location,
            rack.HeightU,
            rack.Devices.Select(d => ToDeviceDto(d, cables: cables, floorResponsible: floorResponsible)).ToArray());
    }

    /// <summary>
    /// Cable que se pinta en cada puerto del rack (ORC-218): la conexión propia del puerto (latiguillo antes que
    /// estructurado) o, si no tiene, la de su gemelo trasero (regleta del patch panel, cableado estructurado).
    /// </summary>
    internal sealed class PortCables
    {
        private readonly Dictionary<Guid, PortCableLink> _byPort = new();
        private readonly Dictionary<(Guid DeviceId, int Number), PortCableLink> _byBackPort = new();

        public static PortCables Build(IReadOnlyList<PortCableLink> links)
        {
            var result = new PortCables();
            foreach (var link in links)
            {
                if (!result._byPort.TryGetValue(link.PortId, out var current) || Rank(link) < Rank(current))
                {
                    result._byPort[link.PortId] = link;
                }

                if (link.Face == RackFace.Back)
                {
                    result._byBackPort.TryAdd((link.DeviceId, link.PortNumber), link);
                }
            }

            return result;
        }

        public CableVisualDto? For(PortEntity port)
        {
            if (_byPort.TryGetValue(port.Id, out var own) || (port.Face == RackFace.Front && _byBackPort.TryGetValue((port.DeviceId, port.Number), out own)))
            {
                return new CableVisualDto(
                    own.Kind switch
                    {
                        ConnectionKind.StructuredCabling => TopologyConnectionKind.StructuredCabling,
                        ConnectionKind.UserDrop => TopologyConnectionKind.UserDrop,
                        _ => TopologyConnectionKind.PatchCable,
                    },
                    own.Color,
                    SqliteSiteQueryService.ToCableStatus(own.Status));
            }

            return null;
        }

        private static int Rank(PortCableLink link) => link.Kind == ConnectionKind.StructuredCabling ? 1 : 0;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WallOutletDto>> GetWallOutletsAsync(CancellationToken ct = default)
    {
        var outletsTask = _outlets.ListAsync(ct);
        var linksTask = _connections.GetOutletLinksAsync(ct);
        var allowedTask = ScopedIdsAsync((db, scope) => db.Outlets.ForOrganization(scope).Select(o => o.Id), ct);
        await Task.WhenAll(outletsTask, linksTask, allowedTask).ConfigureAwait(false);
        var links = linksTask.Result;
        var allowed = allowedTask.Result;
        return outletsTask.Result
            .Where(o => allowed is null || allowed.Contains(o.Id))
            .Select(o =>
            {
                var link = links.GetValueOrDefault(o.Id);
                return new WallOutletDto(new OutletId(o.Id), o.Code, o.Location, link?.PanelName, link?.PanelPortNumber, link?.EndpointName);
            })
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EndpointDeviceDto>> GetEndpointsAsync(CancellationToken ct = default)
    {
        var endpointsTask = _endpoints.ListAsync(ct);
        var outletsTask = _outlets.ListAsync(ct);
        var linksTask = _connections.GetOutletLinksAsync(ct);
        var allowedTask = ScopedIdsAsync((db, scope) => db.Endpoints.ForOrganization(db, scope).Select(e => e.Id), ct);
        await Task.WhenAll(endpointsTask, outletsTask, linksTask, allowedTask).ConfigureAwait(false);
        var allowed = allowedTask.Result;

        var codeById = outletsTask.Result.ToDictionary(o => o.Id, o => o.Code);
        var outletByEndpoint = new Dictionary<Guid, string>();
        foreach (var link in linksTask.Result.Values)
        {
            if (link.EndpointId is { } e && codeById.TryGetValue(link.OutletId, out var code)) outletByEndpoint[e] = code;
        }

        return endpointsTask.Result
            .Where(e => allowed is null || allowed.Contains(e.Id))
            .Select(e => new EndpointDeviceDto(new EndpointId(e.Id), e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo, outletByEndpoint.GetValueOrDefault(e.Id), e.Vendor))
            .ToArray();
    }

    /// <summary>Convierte un equipo (con sus puertos ya filtrados por cara) al DTO de la UI.</summary>
    /// <param name="d">Equipo.</param>
    /// <param name="positionU">Posición alternativa, o nulo para la del equipo.</param>
    /// <returns>El DTO.</returns>
    /// <param name="cables">Cables por puerto (ORC-218), o nulo para no pintar cables.</param>
    /// <param name="floorResponsible">Responsable de la planta del rack (P3 · ORC-228), o nulo si no tiene planta/responsable.</param>
    internal static RackDeviceDto ToDeviceDto(DeviceEntity d, int? positionU = null, PortCables? cables = null, string? floorResponsible = null)
    {
        var responsible = ResponsiblePersonResolver.Resolve(d.ResponsiblePerson, floorResponsible);
        return new(
            new DeviceId(d.Id),
            d.Name,
            d.Kind,
            d.Model,
            positionU ?? d.PositionU,
            d.HeightU,
            d.Ports.Select(p => cables is null ? ToPortDto(p) : ToPortDto(p) with { Cable = cables.For(p) }).ToArray(),
            DeviceInventory.ToDto(d),
            responsible.Own,
            responsible.Effective,
            d.ManagementIp,
            d.SnmpProfileId);
    }

    /// <summary>
    /// IDs visibles en la organización activa (P3 · ORC-229), o nulo si no hay fábrica de contextos (sin filtro).
    /// </summary>
    /// <param name="query">Consulta de IDs filtrada por ámbito.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Conjunto de IDs, o nulo.</returns>
    private async Task<HashSet<Guid>?> ScopedIdsAsync(Func<RackPulseDbContext, OrganizationScope, IQueryable<Guid>> query, CancellationToken ct)
    {
        if (_factory is null) return null;
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        var ids = await _factory.ReadAsync<List<Guid>>((db, token) => query(db, scope).ToListAsync(token), ct).ConfigureAwait(false);
        return ids.ToHashSet();
    }

    /// <summary>
    /// Responsable de la planta donde está colocado un rack (P3 · ORC-228): cadena <c>Device → Rack.FloorId → Floor</c>.
    /// Rack sin colocar o planta sin responsable → nulo.
    /// </summary>
    /// <param name="db">Contexto.</param>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El responsable normalizado de la planta, o nulo.</returns>
    internal static async Task<string?> FloorResponsibleOfRackAsync(RackPulseDbContext db, Guid rackId, CancellationToken ct)
    {
        var value = await db.Racks.AsNoTracking()
            .Where(r => r.Id == rackId && r.FloorId != null)
            .Select(r => r.Floor!.ResponsiblePerson)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return ResponsiblePersonResolver.Normalize(value);
    }

    /// <summary>Convierte un puerto al DTO de la UI.</summary>
    /// <param name="p">Puerto.</param>
    /// <returns>El DTO.</returns>
    internal static PortDto ToPortDto(PortEntity p) => new(
        new PortId(p.Id), p.Number, p.Medium, p.State, p.SpeedLabel, p.VlanLabel, p.PoE, p.Row, p.Column);
}
