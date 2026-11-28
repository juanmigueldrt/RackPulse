namespace RackPulse.Core.Traceability;

/// <summary>Foto completa e inmutable de nodos y aristas en un instante.</summary>
/// <param name="Nodes">Todos los nodos (puertos, rosetas y equipos finales).</param>
/// <param name="Edges">Todas las conexiones físicas.</param>
/// <param name="SourceRevision">Revisión opcional de la fuente (p. ej. contador de cambios de SQLite); solo informativa.</param>
public sealed record TraceabilityGraphSnapshot(
    IReadOnlyList<GraphNode> Nodes,
    IReadOnlyList<GraphEdge> Edges,
    long SourceRevision = 0)
{
    /// <summary>Snapshot vacío.</summary>
    public static TraceabilityGraphSnapshot Empty { get; } = new(Array.Empty<GraphNode>(), Array.Empty<GraphEdge>());
}

/// <summary>
/// Fuente del grafo de trazabilidad. <c>RackPulse.Data</c> la implementa sobre SQLite; los tests, en memoria
/// (<see cref="InMemoryTraceabilityGraphSource"/>).
/// </summary>
/// <remarks>
/// Contrato: cada llamada devuelve una foto coherente y completa (todas las filas en una misma transacción de
/// lectura). El servicio la llama solo cuando el índice está sucio, nunca en el camino de hover.
/// La implementación debe ser segura para llamarse desde un hilo de fondo.
/// </remarks>
public interface ITraceabilityGraphSource
{
    /// <summary>Carga la foto actual del grafo.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Nodos y aristas actuales.</returns>
    ValueTask<TraceabilityGraphSnapshot> LoadSnapshotAsync(CancellationToken ct = default);
}

/// <summary>Fuente en memoria, para tests y prototipos. Thread-safe.</summary>
public sealed class InMemoryTraceabilityGraphSource : ITraceabilityGraphSource
{
    private TraceabilityGraphSnapshot _snapshot;
    private int _loadCount;

    /// <summary>Crea la fuente con un snapshot inicial.</summary>
    /// <param name="snapshot">Snapshot inicial, o nulo para vacío.</param>
    public InMemoryTraceabilityGraphSource(TraceabilityGraphSnapshot? snapshot = null)
    {
        _snapshot = snapshot ?? TraceabilityGraphSnapshot.Empty;
    }

    /// <summary>Número de veces que se ha cargado el snapshot (útil para verificar la carga perezosa).</summary>
    public int LoadCount => Volatile.Read(ref _loadCount);

    /// <summary>Sustituye el snapshot. El llamador debe invocar después <see cref="ITraceabilityGraphService.Invalidate"/>.</summary>
    /// <param name="snapshot">Nuevo snapshot.</param>
    public void Replace(TraceabilityGraphSnapshot snapshot) =>
        Volatile.Write(ref _snapshot, snapshot ?? throw new ArgumentNullException(nameof(snapshot)));

    /// <inheritdoc />
    public ValueTask<TraceabilityGraphSnapshot> LoadSnapshotAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _loadCount);
        return ValueTask.FromResult(Volatile.Read(ref _snapshot));
    }
}
