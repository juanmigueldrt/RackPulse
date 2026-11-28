using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Filas planas para las pestañas de Recursos (Locales se obtiene de ISiteQueryService).</summary>
public interface IResourceQueryService
{
    /// <summary>Filas de la pestaña Pisos.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de filas.</returns>
    Task<IReadOnlyList<FloorRowDto>> GetFloorRowsAsync(CancellationToken ct = default);

    /// <summary>Filas de la pestaña Habitaciones.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de filas.</returns>
    Task<IReadOnlyList<RoomRowDto>> GetRoomRowsAsync(CancellationToken ct = default);

    /// <summary>Filas de la pestaña Dispositivos.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de filas.</returns>
    Task<IReadOnlyList<DeviceRowDto>> GetDeviceRowsAsync(CancellationToken ct = default);

    /// <summary>Filas de la pestaña Puertos.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de filas.</returns>
    Task<IReadOnlyList<PortRowDto>> GetPortRowsAsync(CancellationToken ct = default);

    /// <summary>Filas de la pestaña Conexiones.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de filas.</returns>
    Task<IReadOnlyList<ConnectionRowDto>> GetConnectionRowsAsync(CancellationToken ct = default);
}
