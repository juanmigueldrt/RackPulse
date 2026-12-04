namespace RackPulse.Contracts.Dtos;

/// <summary>Roseta de pared y su conexión con el panel y el equipo final.</summary>
/// <param name="Id">Identificador de la roseta.</param>
/// <param name="Code">Código de la roseta impreso en la pared.</param>
/// <param name="Location">Ubicación física de la roseta.</param>
/// <param name="PatchPanelName">Nombre del panel de parcheo al que está conectada, o nulo.</param>
/// <param name="PatchPanelPort">Número de puerto del panel al que está conectada, o nulo.</param>
/// <param name="EndpointName">Nombre del equipo final conectado, o nulo.</param>
public sealed record WallOutletDto(
    OutletId Id,
    string Code,
    string Location,
    string? PatchPanelName,
    int? PatchPanelPort,
    string? EndpointName);

/// <summary>Equipo final conectado a la red.</summary>
/// <param name="Id">Identificador del equipo final.</param>
/// <param name="Name">Nombre del equipo final.</param>
/// <param name="Kind">Tipo de equipo final.</param>
/// <param name="Ip">Dirección IP, o nulo si no tiene.</param>
/// <param name="Mac">Dirección MAC, o nulo si no se conoce.</param>
/// <param name="AssignedTo">Persona o área a la que está asignado, o nulo.</param>
/// <param name="OutletCode">Código de la roseta a la que está conectado, o nulo.</param>
/// <param name="Vendor">Fabricante, o nulo.</param>
public sealed record EndpointDeviceDto(
    EndpointId Id,
    string Name,
    EndpointKind Kind,
    string? Ip,
    string? Mac,
    string? AssignedTo,
    string? OutletCode,
    string? Vendor = null);
