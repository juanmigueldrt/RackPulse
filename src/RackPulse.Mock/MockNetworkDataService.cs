using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>
/// Implementación en memoria de los datos simulados de la Fase 1. Las trazas y los estados de los puertos
/// se calculan una sola vez, al construir el servicio, a partir de los enlaces físicos.
/// </summary>
public sealed class MockNetworkDataService : IMockNetworkDataService
{
    private readonly RackSummaryDto[] _summaries;
    private readonly Dictionary<RackId, RackDetailDto> _racks = new();
    private readonly WallOutletDto[] _outlets;
    private readonly EndpointDeviceDto[] _endpoints;
    private readonly Dictionary<PortId, PortTraceDto> _traces = new();
    private readonly Dictionary<RackId, IReadOnlyDictionary<PortId, PortTraceDto>> _tracesByRack = new();

    /// <summary>Crea el servicio con el conjunto de datos simulados de la Fase 1.</summary>
    public MockNetworkDataService() : this(MockDataSeed.Build())
    {
    }

    /// <summary>Crea el servicio a partir de un modelo ya construido.</summary>
    /// <param name="model">Modelo de datos simulados.</param>
    internal MockNetworkDataService(MockModel model)
    {
        var resolver = new MockTraceResolver(model);
        var summaries = new List<RackSummaryDto>();

        foreach (var rack in model.Racks)
        {
            var devices = new List<RackDeviceDto>();
            var rackTraces = new Dictionary<PortId, PortTraceDto>();
            var used = 0;
            var total = 0;

            foreach (var device in rack.Devices.OrderByDescending(d => d.PositionU))
            {
                var ports = new List<PortDto>();
                foreach (var port in device.Ports)
                {
                    var trace = resolver.Resolve(port.Id);
                    rackTraces[port.Id] = trace;
                    _traces[port.Id] = trace;

                    var state = model.DisabledPorts.Contains(port.Id) ? PortLinkState.Disabled : StateOf(trace);
                    if (state != PortLinkState.Free) used++;
                    total++;

                    ports.Add(new PortDto(
                        port.Id,
                        port.Number,
                        port.Medium,
                        state,
                        port.SpeedLabel,
                        resolver.VlanLabelOf(port.Id),
                        port.PoE,
                        port.Row,
                        port.Column));
                }

                devices.Add(new RackDeviceDto(
                    device.Id, device.Name, device.Kind, device.Model, device.PositionU, device.HeightU, ports));
            }

            _tracesByRack[rack.Id] = rackTraces;
            _racks[rack.Id] = new RackDetailDto(rack.Id, rack.Name, rack.Location, rack.HeightU, devices);
            summaries.Add(new RackSummaryDto(
                rack.Id, rack.Name, rack.Location, rack.HeightU, devices.Count, used, total));
        }

        _summaries = summaries.OrderBy(s => s.Name, StringComparer.Ordinal).ToArray();

        // Rosetas y equipos finales con sus referencias cruzadas.
        var panelPortByOutlet = model.OutletByPanelPort.ToDictionary(kv => kv.Value, kv => kv.Key);
        var outletByEndpoint = model.EndpointByOutlet.ToDictionary(kv => kv.Value, kv => kv.Key);
        var outletById = model.Outlets.ToDictionary(o => o.Id);
        var endpointById = model.Endpoints.ToDictionary(e => e.Id);
        var portNames = new Dictionary<PortId, (string Device, int Number)>();
        foreach (var rack in model.Racks)
        {
            foreach (var device in rack.Devices)
            {
                foreach (var port in device.Ports) portNames[port.Id] = (device.Name, port.Number);
            }
        }

        _outlets = model.Outlets
            .Select(outlet =>
            {
                var hasPanel = panelPortByOutlet.TryGetValue(outlet.Id, out var panelPortId);
                var hasEndpoint = model.EndpointByOutlet.TryGetValue(outlet.Id, out var endpointId);
                return new WallOutletDto(
                    outlet.Id,
                    outlet.Code,
                    outlet.Location,
                    hasPanel ? portNames[panelPortId].Device : null,
                    hasPanel ? portNames[panelPortId].Number : (int?)null,
                    hasEndpoint ? endpointById[endpointId].Name : null);
            })
            .OrderBy(o => o.Code, StringComparer.Ordinal)
            .ToArray();

        _endpoints = model.Endpoints
            .Select(e => new EndpointDeviceDto(
                e.Id,
                e.Name,
                e.Kind,
                e.Ip,
                e.Mac,
                e.AssignedTo,
                outletByEndpoint.TryGetValue(e.Id, out var outletId) ? outletById[outletId].Code : null))
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RackSummaryDto>> GetRacksAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RackSummaryDto>>(_summaries);

    /// <inheritdoc />
    public Task<RackDetailDto?> GetRackAsync(RackId id, CancellationToken ct = default)
        => Task.FromResult<RackDetailDto?>(_racks.TryGetValue(id, out var rack) ? rack : null);

    /// <inheritdoc />
    public Task<IReadOnlyList<WallOutletDto>> GetWallOutletsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WallOutletDto>>(_outlets);

    /// <inheritdoc />
    public Task<IReadOnlyList<EndpointDeviceDto>> GetEndpointsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<EndpointDeviceDto>>(_endpoints);

    /// <inheritdoc />
    public ValueTask<PortTraceDto> GetTraceAsync(PortId portId, CancellationToken ct = default)
    {
        if (_traces.TryGetValue(portId, out var trace))
        {
            return ValueTask.FromResult(trace);
        }
        return ValueTask.FromResult(
            new PortTraceDto(portId, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null));
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<PortId, PortTraceDto>> GetTracesForRackAsync(RackId rackId, CancellationToken ct = default)
    {
        IReadOnlyDictionary<PortId, PortTraceDto> result = _tracesByRack.TryGetValue(rackId, out var traces)
            ? traces
            : new Dictionary<PortId, PortTraceDto>();
        return Task.FromResult(result);
    }

    /// <summary>Estado de enlace de un puerto a partir de su traza (Up si la cadena está completa).</summary>
    private static PortLinkState StateOf(PortTraceDto trace) => trace.Completeness switch
    {
        TraceCompleteness.Complete => PortLinkState.Up,
        TraceCompleteness.Free => PortLinkState.Free,
        _ => PortLinkState.Down,
    };
}
