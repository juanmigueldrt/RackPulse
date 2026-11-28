using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Edición de la disposición de equipos de un rack por caras (frontal y trasera).</summary>
public interface IRackLayoutEditService
{
    /// <summary>Obtiene una cara de un rack.</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="face">Cara.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La cara, o nulo si el rack no existe.</returns>
    Task<RackFaceDto?> GetRackFaceAsync(RackId rackId, RackFace face, CancellationToken ct = default);

    /// <summary>Mueve un equipo a otra posición U (afecta a las dos caras).</summary>
    /// <param name="placement">Nueva posición.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task MoveDeviceAsync(RackDevicePlacementDto placement, CancellationToken ct = default);

    /// <summary>Monta un equipo nuevo a partir de una plantilla de la librería.</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="templateId">Plantilla.</param>
    /// <param name="positionU">Unidad más baja.</param>
    /// <param name="face">Cara desde la que se monta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo creado, con los puertos de la cara indicada.</returns>
    Task<RackDeviceDto> AddDeviceFromTemplateAsync(RackId rackId, DeviceTemplateId templateId, int positionU, RackFace face, CancellationToken ct = default);

    /// <summary>Desmonta un equipo del rack (sale de ambas caras).</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="deviceId">Equipo.</param>
    /// <param name="face">Cara desde la que se desmonta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task RemoveDeviceAsync(RackId rackId, DeviceId deviceId, RackFace face, CancellationToken ct = default);
}
