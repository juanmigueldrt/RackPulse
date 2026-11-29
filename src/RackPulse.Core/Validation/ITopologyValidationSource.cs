namespace RackPulse.Core.Validation;

/// <summary>Fuente del snapshot de validación.</summary>
public interface ITopologyValidationSource
{
    /// <summary>Carga una foto coherente de la topología.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El snapshot.</returns>
    Task<TopologyValidationSnapshot> LoadSnapshotAsync(CancellationToken ct = default);
}
