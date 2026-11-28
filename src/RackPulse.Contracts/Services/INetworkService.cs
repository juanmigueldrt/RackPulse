using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Gestión de redes LAN/VLAN, WLAN y asignación de puertos.</summary>
public interface INetworkService
{
    /// <summary>Obtiene todas las redes cableadas.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de redes.</returns>
    Task<IReadOnlyList<NetworkDto>> GetNetworksAsync(CancellationToken ct = default);

    /// <summary>Crea o actualiza una red. Si el identificador está vacío se crea.</summary>
    /// <param name="network">Red.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La red guardada.</returns>
    Task<NetworkDto> SaveNetworkAsync(NetworkDto network, CancellationToken ct = default);

    /// <summary>Elimina una red que no esté vinculada a ninguna WLAN.</summary>
    /// <param name="networkId">Red.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task DeleteNetworkAsync(NetworkId networkId, CancellationToken ct = default);

    /// <summary>Obtiene todas las WLAN.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de WLAN.</returns>
    Task<IReadOnlyList<WlanDto>> GetWlansAsync(CancellationToken ct = default);

    /// <summary>Crea o actualiza una WLAN. Si el identificador está vacío se crea.</summary>
    /// <param name="wlan">WLAN.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La WLAN guardada.</returns>
    Task<WlanDto> SaveWlanAsync(WlanDto wlan, CancellationToken ct = default);

    /// <summary>Elimina una WLAN.</summary>
    /// <param name="wlanId">WLAN.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task DeleteWlanAsync(WlanId wlanId, CancellationToken ct = default);

    /// <summary>Obtiene las asignaciones de puertos de una planta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de asignaciones.</returns>
    Task<IReadOnlyList<PortAssignmentDto>> GetPortAssignmentsAsync(FloorId floorId, CancellationToken ct = default);

    /// <summary>Asigna un puerto o roseta a una red (sustituye la asignación previa del mismo puerto o roseta).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="assignment">Asignación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task AssignAsync(FloorId floorId, PortAssignmentDto assignment, CancellationToken ct = default);

    /// <summary>Quita la asignación de un puerto o roseta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="portId">Puerto, o nulo.</param>
    /// <param name="outletId">Roseta, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task UnassignAsync(FloorId floorId, PortId? portId, OutletId? outletId, CancellationToken ct = default);
}
