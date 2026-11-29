using RackPulse.Contracts;
using RackPulse.Contracts.Validation;

namespace RackPulse.Core.Validation;

/// <summary>Rack en el snapshot de validación.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Nombre.</param>
/// <param name="TotalU">Altura total en U.</param>
public sealed record TopologyRack(Guid Id, string Name, int TotalU);

/// <summary>Equipo montado en un rack.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="RackId">Rack.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="StartU">Unidad más baja ocupada.</param>
/// <param name="HeightU">Altura en U.</param>
/// <param name="PoeBudgetWatts">Presupuesto PoE en vatios, o nulo si se desconoce.</param>
/// <param name="Ip">IP de gestión, o nulo (SQLite no la persiste; sí puede venir de una importación).</param>
/// <param name="Mac">MAC, o nulo.</param>
public sealed record TopologyDevice(
    Guid Id,
    Guid RackId,
    string Name,
    DeviceKind Kind,
    int StartU,
    int HeightU,
    int? PoeBudgetWatts = null,
    string? Ip = null,
    string? Mac = null)
{
    /// <summary>Unidad más alta ocupada.</summary>
    public int EndU => StartU + Math.Max(HeightU, 1) - 1;
}

/// <summary>Puerto de un equipo.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="DeviceId">Equipo.</param>
/// <param name="Face">Cara física del puerto.</param>
/// <param name="Number">Número.</param>
/// <param name="Medium">Medio físico.</param>
/// <param name="PoE">Indica si suministra PoE.</param>
/// <param name="State">Estado de enlace.</param>
/// <param name="Label">Etiqueta, o nulo.</param>
public sealed record TopologyPort(
    Guid Id,
    Guid DeviceId,
    RackFace Face,
    int Number,
    PortMedium Medium,
    bool PoE,
    PortLinkState State = PortLinkState.Free,
    string? Label = null);

/// <summary>Roseta (siempre RJ45 / UTP).</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Code">Código impreso.</param>
public sealed record TopologyOutlet(Guid Id, string Code);

/// <summary>Equipo final.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Ip">IP, o nulo.</param>
/// <param name="Mac">MAC, o nulo.</param>
/// <param name="PoeDrawWatts">Consumo PoE en vatios, o nulo.</param>
/// <param name="RequiresPoe">Requiere PoE explícitamente (también se considera que lo requiere si <paramref name="PoeDrawWatts"/> &gt; 0).</param>
public sealed record TopologyEndpoint(Guid Id, string Name, string? Ip = null, string? Mac = null, double? PoeDrawWatts = null, bool RequiresPoe = false);

/// <summary>Conexión física (misma forma que <c>ConnectionEntity</c>).</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="FromPortId">Puerto origen (PatchCable/StructuredCabling).</param>
/// <param name="ToPortId">Puerto destino (PatchCable).</param>
/// <param name="FromOutletId">Roseta origen (UserDrop).</param>
/// <param name="ToOutletId">Roseta destino (StructuredCabling).</param>
/// <param name="ToEndpointId">Equipo final destino (UserDrop).</param>
/// <param name="FromFace">Cara explícita en el puerto origen, o nulo para la cara por defecto.</param>
/// <param name="ToFace">Cara explícita en el puerto destino, o nulo para la cara por defecto.</param>
public sealed record TopologyConnection(
    Guid Id,
    TopologyConnectionKind Kind,
    Guid? FromPortId = null,
    Guid? ToPortId = null,
    Guid? FromOutletId = null,
    Guid? ToOutletId = null,
    Guid? ToEndpointId = null,
    RackFace? FromFace = null,
    RackFace? ToFace = null);

/// <summary>
/// Foto inmutable de la topología. La construye <see cref="ITopologyValidationSource"/> (SQLite) o cualquier
/// importador (JSON) para validar en memoria sin tocar la base de datos.
/// </summary>
/// <param name="Racks">Racks.</param>
/// <param name="Devices">Equipos.</param>
/// <param name="Ports">Puertos.</param>
/// <param name="Outlets">Rosetas.</param>
/// <param name="Endpoints">Equipos finales.</param>
/// <param name="Connections">Conexiones (incluidas las planificadas: reservan el puerto).</param>
public sealed record TopologyValidationSnapshot(
    IReadOnlyList<TopologyRack> Racks,
    IReadOnlyList<TopologyDevice> Devices,
    IReadOnlyList<TopologyPort> Ports,
    IReadOnlyList<TopologyOutlet> Outlets,
    IReadOnlyList<TopologyEndpoint> Endpoints,
    IReadOnlyList<TopologyConnection> Connections)
{
    /// <summary>Snapshot vacío.</summary>
    public static TopologyValidationSnapshot Empty { get; } = new(
        Array.Empty<TopologyRack>(), Array.Empty<TopologyDevice>(), Array.Empty<TopologyPort>(),
        Array.Empty<TopologyOutlet>(), Array.Empty<TopologyEndpoint>(), Array.Empty<TopologyConnection>());
}
