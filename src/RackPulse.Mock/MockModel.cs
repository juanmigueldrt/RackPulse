using RackPulse.Contracts;

namespace RackPulse.Mock;

/// <summary>Rack simulado con sus equipos.</summary>
internal sealed record MockRack(
    RackId Id,
    string Name,
    string Location,
    int HeightU,
    IReadOnlyList<MockDevice> Devices);

/// <summary>Equipo simulado montado en un rack.</summary>
internal sealed record MockDevice(
    DeviceId Id,
    RackId RackId,
    string Name,
    DeviceKind Kind,
    string Model,
    int PositionU,
    int HeightU,
    IReadOnlyList<MockPort> Ports);

/// <summary>Puerto simulado de un equipo.</summary>
internal sealed record MockPort(
    PortId Id,
    DeviceId DeviceId,
    int Number,
    PortMedium Medium,
    string? SpeedLabel,
    bool PoE,
    int Row,
    int Column);

/// <summary>Roseta de pared simulada.</summary>
internal sealed record MockOutlet(OutletId Id, string Code, string Location);

/// <summary>Equipo final simulado.</summary>
internal sealed record MockEndpoint(
    EndpointId Id,
    string Name,
    EndpointKind Kind,
    string Ip,
    string Mac,
    string? AssignedTo);

/// <summary>
/// Modelo completo de datos simulados, antes de calcular las trazas.
/// Los enlaces son simétricos en <see cref="Cords"/>: latiguillos (equipo-panel) y uplinks (equipo-equipo).
/// </summary>
internal sealed record MockModel(
    IReadOnlyList<MockRack> Racks,
    IReadOnlyList<MockOutlet> Outlets,
    IReadOnlyList<MockEndpoint> Endpoints,
    IReadOnlyDictionary<PortId, PortId> Cords,
    IReadOnlyDictionary<PortId, OutletId> OutletByPanelPort,
    IReadOnlyDictionary<OutletId, EndpointId> EndpointByOutlet,
    IReadOnlySet<PortId> DisabledPorts);
