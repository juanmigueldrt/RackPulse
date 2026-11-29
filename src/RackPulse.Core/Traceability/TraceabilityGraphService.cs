using System.Diagnostics.CodeAnalysis;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Implementación de <see cref="ITraceabilityGraphService"/>: índice inmutable publicado con escritura volátil
/// (copy-on-write), versión con <see cref="Interlocked"/> y reconstrucción serializada con <see cref="SemaphoreSlim"/>.
/// </summary>
public sealed class TraceabilityGraphService : ITraceabilityGraphService
{
    /// <summary>Reintentos si la fuente cambia mientras se reconstruye; después se publica igualmente.</summary>
    private const int MaxRebuildAttempts = 3;

    private readonly ITraceabilityGraphSource _source;
    private readonly SemaphoreSlim _rebuildGate = new(1, 1);
    private GraphIndex? _index;
    private long _version = 1;

    /// <summary>Crea el servicio. No carga nada hasta la primera consulta.</summary>
    /// <param name="source">Fuente del grafo.</param>
    public TraceabilityGraphService(ITraceabilityGraphSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    /// <inheritdoc />
    public long Version => Interlocked.Read(ref _version);

    /// <inheritdoc />
    public bool IsLoaded => Volatile.Read(ref _index) is { } idx && idx.Version == Version;

    /// <inheritdoc />
    public event EventHandler? GraphInvalidated;

    /// <inheritdoc />
    public void Invalidate()
    {
        Interlocked.Increment(ref _version);

        // Cada suscriptor se aísla: un fallo en un manejador (p. ej. una vista ya descargada) no debe impedir que
        // se avise al resto ni propagarse al código que acaba de guardar la mutación.
        var handlers = GraphInvalidated;
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler).Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError($"TraceabilityGraphService.GraphInvalidated: {ex}");
            }
        }
    }

    /// <inheritdoc />
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        Invalidate();
        await GetIndexAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<GraphIndex> GetIndexAsync(CancellationToken ct = default)
    {
        var idx = Volatile.Read(ref _index);
        return idx is not null && idx.Version == Version
            ? ValueTask.FromResult(idx)
            : new ValueTask<GraphIndex>(RebuildAsync(ct));
    }

    /// <inheritdoc />
    public bool TryGetIndex([NotNullWhen(true)] out GraphIndex? index, bool allowStale = false)
    {
        index = Volatile.Read(ref _index);
        if (index is null) return false;
        if (allowStale || index.Version == Version) return true;
        index = null;
        return false;
    }

    /// <inheritdoc />
    public async ValueTask<TraceResolutionResult> ResolveFromNodeAsync(TraceNodeKey key, CancellationToken ct = default)
    {
        var idx = await GetIndexAsync(ct).ConfigureAwait(false);
        return idx.Resolve(key);
    }

    /// <inheritdoc />
    public ValueTask<TraceResolutionResult> ResolveFromPortAsync(PortId portId, CancellationToken ct = default) =>
        ResolveFromNodeAsync(TraceNodeKey.ForPort(portId), ct);

    /// <inheritdoc />
    public ValueTask<TraceResolutionResult> ResolveFromOutletAsync(OutletId outletId, CancellationToken ct = default) =>
        ResolveFromNodeAsync(TraceNodeKey.ForOutlet(outletId), ct);

    /// <inheritdoc />
    public ValueTask<TraceResolutionResult> ResolveFromEndpointAsync(EndpointId endpointId, CancellationToken ct = default) =>
        ResolveFromNodeAsync(TraceNodeKey.ForEndpoint(endpointId), ct);

    /// <inheritdoc />
    public bool TryResolve(TraceNodeKey key, [NotNullWhen(true)] out TraceResolutionResult? result, bool allowStale = false)
    {
        if (TryGetIndex(out var idx, allowStale))
        {
            result = idx.Resolve(key);
            return true;
        }
        result = null;
        return false;
    }

    /// <inheritdoc />
    public bool TryGetPortTrace(PortId portId, [NotNullWhen(true)] out PortTraceDto? trace, bool allowStale = false)
    {
        if (TryGetIndex(out var idx, allowStale))
        {
            trace = idx.GetPortTrace(portId);
            return true;
        }
        trace = null;
        return false;
    }

    /// <inheritdoc />
    public ValueTask<PortTraceDto> GetPortTraceAsync(PortId portId, CancellationToken ct = default)
    {
        if (TryGetIndex(out var idx)) return ValueTask.FromResult(idx.GetPortTrace(portId));
        return Slow(this, portId, ct);

        static async ValueTask<PortTraceDto> Slow(TraceabilityGraphService self, PortId id, CancellationToken token)
        {
            var index = await self.GetIndexAsync(token).ConfigureAwait(false);
            return index.GetPortTrace(id);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<PortId, PortTraceDto>> GetPortTracesForRackAsync(RackId rackId, CancellationToken ct = default)
    {
        var idx = await GetIndexAsync(ct).ConfigureAwait(false);
        return idx.GetPortTracesForRack(rackId);
    }

    private async Task<GraphIndex> RebuildAsync(CancellationToken ct)
    {
        await _rebuildGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            GraphIndex? built = null;
            for (var attempt = 0; attempt < MaxRebuildAttempts; attempt++)
            {
                var target = Version;
                var current = Volatile.Read(ref _index);
                if (current is not null && current.Version == target) return current; // otro hilo ya reconstruyó

                // Carga y construcción SIEMPRE en el pool, nunca en el hilo llamante: la fuente real es SQLite, cuyas
                // API «async» se ejecutan de forma síncrona, así que llamarla aquí directamente bloquearía el hilo
                // de UI en el arranque en frío. La construcción del índice es CPU pura O(N + E).
                var buildVersion = target;
                built = await Task.Run(
                    async () =>
                    {
                        var snapshot = await _source.LoadSnapshotAsync(ct).ConfigureAwait(false)
                            ?? TraceabilityGraphSnapshot.Empty;
                        return GraphIndex.Build(snapshot, buildVersion);
                    },
                    ct).ConfigureAwait(false);
                Volatile.Write(ref _index, built);

                if (Version == target) return built;
                // Hubo Invalidate() durante la carga: el snapshot puede ser anterior a la mutación. Reintentar.
            }
            return built!;
        }
        finally
        {
            _rebuildGate.Release();
        }
    }
}
