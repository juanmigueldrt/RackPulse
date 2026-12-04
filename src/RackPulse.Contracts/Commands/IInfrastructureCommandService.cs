using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Commands;

// Contratos de ESCRITURA de la infraestructura física. Las lecturas siguen en IRackQueryService, IResourceQueryService…
// Reglas comunes de toda implementación:
//  • Validan con ITopologyValidationService antes de persistir; con errores devuelven CommandResult.Fail y no tocan SQLite.
//  • Con éxito persisten en una transacción junto con su entrada de Actividad, recalculan el estado de los puertos
//    afectados, llaman a ITraceabilityGraphService.Invalidate() y devuelven los avisos en CommandResult.Warnings.
//  • No lanzan por errores de negocio (no existe, duplicado, en uso…): los devuelven como CommandResult.Fail.

/// <summary>Racks, equipos montados y puertos.</summary>
public interface IRackCommandService
{
    /// <summary>Da de alta un rack.</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resumen del rack creado.</returns>
    Task<CommandResult<RackSummaryDto>> CreateRackAsync(CreateRackCommand command, CancellationToken ct = default);

    /// <summary>Edita nombre, ubicación y altura de un rack.</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resumen actualizado.</returns>
    Task<CommandResult<RackSummaryDto>> UpdateRackAsync(UpdateRackCommand command, CancellationToken ct = default);

    /// <summary>
    /// Borra un rack. Si tiene equipos y <paramref name="cascade"/> es falso, falla con <see cref="CommandErrorCode.InUse"/>;
    /// con cascada borra equipos, puertos y conexiones (latiguillos hacia otros racks incluidos) y recalcula los puertos remotos.
    /// </summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="cascade">Borrar también su contenido.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteRackAsync(RackId rackId, bool cascade = false, CancellationToken ct = default);

    /// <summary>Monta un equipo generando sus puertos (plantilla o <see cref="DevicePortProfile"/>). Valida U y nombre.</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo con los puertos de ambas caras.</returns>
    Task<CommandResult<RackDeviceDto>> CreateDeviceAsync(CreateDeviceCommand command, CancellationToken ct = default);

    /// <summary>Edita un equipo (nombre, modelo, posición, altura, rack). Valida solapamiento y límites.</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo actualizado con los puertos de ambas caras.</returns>
    Task<CommandResult<RackDeviceDto>> UpdateDeviceAsync(UpdateDeviceCommand command, CancellationToken ct = default);

    /// <summary>Mueve un equipo a otra U (y opcionalmente a otro rack). Valida solapamiento y límites.</summary>
    /// <param name="deviceId">Equipo.</param>
    /// <param name="positionU">Nueva unidad más baja.</param>
    /// <param name="targetRackId">Rack destino, o nulo para el actual.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo movido.</returns>
    Task<CommandResult<RackDeviceDto>> MoveDeviceAsync(DeviceId deviceId, int positionU, RackId? targetRackId = null, CancellationToken ct = default);

    /// <summary>Desmonta un equipo con sus puertos y conexiones; recalcula los puertos del otro extremo.</summary>
    /// <param name="deviceId">Equipo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteDeviceAsync(DeviceId deviceId, CancellationToken ct = default);

    /// <summary>Edita etiqueta, VLAN, PoE, velocidad y estado de un puerto.</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El puerto actualizado.</returns>
    Task<CommandResult<PortDto>> UpdatePortAsync(UpdatePortCommand command, CancellationToken ct = default);
}

/// <summary>Rosetas y equipos finales.</summary>
public interface IOutletEndpointCommandService
{
    /// <summary>Da de alta una roseta.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La roseta creada.</returns>
    Task<CommandResult<WallOutletDto>> CreateOutletAsync(OutletDraft draft, CancellationToken ct = default);

    /// <summary>Edita una roseta.</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La roseta actualizada.</returns>
    Task<CommandResult<WallOutletDto>> UpdateOutletAsync(OutletId outletId, OutletDraft draft, CancellationToken ct = default);

    /// <summary>Borra una roseta y sus conexiones (cableado estructurado y conexión de usuario).</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteOutletAsync(OutletId outletId, CancellationToken ct = default);

    /// <summary>Da de alta un equipo final y, si se indica, lo conecta a una roseta (valida IP/MAC duplicada, roseta ocupada y PoE).</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="outletId">Roseta a la que conectarlo, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo final creado.</returns>
    Task<CommandResult<EndpointDeviceDto>> CreateEndpointAsync(EndpointDraft draft, OutletId? outletId = null, CancellationToken ct = default);

    /// <summary>Edita un equipo final y, opcionalmente, cambia su roseta.</summary>
    /// <param name="endpointId">Equipo final.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="outletChange">Qué hacer con su roseta.</param>
    /// <param name="outletId">Roseta destino si <paramref name="outletChange"/> es <see cref="EndpointOutletChange.Connect"/>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo final actualizado.</returns>
    Task<CommandResult<EndpointDeviceDto>> UpdateEndpointAsync(
        EndpointId endpointId,
        EndpointDraft draft,
        EndpointOutletChange outletChange = EndpointOutletChange.Keep,
        OutletId? outletId = null,
        CancellationToken ct = default);

    /// <summary>Borra un equipo final y su conexión de usuario.</summary>
    /// <param name="endpointId">Equipo final.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteEndpointAsync(EndpointId endpointId, CancellationToken ct = default);
}

/// <summary>Cableado físico: latiguillos, cableado estructurado y conexiones de usuario.</summary>
public interface IConnectionCommandService
{
    /// <summary>Latiguillo (PatchCable): puerto de switch/router ↔ puerto frontal de patch panel, o uplink equipo ↔ equipo.</summary>
    /// <param name="devicePortId">Puerto del equipo activo.</param>
    /// <param name="panelPortId">Puerto frontal del panel (o de otro equipo).</param>
    /// <param name="attributes">Atributos del cable, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La conexión creada (con avisos PoE si los hay).</returns>
    Task<CommandResult<ConnectionDto>> ConnectSwitchToPatchPanelAsync(PortId devicePortId, PortId panelPortId, CableAttributes? attributes = null, CancellationToken ct = default);

    /// <summary>Cableado estructurado (StructuredCabling): puerto trasero de patch panel ↔ roseta. Un puerto frontal se traduce a su gemelo trasero.</summary>
    /// <param name="panelPortId">Puerto del panel (trasero, o frontal con gemelo trasero).</param>
    /// <param name="outletId">Roseta.</param>
    /// <param name="attributes">Atributos del cable, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La conexión creada.</returns>
    Task<CommandResult<ConnectionDto>> ConnectPatchPanelToOutletAsync(PortId panelPortId, OutletId outletId, CableAttributes? attributes = null, CancellationToken ct = default);

    /// <summary>Conexión de usuario (UserDrop): roseta ↔ equipo final.</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="endpointId">Equipo final.</param>
    /// <param name="attributes">Atributos del cable, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La conexión creada (con avisos PoE si los hay).</returns>
    Task<CommandResult<ConnectionDto>> ConnectOutletToEndpointAsync(OutletId outletId, EndpointId endpointId, CableAttributes? attributes = null, CancellationToken ct = default);

    /// <summary>Alta genérica de una conexión (cualquier tipo y forma admitida por la validación).</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La conexión creada.</returns>
    Task<CommandResult<ConnectionDto>> CreateConnectionAsync(CreateConnectionCommand command, CancellationToken ct = default);

    /// <summary>Edita etiqueta, categoría, longitud, color y estado de un cable; opcionalmente re-parchea sus extremos.</summary>
    /// <param name="command">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La conexión actualizada.</returns>
    Task<CommandResult<ConnectionDto>> UpdateConnectionAsync(UpdateConnectionCommand command, CancellationToken ct = default);

    /// <summary>Quita una conexión y recalcula sus puertos.</summary>
    /// <param name="connectionId">Conexión.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DisconnectConnectionAsync(Guid connectionId, CancellationToken ct = default);

    /// <summary>
    /// Libera un puerto (clic derecho «Liberar puerto» en el rack): quita las conexiones de ese puerto. Si es de un patch
    /// panel y se indica <paramref name="face"/>, actúa sobre el puerto de esa cara (frontal = latiguillo, trasera = roseta).
    /// </summary>
    /// <param name="portId">Puerto.</param>
    /// <param name="face">Cara a liberar, o nulo para la del propio puerto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Número de conexiones quitadas (0 si ya estaba libre).</returns>
    Task<CommandResult<int>> FreePortAsync(PortId portId, RackFace? face = null, CancellationToken ct = default);
}

/// <summary>Operaciones en lote (ORC-270): eliminación y movimiento atómicos sobre múltiples elementos.</summary>
public interface IBatchInfraCommandService
{
    /// <summary>Elimina N equipos en una sola transacción SQLite. Falla si algún ID no existe o pertenece a otra organización.</summary>
    Task<CommandResult<BatchDeleteResult>> DeleteDevicesBatchAsync(IReadOnlyCollection<DeviceId> deviceIds, CancellationToken ct = default);

    /// <summary>Elimina N rosetas en una sola transacción SQLite. Falla si algún ID no existe o pertenece a otra organización.</summary>
    Task<CommandResult<BatchDeleteResult>> DeleteOutletsBatchAsync(IReadOnlyCollection<OutletId> outletIds, CancellationToken ct = default);

    /// <summary>Elimina N equipos finales en una sola transacción SQLite. Falla si algún ID no existe o pertenece a otra organización.</summary>
    Task<CommandResult<BatchDeleteResult>> DeleteEndpointsBatchAsync(IReadOnlyCollection<EndpointId> endpointIds, CancellationToken ct = default);

    /// <summary>Mueve N equipos al rack destino asignando posiciones U consecutivas desde la primera libre.</summary>
    Task<CommandResult<BatchMoveResult>> MoveDevicesToRackBatchAsync(IReadOnlyCollection<DeviceId> deviceIds, RackId targetRackId, CancellationToken ct = default);

    /// <summary>Mueve N rosetas a la sala destino en una sola transacción.</summary>
    Task<CommandResult<BatchMoveResult>> MoveOutletsBatchAsync(IReadOnlyCollection<OutletId> outletIds, RoomId targetRoomId, CancellationToken ct = default);
}

/// <summary>Resultado de una eliminación en lote.</summary>
/// <param name="DeletedCount">Elementos eliminados.</param>
/// <param name="ConnectionsRemoved">Conexiones eliminadas en cascada.</param>
public sealed record BatchDeleteResult(int DeletedCount, int ConnectionsRemoved);

/// <summary>Resultado de un movimiento en lote.</summary>
/// <param name="MovedCount">Elementos movidos.</param>
public sealed record BatchMoveResult(int MovedCount);

/// <summary>Fachada con todos los comandos de infraestructura física (una sola instancia sirve las tres interfaces).</summary>
public interface IInfrastructureCommandService : IRackCommandService, IOutletEndpointCommandService, IConnectionCommandService, IBatchInfraCommandService
{
}
