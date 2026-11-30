using RackPulse.Contracts;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Repositories;

/// <summary>Uso de un rack (solo cara frontal, igual que los resúmenes de la Fase 1).</summary>
/// <param name="RackId">Rack.</param>
/// <param name="DeviceCount">Equipos montados.</param>
/// <param name="UsedPorts">Puertos frontales con estado distinto de <see cref="PortLinkState.Free"/>.</param>
/// <param name="TotalPorts">Puertos frontales.</param>
public sealed record RackUsage(Guid RackId, int DeviceCount, int UsedPorts, int TotalPorts);

/// <summary>Puerto con los datos de su equipo y rack (proyección plana, sin entidades de navegación).</summary>
/// <param name="Port">Puerto (sin seguimiento).</param>
/// <param name="RackId">Rack.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="DeviceName">Nombre del equipo.</param>
/// <param name="DeviceKind">Tipo de equipo.</param>
/// <param name="DevicePositionU">Posición U del equipo.</param>
public sealed record PortDetail(PortEntity Port, Guid RackId, string RackName, string DeviceName, DeviceKind DeviceKind, int DevicePositionU);

/// <summary>Conexiones resueltas de una roseta: panel por cableado estructurado y equipo final por conexión de usuario.</summary>
/// <param name="OutletId">Roseta.</param>
/// <param name="PanelPortId">Puerto (trasero) del panel, o nulo.</param>
/// <param name="PanelName">Nombre del panel, o nulo.</param>
/// <param name="PanelPortNumber">Número del puerto del panel, o nulo.</param>
/// <param name="EndpointId">Equipo final, o nulo.</param>
/// <param name="EndpointName">Nombre del equipo final, o nulo.</param>
public sealed record OutletLink(Guid OutletId, Guid? PanelPortId, string? PanelName, int? PanelPortNumber, Guid? EndpointId, string? EndpointName);

/// <summary>Extremo de conexión en un puerto de un rack, con lo necesario para pintar el cable (ORC-218).</summary>
/// <param name="PortId">Puerto.</param>
/// <param name="DeviceId">Equipo del puerto.</param>
/// <param name="PortNumber">Número del puerto.</param>
/// <param name="Face">Cara del puerto.</param>
/// <param name="Kind">Tipo de conexión.</param>
/// <param name="Color">Color guardado, o nulo.</param>
/// <param name="Status">Estado de la conexión.</param>
public sealed record PortCableLink(Guid PortId, Guid DeviceId, int PortNumber, RackFace Face, ConnectionKind Kind, string? Color, ConnectionStatus Status);

/// <summary>Racks (agregado raíz de la infraestructura física).</summary>
public interface IRackRepository
{
    /// <summary>Todos los racks sin equipos, por nombre (ordinal).</summary>
    Task<IReadOnlyList<RackEntity>> ListAsync(CancellationToken ct = default);

    /// <summary>Un rack sin equipos, o nulo.</summary>
    Task<RackEntity?> FindAsync(Guid rackId, CancellationToken ct = default);

    /// <summary>
    /// Un rack con sus equipos (de mayor a menor U) y los puertos de la cara indicada (por número),
    /// o de ambas caras si <paramref name="face"/> es nulo. Consulta dividida: 3 sentencias, sin N+1.
    /// </summary>
    Task<RackEntity?> GetWithDevicesAsync(Guid rackId, RackFace? face = null, CancellationToken ct = default);

    /// <summary>Uso de cada rack en dos consultas agrupadas.</summary>
    Task<IReadOnlyDictionary<Guid, RackUsage>> GetUsageAsync(CancellationToken ct = default);

    /// <summary>Racks colocados en el plano de una planta (con posición), por nombre.</summary>
    Task<IReadOnlyList<RackEntity>> ListPlacedOnFloorAsync(Guid floorId, CancellationToken ct = default);

    /// <summary>Inserta un rack (sin equipos).</summary>
    Task AddAsync(RackEntity rack, CancellationToken ct = default);

    /// <summary>Actualiza los datos escalares de un rack.</summary>
    /// <returns>Falso si no existe.</returns>
    Task<bool> UpdateAsync(RackEntity rack, CancellationToken ct = default);

    /// <summary>Coloca, mueve o retira (<paramref name="floorId"/> nulo) un rack del plano.</summary>
    /// <returns>Falso si no existe.</returns>
    Task<bool> SetPlacementAsync(Guid rackId, Guid? floorId, double? planX, double? planY, double rotationDeg, double? widthPx = null, double? depthPx = null, CancellationToken ct = default);

    /// <summary>Borra un rack con sus equipos, puertos y conexiones (cascada).</summary>
    /// <returns>Falso si no existía.</returns>
    Task<bool> DeleteAsync(Guid rackId, CancellationToken ct = default);
}

/// <summary>Equipos montados en racks.</summary>
public interface IDeviceRepository
{
    /// <summary>Un equipo, con o sin sus puertos (por cara y número).</summary>
    Task<DeviceEntity?> FindAsync(Guid deviceId, bool includePorts = false, CancellationToken ct = default);

    /// <summary>Equipos de un rack (sin puertos), de mayor a menor U.</summary>
    Task<IReadOnlyList<DeviceEntity>> ListByRackAsync(Guid rackId, CancellationToken ct = default);

    /// <summary>Inserta un equipo con los puertos de <see cref="DeviceEntity.Ports"/>.</summary>
    Task AddAsync(DeviceEntity device, CancellationToken ct = default);

    /// <summary>Cambia la posición U de un equipo.</summary>
    /// <returns>Falso si no existe.</returns>
    Task<bool> MoveAsync(Guid deviceId, int positionU, CancellationToken ct = default);

    /// <summary>Borra un equipo con sus puertos y conexiones (cascada).</summary>
    /// <returns>Falso si no existía.</returns>
    Task<bool> DeleteAsync(Guid deviceId, CancellationToken ct = default);
}

/// <summary>Puertos de los equipos.</summary>
public interface IPortRepository
{
    /// <summary>Puertos de un equipo, por cara y número.</summary>
    Task<IReadOnlyList<PortEntity>> ListByDeviceAsync(Guid deviceId, RackFace? face = null, CancellationToken ct = default);

    /// <summary>Todos los puertos (opcionalmente de una cara) con su equipo y rack, en una sola consulta.</summary>
    Task<IReadOnlyList<PortDetail>> ListDetailedAsync(RackFace? face = null, CancellationToken ct = default);

    /// <summary>Etiqueta «Equipo · Puerto N» de cada puerto de ambas caras.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetLabelsAsync(CancellationToken ct = default);

    /// <summary>Actualiza estado, velocidad, VLAN, PoE y etiqueta de un puerto.</summary>
    /// <returns>Falso si no existe.</returns>
    Task<bool> UpdateAsync(PortEntity port, CancellationToken ct = default);
}

/// <summary>Rosetas.</summary>
public interface IOutletRepository
{
    /// <summary>Todas las rosetas por código (ordinal).</summary>
    Task<IReadOnlyList<OutletEntity>> ListAsync(CancellationToken ct = default);

    /// <summary>Una roseta, o nulo.</summary>
    Task<OutletEntity?> FindAsync(Guid outletId, CancellationToken ct = default);

    /// <summary>Rosetas colocadas en el plano de una planta (con posición), por código.</summary>
    Task<IReadOnlyList<OutletEntity>> ListPlacedOnFloorAsync(Guid floorId, CancellationToken ct = default);

    /// <summary>Inserta una roseta.</summary>
    Task AddAsync(OutletEntity outlet, CancellationToken ct = default);

    /// <summary>Actualiza una roseta.</summary>
    /// <returns>Falso si no existe.</returns>
    Task<bool> UpdateAsync(OutletEntity outlet, CancellationToken ct = default);

    /// <summary>Borra una roseta y sus conexiones (cascada).</summary>
    /// <returns>Falso si no existía.</returns>
    Task<bool> DeleteAsync(Guid outletId, CancellationToken ct = default);
}

/// <summary>Equipos finales.</summary>
public interface IEndpointRepository
{
    /// <summary>Todos los equipos finales por nombre (ordinal).</summary>
    Task<IReadOnlyList<EndpointEntity>> ListAsync(CancellationToken ct = default);

    /// <summary>Un equipo final, o nulo.</summary>
    Task<EndpointEntity?> FindAsync(Guid endpointId, CancellationToken ct = default);

    /// <summary>Inserta un equipo final.</summary>
    Task AddAsync(EndpointEntity endpoint, CancellationToken ct = default);

    /// <summary>Actualiza un equipo final.</summary>
    /// <returns>Falso si no existe.</returns>
    Task<bool> UpdateAsync(EndpointEntity endpoint, CancellationToken ct = default);

    /// <summary>Borra un equipo final y su conexión de usuario (cascada).</summary>
    /// <returns>Falso si no existía.</returns>
    Task<bool> DeleteAsync(Guid endpointId, CancellationToken ct = default);
}

/// <summary>Conexiones físicas (latiguillos, cableado estructurado y conexiones de usuario).</summary>
public interface IConnectionRepository
{
    /// <summary>Conexiones, opcionalmente de un tipo.</summary>
    Task<IReadOnlyList<ConnectionEntity>> ListAsync(ConnectionKind? kind = null, CancellationToken ct = default);

    /// <summary>Conexión que toca un puerto por cualquiera de sus extremos, o nulo.</summary>
    Task<ConnectionEntity?> FindByPortAsync(Guid portId, CancellationToken ct = default);

    /// <summary>Panel y equipo final de cada roseta conectada, en dos consultas con proyección.</summary>
    Task<IReadOnlyDictionary<Guid, OutletLink>> GetOutletLinksAsync(CancellationToken ct = default);

    /// <summary>Extremos de conexión en puertos (de ambas caras) de los equipos de un rack, en una consulta con proyección.</summary>
    Task<IReadOnlyList<PortCableLink>> GetRackPortCablesAsync(Guid rackId, CancellationToken ct = default);

    /// <summary>Inserta una conexión (los índices únicos impiden dos cables en un mismo extremo).</summary>
    Task AddAsync(ConnectionEntity connection, CancellationToken ct = default);

    /// <summary>Borra una conexión.</summary>
    /// <returns>Falso si no existía.</returns>
    Task<bool> DeleteAsync(Guid connectionId, CancellationToken ct = default);
}
