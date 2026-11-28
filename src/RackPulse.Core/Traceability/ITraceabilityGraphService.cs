using System.Diagnostics.CodeAnalysis;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Motor de trazabilidad física en memoria. Carga perezosa del grafo desde <see cref="ITraceabilityGraphSource"/>,
/// índice inmutable compartido entre hilos e invalidación por versión.
/// </summary>
/// <remarks>
/// <para><b>Hilos.</b> Las lecturas sobre un índice ya cargado (<c>TryResolve*</c>, <see cref="TryGetIndex"/>) no toman
/// bloqueos y son seguras desde el hilo de UI (hover &lt; 16 ms). Solo la reconstrucción se serializa con un semáforo
/// asíncrono, y ocurre fuera del hilo llamante.</para>
/// <para><b>Invalidación.</b> Cada mutación de conexión, puerto, equipo, roseta o equipo final debe llamar a
/// <see cref="Invalidate"/>: incrementa <see cref="Version"/>, marca el índice como sucio y lanza
/// <see cref="GraphInvalidated"/>. El siguiente acceso asíncrono reconstruye el índice.</para>
/// </remarks>
public interface ITraceabilityGraphService
{
    /// <summary>Versión monotónica del grafo; cambia con cada <see cref="Invalidate"/>.</summary>
    long Version { get; }

    /// <summary>Indica si hay un índice cargado y al día con <see cref="Version"/>.</summary>
    bool IsLoaded { get; }

    /// <summary>Se lanza tras cada <see cref="Invalidate"/> (en el hilo que invalida).</summary>
    event EventHandler? GraphInvalidated;

    /// <summary>Marca el grafo como sucio. Barato y no bloqueante: no recarga nada.</summary>
    void Invalidate();

    /// <summary>Invalida y recarga el grafo de inmediato.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la recarga.</returns>
    Task RefreshAsync(CancellationToken ct = default);

    /// <summary>Obtiene el índice al día, cargándolo si hace falta.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El índice.</returns>
    ValueTask<GraphIndex> GetIndexAsync(CancellationToken ct = default);

    /// <summary>Índice actual sin cargar nada.</summary>
    /// <param name="index">Índice actual.</param>
    /// <param name="allowStale">Si es verdadero, devuelve también un índice anterior a la última invalidación.</param>
    /// <returns>Verdadero si hay índice (al día, o cualquiera si <paramref name="allowStale"/>).</returns>
    bool TryGetIndex([NotNullWhen(true)] out GraphIndex? index, bool allowStale = false);

    /// <summary>Resuelve la cadena desde cualquier nodo.</summary>
    /// <param name="key">Nodo consultado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado (con <see cref="TraceChainStatus.NotFound"/> si no existe).</returns>
    ValueTask<TraceResolutionResult> ResolveFromNodeAsync(TraceNodeKey key, CancellationToken ct = default);

    /// <summary>Resuelve la cadena desde un puerto (de equipo activo o de patch panel).</summary>
    /// <param name="portId">Puerto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado.</returns>
    ValueTask<TraceResolutionResult> ResolveFromPortAsync(PortId portId, CancellationToken ct = default);

    /// <summary>Resuelve la cadena desde una roseta.</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado.</returns>
    ValueTask<TraceResolutionResult> ResolveFromOutletAsync(OutletId outletId, CancellationToken ct = default);

    /// <summary>Resuelve la cadena desde un equipo final.</summary>
    /// <param name="endpointId">Equipo final.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado.</returns>
    ValueTask<TraceResolutionResult> ResolveFromEndpointAsync(EndpointId endpointId, CancellationToken ct = default);

    /// <summary>Variante síncrona O(1) amortizada para hover: solo si el índice ya está cargado.</summary>
    /// <param name="key">Nodo consultado.</param>
    /// <param name="result">Resultado.</param>
    /// <param name="allowStale">Permite usar un índice anterior a la última invalidación mientras se reconstruye.</param>
    /// <returns>Verdadero si había índice.</returns>
    bool TryResolve(TraceNodeKey key, [NotNullWhen(true)] out TraceResolutionResult? result, bool allowStale = false);

    /// <summary>Variante síncrona de traza de puerto para la UI (memorizada por índice).</summary>
    /// <param name="portId">Puerto.</param>
    /// <param name="trace">Traza.</param>
    /// <param name="allowStale">Permite usar un índice anterior a la última invalidación.</param>
    /// <returns>Verdadero si había índice.</returns>
    bool TryGetPortTrace(PortId portId, [NotNullWhen(true)] out PortTraceDto? trace, bool allowStale = false);

    /// <summary>Traza de un puerto en el formato de la UI.</summary>
    /// <param name="portId">Puerto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La traza.</returns>
    ValueTask<PortTraceDto> GetPortTraceAsync(PortId portId, CancellationToken ct = default);

    /// <summary>Trazas de todos los puertos de un rack (precálculo al abrir el rack, ADR-002).</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Diccionario por puerto.</returns>
    ValueTask<IReadOnlyDictionary<PortId, PortTraceDto>> GetPortTracesForRackAsync(RackId rackId, CancellationToken ct = default);
}
