using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Adaptador de <see cref="ITraceabilityGraphService"/> al contrato de la UI <see cref="IPortTraceTooltipService"/>.
/// Permite que la Fase 2 sustituya al mock con una línea de registro, sin cambiar XAML ni ViewModels.
/// </summary>
public sealed class GraphPortTraceTooltipService : IPortTraceTooltipService
{
    private readonly ITraceabilityGraphService _graph;

    /// <summary>Crea el adaptador.</summary>
    /// <param name="graph">Motor de trazabilidad.</param>
    public GraphPortTraceTooltipService(ITraceabilityGraphService graph)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public ValueTask<PortTraceDto> GetTraceAsync(PortId portId, CancellationToken ct = default) =>
        _graph.GetPortTraceAsync(portId, ct);

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<PortId, PortTraceDto>> GetTracesForRackAsync(RackId rackId, CancellationToken ct = default) =>
        await _graph.GetPortTracesForRackAsync(rackId, ct).ConfigureAwait(false);
}
