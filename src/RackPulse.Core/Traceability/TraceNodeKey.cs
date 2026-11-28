using RackPulse.Contracts;

namespace RackPulse.Core.Traceability;

/// <summary>Clave estable de un nodo del grafo: espacio de identificadores + GUID.</summary>
/// <param name="Entity">Espacio de identificadores (puerto, roseta o equipo final).</param>
/// <param name="Id">GUID estable de la entidad.</param>
public readonly record struct TraceNodeKey(TraceEntityKind Entity, Guid Id) : IComparable<TraceNodeKey>
{
    /// <summary>Clave de un puerto (de equipo activo o de patch panel).</summary>
    /// <param name="id">Identificador del puerto.</param>
    /// <returns>La clave del nodo.</returns>
    public static TraceNodeKey ForPort(PortId id) => new(TraceEntityKind.Port, id.Value);

    /// <summary>Clave de una roseta.</summary>
    /// <param name="id">Identificador de la roseta.</param>
    /// <returns>La clave del nodo.</returns>
    public static TraceNodeKey ForOutlet(OutletId id) => new(TraceEntityKind.Outlet, id.Value);

    /// <summary>Clave de un equipo final.</summary>
    /// <param name="id">Identificador del equipo final.</param>
    /// <returns>La clave del nodo.</returns>
    public static TraceNodeKey ForEndpoint(EndpointId id) => new(TraceEntityKind.Endpoint, id.Value);

    /// <summary>Orden total determinista (espacio, luego GUID).</summary>
    /// <param name="other">Otra clave.</param>
    /// <returns>Resultado de la comparación.</returns>
    public int CompareTo(TraceNodeKey other)
    {
        var c = Entity.CompareTo(other.Entity);
        return c != 0 ? c : Id.CompareTo(other.Id);
    }

    /// <inheritdoc />
    public override string ToString() => $"{Entity}:{Id:N}";
}

/// <summary>Identificador estable de una conexión física (arista).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct TraceEdgeId(Guid Value) : IComparable<TraceEdgeId>
{
    /// <inheritdoc />
    public int CompareTo(TraceEdgeId other) => Value.CompareTo(other.Value);
}
