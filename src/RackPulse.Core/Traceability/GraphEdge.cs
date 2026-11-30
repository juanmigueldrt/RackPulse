using RackPulse.Contracts;

namespace RackPulse.Core.Traceability;

/// <summary>Arista inmutable (cable físico) entre dos nodos del grafo. No es dirigida.</summary>
/// <param name="Id">Identificador estable de la conexión.</param>
/// <param name="Kind">Tipo de cable.</param>
/// <param name="A">Extremo A.</param>
/// <param name="B">Extremo B.</param>
/// <param name="FaceA">Cara del nodo A por la que entra el cable.</param>
/// <param name="FaceB">Cara del nodo B por la que entra el cable.</param>
/// <param name="State">Estado físico del enlace.</param>
/// <param name="CableCategory">Tipo/categoría de cable (Cat6, Cat6A, OM4...), o nulo.</param>
/// <param name="Label">Etiqueta física del cable, o nulo.</param>
/// <param name="CableRunId">Tendido del plano asociado, o nulo.</param>
/// <param name="Color">Color del cable (<c>ConnectionEntity.Color</c>, P2 · ORC-218), o nulo.</param>
/// <param name="CableStatus">Estado persistido del cable (Activo/Planificado/Avería), para su estilo visual.</param>
public sealed record GraphEdge(
    TraceEdgeId Id,
    TraceEdgeKind Kind,
    TraceNodeKey A,
    TraceNodeKey B,
    TraceFace FaceA = TraceFace.Unspecified,
    TraceFace FaceB = TraceFace.Unspecified,
    TraceEdgeState State = TraceEdgeState.Unknown,
    string? CableCategory = null,
    string? Label = null,
    CableRunId? CableRunId = null,
    string? Color = null,
    RackPulse.Contracts.Commands.CableStatus CableStatus = RackPulse.Contracts.Commands.CableStatus.Active)
{
    /// <summary>Indica si la arista toca el nodo indicado.</summary>
    /// <param name="key">Nodo.</param>
    /// <returns>Verdadero si es uno de sus extremos.</returns>
    public bool Touches(TraceNodeKey key) => A == key || B == key;

    /// <summary>Extremo opuesto a <paramref name="key"/>.</summary>
    /// <param name="key">Uno de los extremos.</param>
    /// <returns>El otro extremo (el mismo si es un bucle).</returns>
    public TraceNodeKey Other(TraceNodeKey key) => A == key ? B : A;

    /// <summary>Indica si la arista une un nodo consigo mismo.</summary>
    public bool IsSelfLoop => A == B;

    /// <summary>
    /// Cara efectiva del nodo <paramref name="key"/> para esta arista. Si no está especificada se deduce:
    /// <see cref="TraceEdgeKind.StructuredCabling"/> entra por <see cref="TraceFace.Back"/>; latiguillos y
    /// latiguillos de usuario por <see cref="TraceFace.Front"/>.
    /// </summary>
    /// <param name="key">Uno de los extremos.</param>
    /// <returns>Cara efectiva.</returns>
    public TraceFace FaceAt(TraceNodeKey key)
    {
        var face = A == key ? FaceA : FaceB;
        if (face != TraceFace.Unspecified) return face;
        return Kind == TraceEdgeKind.StructuredCabling ? TraceFace.Back : TraceFace.Front;
    }
}
