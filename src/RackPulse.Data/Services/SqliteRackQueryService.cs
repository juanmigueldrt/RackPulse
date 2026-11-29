using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Data.Entities;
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

    /// <summary>Crea el servicio.</summary>
    /// <param name="racks">Repositorio de racks.</param>
    /// <param name="outlets">Repositorio de rosetas.</param>
    /// <param name="endpoints">Repositorio de equipos finales.</param>
    /// <param name="connections">Repositorio de conexiones.</param>
    public SqliteRackQueryService(IRackRepository racks, IOutletRepository outlets, IEndpointRepository endpoints, IConnectionRepository connections)
    {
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
        await Task.WhenAll(racksTask, usageTask).ConfigureAwait(false);
        var usage = usageTask.Result;
        return racksTask.Result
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
        var rack = await _racks.GetWithDevicesAsync(id.Value, RackFace.Front, ct).ConfigureAwait(false);
        return rack is null
            ? null
            : new RackDetailDto(new RackId(rack.Id), rack.Name, rack.Location, rack.HeightU, rack.Devices.Select(d => ToDeviceDto(d)).ToArray());
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WallOutletDto>> GetWallOutletsAsync(CancellationToken ct = default)
    {
        var outletsTask = _outlets.ListAsync(ct);
        var linksTask = _connections.GetOutletLinksAsync(ct);
        await Task.WhenAll(outletsTask, linksTask).ConfigureAwait(false);
        var links = linksTask.Result;
        return outletsTask.Result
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
        await Task.WhenAll(endpointsTask, outletsTask, linksTask).ConfigureAwait(false);

        var codeById = outletsTask.Result.ToDictionary(o => o.Id, o => o.Code);
        var outletByEndpoint = new Dictionary<Guid, string>();
        foreach (var link in linksTask.Result.Values)
        {
            if (link.EndpointId is { } e && codeById.TryGetValue(link.OutletId, out var code)) outletByEndpoint[e] = code;
        }

        return endpointsTask.Result
            .Select(e => new EndpointDeviceDto(new EndpointId(e.Id), e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo, outletByEndpoint.GetValueOrDefault(e.Id)))
            .ToArray();
    }

    /// <summary>Convierte un equipo (con sus puertos ya filtrados por cara) al DTO de la UI.</summary>
    /// <param name="d">Equipo.</param>
    /// <param name="positionU">Posición alternativa, o nulo para la del equipo.</param>
    /// <returns>El DTO.</returns>
    internal static RackDeviceDto ToDeviceDto(DeviceEntity d, int? positionU = null) => new(
        new DeviceId(d.Id),
        d.Name,
        d.Kind,
        d.Model,
        positionU ?? d.PositionU,
        d.HeightU,
        d.Ports.Select(ToPortDto).ToArray(),
        DeviceInventory.ToDto(d));

    /// <summary>Convierte un puerto al DTO de la UI.</summary>
    /// <param name="p">Puerto.</param>
    /// <returns>El DTO.</returns>
    internal static PortDto ToPortDto(PortEntity p) => new(
        new PortId(p.Id), p.Number, p.Medium, p.State, p.SpeedLabel, p.VlanLabel, p.PoE, p.Row, p.Column);
}
