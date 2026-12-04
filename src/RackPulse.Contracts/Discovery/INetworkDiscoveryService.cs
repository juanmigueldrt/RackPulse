using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Discovery;

/// <summary>
/// Descubrimiento de dispositivos en segundo plano (ORC-257). Todo hallazgo entra como propuesta revisable: nada se
/// escribe sobre los datos documentados hasta que el usuario acepta. Los eventos se lanzan fuera del hilo de interfaz.
/// </summary>
public interface INetworkDiscoveryService
{
    /// <summary>Hay un barrido en curso.</summary>
    bool IsRunning { get; }

    /// <summary>Progreso de un barrido (limitado: cada 16 hosts o 250 ms).</summary>
    event EventHandler<DiscoveryProgress>? ProgressChanged;

    /// <summary>Un barrido terminó (completado, cancelado o con error).</summary>
    event EventHandler<DiscoveryScanRunDto>? RunCompleted;

    /// <summary>Cambió el conjunto de propuestas (barrido terminado o acción del usuario).</summary>
    event EventHandler? ProposalsChanged;

    /// <summary>Encola un barrido ICMP+ARP de la red y vuelve al instante.</summary>
    /// <param name="networkId">Red a explorar.</param>
    /// <param name="ct">Cancelación del encolado (no del barrido: use <see cref="CancelAsync"/>).</param>
    /// <returns>La ejecución en curso, o el fallo (permiso, subred inválida o grande, barrido en curso).</returns>
    Task<CommandResult<DiscoveryScanRunDto>> StartArpScanAsync(NetworkId networkId, CancellationToken ct = default);

    /// <summary>Cancela la ejecución indicada si sigue en curso.</summary>
    /// <param name="id">Ejecución.</param>
    /// <returns>Tarea completada al solicitar la cancelación.</returns>
    Task CancelAsync(DiscoveryScanRunId id);

    /// <summary>Lista propuestas de la organización activa.</summary>
    /// <param name="status">Estado, o nulo para todas.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Propuestas, la más reciente primero.</returns>
    Task<IReadOnlyList<DiscoveryProposalDto>> GetProposalsAsync(DiscoveryProposalStatus? status = DiscoveryProposalStatus.Pending, CancellationToken ct = default);

    /// <summary>Cuenta las propuestas pendientes de la organización activa.</summary>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Número.</returns>
    Task<int> CountPendingAsync(CancellationToken ct = default);

    /// <summary>Acepta una propuesta aplicando solo lo confirmado en <paramref name="options"/>.</summary>
    /// <param name="id">Propuesta.</param>
    /// <param name="options">Campos y datos confirmados.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> AcceptAsync(DiscoveryProposalId id, DiscoveryAcceptOptions options, CancellationToken ct = default);

    /// <summary>Rechaza una propuesta (puede volver a proponerse si cambian los datos).</summary>
    Task<CommandResult> RejectAsync(DiscoveryProposalId id, CancellationToken ct = default);

    /// <summary>Ignora una propuesta: no se vuelve a proponer.</summary>
    Task<CommandResult> IgnoreAsync(DiscoveryProposalId id, CancellationToken ct = default);

    /// <summary>Acepta varias altas (solo <see cref="DiscoveryProposalKind.NewEndpoint"/>) con sus nombres sugeridos.</summary>
    /// <param name="ids">Propuestas.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Altas creadas y fallidas.</returns>
    Task<CommandResult<DiscoveryBatchResult>> AcceptManyAsync(IReadOnlyCollection<DiscoveryProposalId> ids, CancellationToken ct = default);
}
