using RackPulse.Contracts;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Nodo inmutable del grafo de trazabilidad. Lleva los metadatos mínimos para construir el <c>PortTraceDto</c>
/// en memoria, sin reconsultar la base de datos.
/// </summary>
/// <param name="Key">Clave estable del nodo.</param>
public abstract record GraphNode(TraceNodeKey Key)
{
    /// <summary>Tipo de nodo.</summary>
    public abstract TraceNodeKind Kind { get; }

    /// <summary>Texto legible para diagnósticos y logs.</summary>
    public abstract string DisplayName { get; }
}

/// <summary>Puerto de un equipo del rack: equipo activo (<see cref="TraceNodeKind.DevicePort"/>) o patch panel.</summary>
/// <param name="PortId">Identificador del puerto.</param>
/// <param name="RackId">Rack donde está montado el equipo.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="DeviceId">Equipo al que pertenece el puerto.</param>
/// <param name="DeviceName">Nombre del equipo.</param>
/// <param name="DeviceKind">Tipo de equipo; <see cref="DeviceKind.PatchPanel"/> convierte el nodo en puerto de panel.</param>
/// <param name="DevicePositionU">Posición U del equipo en el rack.</param>
/// <param name="PortNumber">Número de puerto impreso en el equipo.</param>
/// <param name="Medium">Medio físico (RJ45/SFP+).</param>
/// <param name="State">Estado de enlace administrativo/telemetría del puerto.</param>
/// <param name="SpeedLabel">Etiqueta de velocidad, o nulo.</param>
/// <param name="VlanLabel">Etiqueta de VLAN, o nulo.</param>
/// <param name="PoE">Indica si el puerto suministra PoE.</param>
/// <param name="Label">Etiqueta física opcional del puerto, o nulo.</param>
public sealed record PortGraphNode(
    PortId PortId,
    RackId RackId,
    string RackName,
    DeviceId DeviceId,
    string DeviceName,
    DeviceKind DeviceKind,
    int DevicePositionU,
    int PortNumber,
    PortMedium Medium,
    PortLinkState State,
    string? SpeedLabel,
    string? VlanLabel,
    bool PoE,
    string? Label = null) : GraphNode(TraceNodeKey.ForPort(PortId))
{
    /// <summary>Indica si el puerto pertenece a un patch panel.</summary>
    public bool IsPatchPanel => DeviceKind == DeviceKind.PatchPanel;

    /// <inheritdoc />
    public override TraceNodeKind Kind => IsPatchPanel ? TraceNodeKind.PatchPanelPort : TraceNodeKind.DevicePort;

    /// <inheritdoc />
    public override string DisplayName => $"{DeviceName} · Puerto {PortNumber}";
}

/// <summary>Roseta de pared o suelo.</summary>
/// <param name="OutletId">Identificador de la roseta.</param>
/// <param name="Code">Código impreso en la roseta.</param>
/// <param name="Location">Ubicación física.</param>
/// <param name="RoomId">Habitación del plano, o nulo.</param>
public sealed record OutletGraphNode(
    OutletId OutletId,
    string Code,
    string Location,
    RoomId? RoomId = null) : GraphNode(TraceNodeKey.ForOutlet(OutletId))
{
    /// <inheritdoc />
    public override TraceNodeKind Kind => TraceNodeKind.Outlet;

    /// <inheritdoc />
    public override string DisplayName => $"Roseta {Code}";
}

/// <summary>Equipo final.</summary>
/// <param name="EndpointId">Identificador del equipo final.</param>
/// <param name="Name">Nombre del equipo.</param>
/// <param name="EndpointKind">Tipo de equipo final.</param>
/// <param name="Ip">Dirección IP, o nulo.</param>
/// <param name="Mac">Dirección MAC, o nulo.</param>
/// <param name="AssignedTo">Usuario o área asignada, o nulo.</param>
public sealed record EndpointGraphNode(
    EndpointId EndpointId,
    string Name,
    EndpointKind EndpointKind,
    string? Ip,
    string? Mac,
    string? AssignedTo) : GraphNode(TraceNodeKey.ForEndpoint(EndpointId))
{
    /// <inheritdoc />
    public override TraceNodeKind Kind => TraceNodeKind.Endpoint;

    /// <inheritdoc />
    public override string DisplayName => Name;
}
