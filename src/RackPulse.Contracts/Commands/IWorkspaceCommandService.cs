using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Commands;

// Contratos de ESCRITURA de los 10 módulos. Las lecturas siguen en ISiteQueryService, INetworkService.Get*,
// IDeviceLibraryService.Get*, IProjectService.Get*, IUserDirectoryService.Get*, IAppSettingsService.Get* e IBillingService.Get*.
// Igual que IInfrastructureCommandService: nunca lanzan por errores de negocio, registran Actividad e invalidan el grafo de
// trazabilidad cuando el cambio toca el plano o el cableado.

/// <summary>Locales, plantas, habitaciones, colocación en plano y trazado de cables UTP ortogonales.</summary>
public interface ISiteCommandService
{
    /// <summary>Da de alta un local.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El local creado.</returns>
    Task<CommandResult<SiteDto>> CreateSiteAsync(SiteDraft draft, CancellationToken ct = default);

    /// <summary>Edita un local.</summary>
    /// <param name="siteId">Local.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El local actualizado.</returns>
    Task<CommandResult<SiteDto>> UpdateSiteAsync(SiteId siteId, SiteDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Borra un local con sus plantas, habitaciones, tendidos y asignaciones. Si tiene racks o rosetas colocados y
    /// <paramref name="force"/> es falso, falla con <see cref="CommandErrorCode.InUse"/>; con <paramref name="force"/> quedan sin colocar.
    /// </summary>
    /// <param name="siteId">Local.</param>
    /// <param name="force">Retirar del plano racks y rosetas.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteSiteAsync(SiteId siteId, bool force = false, CancellationToken ct = default);

    /// <summary>
    /// Mueve el punto (pin) de un local en el mapa (UX · ORC-235). Solo cambia latitud y longitud (nombre, dirección,
    /// notas y categoría quedan intactos). Valida coordenadas finitas dentro de [-90, 90] × [-180, 180], exige
    /// <c>EditRacks</c> sobre el local y que pertenezca a la organización activa, y registra Actividad.
    /// </summary>
    /// <param name="siteId">Local.</param>
    /// <param name="location">Nueva posición WGS84.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El local actualizado.</returns>
    Task<CommandResult<SiteDto>> UpdateSiteLocationAsync(SiteId siteId, GeoPoint location, CancellationToken ct = default);

    /// <summary>
    /// ORC-251: quita el pin del local del mapa (<c>HasLocation=false</c>) sin borrar el local ni sus coordenadas. Idempotente.
    /// </summary>
    /// <param name="siteId">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El local actualizado.</returns>
    Task<CommandResult<SiteDto>> ClearSiteLocationAsync(SiteId siteId, CancellationToken ct = default);

    /// <summary>Da de alta una planta.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La planta creada.</returns>
    Task<CommandResult<FloorDto>> CreateFloorAsync(FloorDraft draft, CancellationToken ct = default);

    /// <summary>Edita una planta (no cambia de local).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La planta actualizada.</returns>
    Task<CommandResult<FloorDto>> UpdateFloorAsync(FloorId floorId, FloorDraft draft, CancellationToken ct = default);

    /// <summary>Borra una planta (mismas reglas que <see cref="DeleteSiteAsync"/>).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="force">Retirar del plano racks y rosetas.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteFloorAsync(FloorId floorId, bool force = false, CancellationToken ct = default);

    /// <summary>Da de alta una habitación.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La habitación creada.</returns>
    Task<CommandResult<RoomDto>> CreateRoomAsync(RoomDraft draft, CancellationToken ct = default);

    /// <summary>Edita una habitación (nombre, categoría y contorno).</summary>
    /// <param name="roomId">Habitación.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La habitación actualizada.</returns>
    Task<CommandResult<RoomDto>> UpdateRoomAsync(RoomId roomId, RoomDraft draft, CancellationToken ct = default);

    /// <summary>Borra una habitación (sus rosetas quedan sin habitación).</summary>
    /// <param name="roomId">Habitación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteRoomAsync(RoomId roomId, CancellationToken ct = default);

    /// <summary>Coloca o mueve un rack en el plano de una planta (posición, giro y huella).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="placement">Colocación (se ignora <see cref="RackPlacementDto.RackName"/>).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La colocación guardada.</returns>
    Task<CommandResult<RackPlacementDto>> PlaceRackAsync(FloorId floorId, RackPlacementDto placement, CancellationToken ct = default);

    /// <summary>Retira un rack del plano (sigue existiendo).</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> RemoveRackFromPlanAsync(RackId rackId, CancellationToken ct = default);

    /// <summary>Coloca o mueve una roseta en el plano; si no se indica habitación se deduce de la posición.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="outletId">Roseta.</param>
    /// <param name="position">Posición (px).</param>
    /// <param name="roomId">Habitación, o nulo para deducirla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La colocación guardada.</returns>
    Task<CommandResult<OutletPlacementDto>> PlaceOutletAsync(FloorId floorId, OutletId outletId, PlanPoint position, RoomId? roomId = null, CancellationToken ct = default);

    /// <summary>Fija el giro de la chincheta de una roseta en el plano, o lo devuelve al encuadre automático.</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="angleDeg">Giro en grados (0 = cabeza arriba, sentido horario), o nulo para automático.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> SetOutletPinAngleAsync(OutletId outletId, double? angleDeg, CancellationToken ct = default);

    /// <summary>Retira una roseta del plano (sigue existiendo).</summary>
    /// <param name="outletId">Roseta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> RemoveOutletFromPlanAsync(OutletId outletId, CancellationToken ct = default);

    /// <summary>Traza un cable UTP ortogonal en L (H→V o V→H) con separación de carril.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Trazado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El tendido guardado.</returns>
    Task<CommandResult<CableRunDto>> CreateCableRunAsync(FloorId floorId, CableRunDraft draft, CancellationToken ct = default);

    /// <summary>Modifica un tendido (ruta, codo, separación, etiqueta, extremos).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="runId">Tendido.</param>
    /// <param name="draft">Trazado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El tendido guardado.</returns>
    Task<CommandResult<CableRunDto>> UpdateCableRunAsync(FloorId floorId, CableRunId runId, CableRunDraft draft, CancellationToken ct = default);

    /// <summary>Borra un tendido del plano.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="runId">Tendido.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteCableRunAsync(FloorId floorId, CableRunId runId, CancellationToken ct = default);

    // ---------------------------------------------------------------- P1 · ORC-208: plano subido y escala

    /// <summary>Guarda (o quita, con <paramref name="image"/> nulo) el plano de fondo de una planta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="image">Imagen renderizada, o nulo para quitarla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La planta actualizada.</returns>
    Task<CommandResult<FloorDto>> UpdateFloorPlanAsync(FloorId floorId, FloorPlanImageDraft? image, CancellationToken ct = default);

    /// <summary>Cambia la escala (px/m) de una planta. Valida <paramref name="pxPerMeter"/> &gt; 0 y registra Actividad.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="pxPerMeter">Nueva escala.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La planta actualizada.</returns>
    Task<CommandResult<FloorDto>> UpdateFloorScaleAsync(FloorId floorId, double pxPerMeter, CancellationToken ct = default);

    /// <summary>Actualiza los ajustes de una planta (ID, nombre, nivel, notas, responsable). Gate <c>EditRacks</c>.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Ajustes.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La planta actualizada.</returns>
    Task<CommandResult<FloorDto>> UpdateFloorSettingsAsync(FloorId floorId, FloorSettingsDraft draft, CancellationToken ct = default);

    /// <summary>Guarda opacidad (0..1) y contraste (0..2) del plano; nulo = valor por defecto. Solo presentación: sin historial ni invalidar el grafo.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="opacity">Opacidad, o nulo.</param>
    /// <param name="contrast">Contraste, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> SetFloorPlanAppearanceAsync(FloorId floorId, double? opacity, double? contrast, CancellationToken ct = default);

    // ---------------------------------------------------------------- P1 · ORC-212: geometría de salas y sala DEFAULT

    /// <summary>Garantiza que la planta tenga su sala <c>DEFAULT</c> (idempotente).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La sala DEFAULT (existente o creada).</returns>
    Task<CommandResult<RoomDto>> EnsureDefaultRoomAsync(FloorId floorId, CancellationToken ct = default);

    /// <summary>
    /// Cambia la geometría (rectángulo o polígono) de una habitación. Comprueba solapes con las demás (error o aviso según
    /// <see cref="RoomGeometryDraft.RejectOverlaps"/>) y, si se pide, reasigna racks y rosetas de la planta.
    /// La sala DEFAULT no admite geometría.
    /// </summary>
    /// <param name="roomId">Habitación.</param>
    /// <param name="geometry">Nueva geometría.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La habitación, los solapes y la reasignación aplicada.</returns>
    Task<CommandResult<RoomGeometryResultDto>> UpdateRoomGeometryAsync(RoomId roomId, RoomGeometryDraft geometry, CancellationToken ct = default);

    /// <summary>
    /// Reasigna los racks y rosetas colocados en la planta a la habitación que los contiene por geometría, o a la sala
    /// DEFAULT si no cae en ninguna (los equipos finales siguen a su roseta).
    /// </summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="mode">Todos o solo los desfasados.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Recuento de cambios.</returns>
    Task<CommandResult<RoomReassignmentDto>> ReassignRoomElementsAsync(FloorId floorId, RoomReassignMode mode = RoomReassignMode.All, CancellationToken ct = default);

    /// <summary>
    /// Gira libremente (ORC-234) una o varias salas de la planta alrededor de un pivote común, junto con los racks,
    /// rosetas y asignaciones que contienen; los cables afectados se recalculan ortogonalmente. Operación atómica:
    /// un solape rechazado o un permiso denegado deja la planta intacta. Requiere <c>EditRacks</c> y, si hay rosetas,
    /// asignaciones o cables afectados, también <c>EditCabling</c>.
    /// </summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Salas, ángulo (positivo = horario en pantalla) y opciones.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Salas giradas y recuento de elementos movidos.</returns>
    Task<CommandResult<RoomRotationResultDto>> RotateRoomsAsync(FloorId floorId, RoomRotationDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Duplica (ORC-237) una o varias salas en la planta con contornos ya colocados por la UI
    /// (<c>RoomClonePlanner.PlaceCopies</c>). Nombres únicos calculados en servidor («Barra» → «Barra 2»). Solo se copia
    /// la geometría y los metadatos de la sala (nunca racks, rosetas, equipos ni cables). Operación atómica: un ítem
    /// inválido, un solape rechazado o un permiso denegado no crea ninguna sala. Requiere <c>EditRacks</c>.
    /// </summary>
    /// <param name="floorId">Planta destino.</param>
    /// <param name="draft">Copias a crear y opciones.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Salas creadas y salas existentes con las que solapan (si se admiten solapes).</returns>
    Task<CommandResult<RoomCloneResultDto>> CloneRoomsAsync(FloorId floorId, RoomCloneDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Fusiona salas contiguas o solapadas en una sola (ORC-267): la sala base recibe el contorno unificado, los metadatos
    /// elegidos y todos los racks, rosetas y mobiliario de las absorbidas, que se eliminan. Atómico: un fallo geométrico
    /// (<c>RoomMergeDisjoint</c>, <c>RoomMergeHoles</c>, <c>RoomMergeInvalid</c>) no modifica nada. La sala DEFAULT nunca se
    /// fusiona (<c>InUse</c>). Requiere <c>EditRacks</c>.
    /// </summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Petición.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Sala resultante y recuentos.</returns>
    Task<CommandResult<RoomMergeResultDto>> MergeRoomsAsync(FloorId floorId, RoomMergeDraft draft, CancellationToken ct = default);

    /// <summary>Coloca un elemento de mobiliario en el plano (ORC-268). Requiere <c>EditRacks</c>; la sala se calcula por el centro.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El elemento creado.</returns>
    Task<CommandResult<FurnitureDto>> CreateFurnitureAsync(FloorId floorId, FurnitureDraft draft, CancellationToken ct = default);

    /// <summary>Coloca varios elementos de mobiliario en una sola transacción (duplicar y pegar; ORC-268).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="drafts">Datos de cada elemento.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Los elementos creados, en el orden recibido.</returns>
    Task<CommandResult<IReadOnlyList<FurnitureDto>>> CreateFurnitureBatchAsync(FloorId floorId, IReadOnlyList<FurnitureDraft> drafts, CancellationToken ct = default);

    /// <summary>Edita un elemento de mobiliario. Si estaba bloqueado y sigue bloqueado, cambiar la geometría es <c>Invalid</c>.</summary>
    /// <param name="id">Elemento.</param>
    /// <param name="draft">Nuevos datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El elemento actualizado.</returns>
    Task<CommandResult<FurnitureDto>> UpdateFurnitureAsync(FurnitureId id, FurnitureDraft draft, CancellationToken ct = default);

    /// <summary>Borra elementos de mobiliario (el bloqueo no impide borrar).</summary>
    /// <param name="ids">Elementos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteFurnitureAsync(IReadOnlyList<FurnitureId> ids, CancellationToken ct = default);

    /// <summary>Trae al frente o envía atrás un elemento; renumera el orden Z de la planta de 0 a n−1.</summary>
    /// <param name="id">Elemento.</param>
    /// <param name="move">Movimiento.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El elemento con su nuevo orden.</returns>
    Task<CommandResult<FurnitureDto>> ReorderFurnitureAsync(FurnitureId id, FurnitureZMove move, CancellationToken ct = default);

    /// <summary>Crea una pared (recta o arco) en la planta (editor de planos v2). Requiere <c>EditRacks</c>.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La pared creada.</returns>
    Task<CommandResult<FloorPlanWallDto>> CreateWallAsync(FloorId floorId, FloorPlanWallDraft draft, CancellationToken ct = default);

    /// <summary>Edita una pared (geometría, grosor, altura, tipo y etiqueta).</summary>
    /// <param name="id">Pared.</param>
    /// <param name="draft">Nuevos datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La pared actualizada.</returns>
    Task<CommandResult<FloorPlanWallDto>> UpdateWallAsync(FloorPlanWallId id, FloorPlanWallDraft draft, CancellationToken ct = default);

    /// <summary>Divide una pared en dos en el parámetro <paramref name="t"/> (0,1), de forma atómica.</summary>
    /// <param name="id">Pared.</param>
    /// <param name="t">Fracción del recorrido donde se corta (por defecto 0,5).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Las dos paredes resultantes (primera mitad, segunda mitad).</returns>
    Task<CommandResult<IReadOnlyList<FloorPlanWallDto>>> SplitWallAsync(FloorPlanWallId id, double t = 0.5, CancellationToken ct = default);

    /// <summary>Borra paredes del plano.</summary>
    /// <param name="ids">Paredes.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteWallsAsync(IReadOnlyList<FloorPlanWallId> ids, CancellationToken ct = default);

    // ---------------------------------------------------------------- UX · ORC-238: Deshacer/Rehacer del editor de planos

    /// <summary>
    /// Captura (ORC-238) el estado completo del plano de una planta de la organización activa: salas, racks y rosetas
    /// colocados, asignaciones y tendidos de cable. Una planta de otra organización devuelve <see cref="CommandErrorCode.NotFound"/>.
    /// </summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La instantánea del plano.</returns>
    Task<CommandResult<FloorPlanSnapshotDto>> CaptureFloorPlanSnapshotAsync(FloorId floorId, CancellationToken ct = default);

    /// <summary>
    /// Restaura (ORC-238) el plano de una planta a <paramref name="target"/> en una única transacción. Si el estado actual
    /// no coincide con <paramref name="expectedCurrentHash"/> (<c>FloorPlanSnapshotHasher</c>) falla con
    /// <see cref="CommandErrorCode.Conflict"/> sin tocar nada. Recrea con el mismo Id las salas y cables que falten, borra
    /// los sobrantes y nunca borra ni modifica la sala DEFAULT. Requiere <c>EditRacks</c> y, si cambian rosetas,
    /// asignaciones o cables, también <c>EditCabling</c>.
    /// </summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="target">Estado a restaurar.</param>
    /// <param name="expectedCurrentHash">Huella esperada del estado actual.</param>
    /// <param name="descriptionForActivity">Texto para el registro de Actividad.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El estado restaurado (leído tras guardar).</returns>
    Task<CommandResult<FloorPlanSnapshotDto>> RestoreFloorPlanSnapshotAsync(FloorId floorId, FloorPlanSnapshotDto target, string expectedCurrentHash, string descriptionForActivity, CancellationToken ct = default);
}

/// <summary>Redes LAN/VLAN, WLAN y asignación de puertos.</summary>
public interface INetworkCommandService
{
    /// <summary>Crea (Id vacío) o edita una red LAN/VLAN.</summary>
    /// <param name="network">Red.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La red guardada.</returns>
    Task<CommandResult<NetworkDto>> SaveNetworkAsync(NetworkDto network, CancellationToken ct = default);

    /// <summary>Borra una red (falla si alguna WLAN la usa).</summary>
    /// <param name="networkId">Red.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteNetworkAsync(NetworkId networkId, CancellationToken ct = default);

    /// <summary>Crea (Id vacío) o edita una WLAN.</summary>
    /// <param name="wlan">WLAN.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La WLAN guardada.</returns>
    Task<CommandResult<WlanDto>> SaveWlanAsync(WlanDto wlan, CancellationToken ct = default);

    /// <summary>Borra una WLAN.</summary>
    /// <param name="wlanId">WLAN.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteWlanAsync(WlanId wlanId, CancellationToken ct = default);

    /// <summary>Asigna un puerto o roseta a una red en una planta (y refleja la VLAN en el puerto).</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="assignment">Asignación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> AssignPortAsync(FloorId floorId, PortAssignmentDto assignment, CancellationToken ct = default);

    /// <summary>Quita las asignaciones de un puerto o roseta en una planta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="portId">Puerto, o nulo.</param>
    /// <param name="outletId">Roseta, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> UnassignPortAsync(FloorId floorId, PortId? portId, OutletId? outletId, CancellationToken ct = default);
}

/// <summary>Librería de plantillas Front/Back.</summary>
public interface ILibraryCommandService
{
    /// <summary>Crea (Id vacío) o edita una plantilla con sus puertos frontales y traseros.</summary>
    /// <param name="template">Plantilla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La plantilla guardada.</returns>
    Task<CommandResult<DeviceTemplateDto>> SaveTemplateAsync(DeviceTemplateDto template, CancellationToken ct = default);

    /// <summary>Borra una plantilla (los equipos ya montados la conservan como copia, sin vínculo).</summary>
    /// <param name="templateId">Plantilla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default);

    /// <summary>Aplica una plantilla a un rack: monta un equipo con sus puertos (valida U, límites y nombre).</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="templateId">Plantilla.</param>
    /// <param name="positionU">Unidad más baja.</param>
    /// <param name="deviceName">Nombre, o nulo para generarlo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El equipo montado.</returns>
    Task<CommandResult<RackDeviceDto>> ApplyTemplateToRackAsync(RackId rackId, DeviceTemplateId templateId, int positionU, string? deviceName = null, CancellationToken ct = default);
}

/// <summary>Proyectos.</summary>
public interface IProjectCommandService
{
    /// <summary>Crea (Id vacío; código autogenerado si viene vacío) o edita un proyecto con sus locales y racks.</summary>
    /// <param name="project">Proyecto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El proyecto guardado.</returns>
    Task<CommandResult<ProjectDto>> SaveProjectAsync(ProjectDto project, CancellationToken ct = default);

    /// <summary>Borra un proyecto (los locales y racks vinculados no se tocan).</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteProjectAsync(ProjectId projectId, CancellationToken ct = default);

    /// <summary>Vincula un local.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="siteId">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> LinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default);

    /// <summary>Desvincula un local.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="siteId">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> UnlinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default);

    /// <summary>Vincula un rack.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> LinkRackAsync(ProjectId projectId, RackId rackId, CancellationToken ct = default);

    /// <summary>Desvincula un rack.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> UnlinkRackAsync(ProjectId projectId, RackId rackId, CancellationToken ct = default);
}

/// <summary>Usuarios, roles y permisos.</summary>
public interface IUserCommandService
{
    /// <summary>Invita (da de alta) un usuario; sin permisos explícitos recibe los de su rol.</summary>
    /// <param name="user">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario creado.</returns>
    Task<CommandResult<UserDto>> InviteUserAsync(UserDto user, CancellationToken ct = default);

    /// <summary>Edita un usuario (rol, permisos, ámbito, activo).</summary>
    /// <param name="user">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario guardado.</returns>
    Task<CommandResult<UserDto>> UpdateUserAsync(UserDto user, CancellationToken ct = default);

    /// <summary>Desactiva un usuario (no puede quedarse la organización sin propietario activo).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeactivateUserAsync(UserId userId, CancellationToken ct = default);

    /// <summary>Borra un usuario (su actividad se conserva con el nombre copiado).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteUserAsync(UserId userId, CancellationToken ct = default);

    /// <summary>Cambia los permisos por defecto de un rol (y su nombre visible si se indica).</summary>
    /// <param name="role">Rol.</param>
    /// <param name="defaults">Permisos por defecto.</param>
    /// <param name="displayName">Nombre visible, o nulo para conservarlo.</param>
    /// <param name="applyToExistingUsers">Aplicar también a los usuarios actuales de ese rol.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El rol guardado.</returns>
    Task<CommandResult<RoleDto>> UpdateRoleAsync(UserRole role, Permission defaults, string? displayName = null, bool applyToExistingUsers = false, CancellationToken ct = default);
}

/// <summary>Configuración de la aplicación.</summary>
public interface ISettingsCommandService
{
    /// <summary>Guarda proveedor, estilo, atribución y vista inicial del mapa (sin Mapbox).</summary>
    /// <param name="settings">Ajustes.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Los ajustes guardados.</returns>
    Task<CommandResult<MapSettingsDto>> SaveMapSettingsAsync(MapSettingsDto settings, CancellationToken ct = default);

    /// <summary>Guarda el tema («Dark», «Light» o «System»).</summary>
    /// <param name="theme">Tema.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> SetThemeAsync(string theme, CancellationToken ct = default);
}

/// <summary>Clientes, suscripciones y pagos de la asistencia 24x7.</summary>
public interface IBillingCommandService
{
    /// <summary>Da de alta un cliente.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El cliente creado.</returns>
    Task<CommandResult<CustomerDto>> CreateCustomerAsync(CustomerDraft draft, CancellationToken ct = default);

    /// <summary>Edita un cliente.</summary>
    /// <param name="customerId">Cliente.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El cliente actualizado.</returns>
    Task<CommandResult<CustomerDto>> UpdateCustomerAsync(CustomerId customerId, CustomerDraft draft, CancellationToken ct = default);

    /// <summary>Edita solo los comentarios de trato especial y la ubicación del local.</summary>
    /// <param name="customerId">Cliente.</param>
    /// <param name="specialCareNotes">Comentarios.</param>
    /// <param name="siteLocation">Ubicación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El cliente actualizado.</returns>
    Task<CommandResult<CustomerDto>> UpdateCustomerNotesAsync(CustomerId customerId, string specialCareNotes, string siteLocation, CancellationToken ct = default);

    /// <summary>Borra un cliente con sus suscripciones y facturas.</summary>
    /// <param name="customerId">Cliente.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteCustomerAsync(CustomerId customerId, CancellationToken ct = default);

    /// <summary>Da de alta una suscripción.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La suscripción creada.</returns>
    Task<CommandResult<SubscriptionDto>> CreateSubscriptionAsync(SubscriptionDraft draft, CancellationToken ct = default);

    /// <summary>Edita una suscripción (plan, estado, renovación, 24x7).</summary>
    /// <param name="subscriptionId">Suscripción.</param>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La suscripción actualizada.</returns>
    Task<CommandResult<SubscriptionDto>> UpdateSubscriptionAsync(SubscriptionId subscriptionId, SubscriptionDraft draft, CancellationToken ct = default);

    /// <summary>Borra una suscripción (para cancelarla, usa <see cref="UpdateSubscriptionAsync"/> con <see cref="SubscriptionStatus.Cancelled"/>).</summary>
    /// <param name="subscriptionId">Suscripción.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteSubscriptionAsync(SubscriptionId subscriptionId, CancellationToken ct = default);

    /// <summary>Registra una factura/pago.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La factura creada.</returns>
    Task<CommandResult<InvoiceDto>> CreateInvoiceAsync(InvoiceDraft draft, CancellationToken ct = default);

    /// <summary>Cambia el estado de una factura («Pagada», «Pendiente», «Vencida»…).</summary>
    /// <param name="invoiceId">Factura.</param>
    /// <param name="status">Estado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La factura actualizada.</returns>
    Task<CommandResult<InvoiceDto>> UpdateInvoiceStatusAsync(InvoiceId invoiceId, string status, CancellationToken ct = default);

    /// <summary>Borra una factura.</summary>
    /// <param name="invoiceId">Factura.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteInvoiceAsync(InvoiceId invoiceId, CancellationToken ct = default);
}

/// <summary>Fachada con todos los comandos de los módulos (una sola instancia sirve todas las interfaces).</summary>
public interface IWorkspaceCommandService
    : ISiteCommandService, INetworkCommandService, ILibraryCommandService, IProjectCommandService,
      IUserCommandService, ISettingsCommandService, IBillingCommandService
{
}
