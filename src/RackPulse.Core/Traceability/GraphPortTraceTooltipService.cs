using System.Diagnostics.CodeAnalysis;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Adaptador de <see cref="ITraceabilityGraphService"/> al contrato de la UI <see cref="IPortTraceTooltipService"/>.
/// Permite que la Fase 2 sustituya al mock con una línea de registro, sin cambiar XAML ni ViewModels.
/// </summary>
/// <remarks>
/// <para><b>Sin caché propia.</b> El adaptador no guarda ninguna traza: todas salen del <see cref="GraphIndex"/> al
/// día, que las memoriza por puerto y se descarta entero al invalidar. Por eso no puede devolver una traza anterior
/// a la última invalidación.</para>
/// <para><b>Coste.</b> Con el grafo cargado, <see cref="GetTraceAsync"/> y <see cref="TryGetTrace"/> son una
/// comprobación de versión y una búsqueda en diccionario: sin E/S, sin bloqueos y sin reservas de memoria a partir
/// de la segunda consulta del mismo puerto. En frío, la carga corre en el pool y el llamante solo espera.</para>
/// <para><b>Errores.</b> Un puerto o rack inexistente devuelve la traza libre vacía o un diccionario vacío, como el
/// mock. Si la fuente de datos falla al cargar el grafo, la excepción llega al llamante de la variante asíncrona
/// (los ViewModels ya la tratan); no se sirve una traza antigua en su lugar.</para>
/// </remarks>
public sealed class GraphPortTraceTooltipService : IPortTraceTooltipService, IPortTraceInvalidationSource, IDisposable
{
    /// <summary>Reintentos si el grafo se invalida mientras se espera una carga.</summary>
    private const int MaxFreshnessAttempts = 3;

    private readonly ITraceabilityGraphService _graph;
    private int _disposed;

    /// <summary>Crea el adaptador.</summary>
    /// <param name="graph">Motor de trazabilidad.</param>
    public GraphPortTraceTooltipService(ITraceabilityGraphService graph)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _graph.GraphInvalidated += OnGraphInvalidated;
    }

    /// <inheritdoc />
    public event EventHandler? TracesInvalidated;

    /// <inheritdoc />
    public long Version => _graph.Version;

    /// <inheritdoc />
    public bool IsReady => _graph.IsLoaded;

    /// <inheritdoc />
    public bool TryGetTrace(PortId portId, [NotNullWhen(true)] out PortTraceDto? trace) =>
        _graph.TryGetPortTrace(portId, out trace, allowStale: false);

    /// <inheritdoc />
    public ValueTask<PortTraceDto> GetTraceAsync(PortId portId, CancellationToken ct = default)
    {
        // Camino de hover: grafo cargado y al día. Termina de forma síncrona y sin reservar memoria.
        if (_graph.TryGetPortTrace(portId, out var trace, allowStale: false))
        {
            return new ValueTask<PortTraceDto>(trace);
        }

        return new ValueTask<PortTraceDto>(LoadTraceAsync(portId, ct));
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<PortId, PortTraceDto>> GetTracesForRackAsync(RackId rackId, CancellationToken ct = default)
    {
        if (_graph.TryGetIndex(out var index, allowStale: false))
        {
            return Task.FromResult(index.GetPortTracesForRack(rackId));
        }

        return LoadTracesForRackAsync(rackId, ct);
    }

    /// <summary>Deja de escuchar al motor de trazabilidad.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _graph.GraphInvalidated -= OnGraphInvalidated;
        TracesInvalidated = null;
    }

    private async Task<PortTraceDto> LoadTraceAsync(PortId portId, CancellationToken ct)
    {
        var index = await GetFreshIndexAsync(ct).ConfigureAwait(false);
        return index.GetPortTrace(portId);
    }

    private async Task<IReadOnlyDictionary<PortId, PortTraceDto>> LoadTracesForRackAsync(RackId rackId, CancellationToken ct)
    {
        var index = await GetFreshIndexAsync(ct).ConfigureAwait(false);
        return index.GetPortTracesForRack(rackId);
    }

    /// <summary>
    /// Índice al día en el momento de devolverlo. Si llega una invalidación mientras se espera la carga, se vuelve
    /// a pedir: el llamante nunca recibe trazas de un grafo anterior a una invalidación ya ocurrida. Tras
    /// <see cref="MaxFreshnessAttempts"/> intentos (invalidaciones continuas) se devuelve el último índice, que en
    /// todo caso se cargó después de empezar la llamada; <see cref="TracesInvalidated"/> ya habrá avisado del resto.
    /// </summary>
    private async ValueTask<GraphIndex> GetFreshIndexAsync(CancellationToken ct)
    {
        var index = await _graph.GetIndexAsync(ct).ConfigureAwait(false);
        for (var attempt = 1; attempt < MaxFreshnessAttempts && index.Version != _graph.Version; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            index = await _graph.GetIndexAsync(ct).ConfigureAwait(false);
        }
        return index;
    }

    private void OnGraphInvalidated(object? sender, EventArgs e)
    {
        var handlers = TracesInvalidated;
        if (handlers is null) return;

        // Cada suscriptor se aísla: una vista que falle al refrescar no deja a las demás con trazas antiguas.
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler).Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"GraphPortTraceTooltipService.TracesInvalidated: {ex}");
            }
        }
    }
}
