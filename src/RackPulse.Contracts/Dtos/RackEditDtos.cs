namespace RackPulse.Contracts.Dtos;

/// <summary>Una cara (frontal o trasera) de un rack con sus equipos.</summary>
/// <param name="RackId">Identificador del rack.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="Face">Cara mostrada.</param>
/// <param name="HeightU">Altura del rack en U.</param>
/// <param name="Devices">Equipos visibles en esa cara, con los puertos de esa cara.</param>
public sealed record RackFaceDto(
    RackId RackId,
    string RackName,
    RackFace Face,
    int HeightU,
    IReadOnlyList<RackDeviceDto> Devices);

/// <summary>Nueva posición de un equipo dentro de un rack.</summary>
/// <param name="RackId">Identificador del rack.</param>
/// <param name="DeviceId">Identificador del equipo.</param>
/// <param name="PositionU">Unidad más baja que ocupará.</param>
/// <param name="Face">Cara desde la que se edita.</param>
public sealed record RackDevicePlacementDto(
    RackId RackId,
    DeviceId DeviceId,
    int PositionU,
    RackFace Face);
