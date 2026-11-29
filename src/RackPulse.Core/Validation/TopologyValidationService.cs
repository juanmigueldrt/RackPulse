using RackPulse.Contracts.Validation;

namespace RackPulse.Core.Validation;

/// <summary>Implementación de <see cref="ITopologyValidationService"/>: carga el snapshot y delega en <see cref="TopologyValidator"/>.</summary>
public sealed class TopologyValidationService : ITopologyValidationService
{
    private readonly ITopologyValidationSource _source;

    /// <summary>Crea el servicio.</summary>
    /// <param name="source">Fuente del snapshot.</param>
    public TopologyValidationService(ITopologyValidationSource source)
        => _source = source ?? throw new ArgumentNullException(nameof(source));

    /// <inheritdoc />
    public async Task<TopologyValidationResult> ValidateConnectionAsync(ConnectionValidationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (await LoadAsync(ct).ConfigureAwait(false)).ValidateConnection(request);
    }

    /// <inheritdoc />
    public async Task<TopologyValidationResult> ValidateDevicePlacementAsync(DevicePlacementValidationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (await LoadAsync(ct).ConfigureAwait(false)).ValidateDevicePlacement(request);
    }

    /// <inheritdoc />
    public async Task<TopologyValidationResult> ValidateEndpointAsync(EndpointValidationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (await LoadAsync(ct).ConfigureAwait(false)).ValidateEndpoint(request);
    }

    /// <inheritdoc />
    public async Task<TopologyValidationResult> ValidateSnapshotAsync(CancellationToken ct = default)
        => (await LoadAsync(ct).ConfigureAwait(false)).ValidateSnapshot();

    private async Task<TopologyValidator> LoadAsync(CancellationToken ct)
        => new(await _source.LoadSnapshotAsync(ct).ConfigureAwait(false));
}
