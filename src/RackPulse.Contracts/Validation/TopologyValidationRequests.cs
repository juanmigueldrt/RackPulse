namespace RackPulse.Contracts.Validation;

/// <summary>Tipo de conexión física a validar (espejo de <c>RackPulse.Data.Entities.ConnectionKind</c>).</summary>
public enum TopologyConnectionKind
{
    /// <summary>Latiguillo puerto ↔ puerto (equipo-panel o uplink equipo-equipo). Cara por defecto: la del puerto.</summary>
    PatchCable,

    /// <summary>Cableado estructurado: puerto trasero de patch panel → roseta. Cara por defecto del puerto: Back.</summary>
    StructuredCabling,

    /// <summary>Conexión de usuario: roseta → equipo final.</summary>
    UserDrop
}

/// <summary>Tipo de nodo extremo de una conexión.</summary>
public enum TopologyNodeKind
{
    /// <summary>Puerto de un equipo del rack.</summary>
    Port,

    /// <summary>Roseta de pared.</summary>
    Outlet,

    /// <summary>Equipo final.</summary>
    Endpoint
}

/// <summary>Referencia a un extremo de conexión.</summary>
/// <param name="Kind">Tipo de nodo.</param>
/// <param name="Id">Identificador GUID del nodo.</param>
public readonly record struct TopologyNodeRef(TopologyNodeKind Kind, Guid Id)
{
    /// <summary>Referencia a un puerto.</summary>
    /// <param name="id">Puerto.</param>
    /// <returns>La referencia.</returns>
    public static TopologyNodeRef Port(PortId id) => new(TopologyNodeKind.Port, id.Value);

    /// <summary>Referencia a una roseta.</summary>
    /// <param name="id">Roseta.</param>
    /// <returns>La referencia.</returns>
    public static TopologyNodeRef Outlet(OutletId id) => new(TopologyNodeKind.Outlet, id.Value);

    /// <summary>Referencia a un equipo final.</summary>
    /// <param name="id">Equipo final.</param>
    /// <returns>La referencia.</returns>
    public static TopologyNodeRef Endpoint(EndpointId id) => new(TopologyNodeKind.Endpoint, id.Value);
}

/// <summary>Solicitud de validación de una conexión nueva o editada.</summary>
/// <param name="Kind">Tipo de conexión.</param>
/// <param name="Source">Extremo origen.</param>
/// <param name="Target">Extremo destino.</param>
/// <param name="SourceFace">Cara explícita del origen si es puerto, o nulo para la cara por defecto.</param>
/// <param name="TargetFace">Cara explícita del destino si es puerto, o nulo para la cara por defecto.</param>
/// <param name="ExcludeConnectionId">Conexión que se está reemplazando (no cuenta como ocupación), o nulo.</param>
public sealed record ConnectionValidationRequest(
    TopologyConnectionKind Kind,
    TopologyNodeRef Source,
    TopologyNodeRef Target,
    RackFace? SourceFace = null,
    RackFace? TargetFace = null,
    Guid? ExcludeConnectionId = null);

/// <summary>Solicitud de validación de la colocación de un equipo en un rack.</summary>
/// <param name="RackId">Rack destino.</param>
/// <param name="StartU">Unidad más baja ocupada (U1 es la inferior).</param>
/// <param name="HeightU">Altura en U.</param>
/// <param name="DeviceName">Nombre del equipo.</param>
/// <param name="Ip">IP de gestión, o nulo.</param>
/// <param name="Mac">MAC, o nulo.</param>
/// <param name="ExcludeDeviceId">Equipo que se está editando o moviendo, o nulo si es nuevo.</param>
public sealed record DevicePlacementValidationRequest(
    RackId RackId,
    int StartU,
    int HeightU,
    string DeviceName,
    string? Ip = null,
    string? Mac = null,
    DeviceId? ExcludeDeviceId = null);

/// <summary>Solicitud de validación de un equipo final nuevo o editado.</summary>
/// <param name="EndpointId">Equipo final que se edita, o nulo si es nuevo.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Ip">IP, o nulo.</param>
/// <param name="Mac">MAC, o nulo.</param>
/// <param name="RequiresPoe">Indica si se alimenta por PoE.</param>
/// <param name="OutletId">Roseta a la que se conecta, o nulo para usar la actual (si la hay).</param>
public sealed record EndpointValidationRequest(
    EndpointId? EndpointId,
    string Name,
    string? Ip = null,
    string? Mac = null,
    bool RequiresPoe = false,
    OutletId? OutletId = null);

/// <summary>Validación topológica reutilizable por CRUD, importación JSON y pruebas.</summary>
public interface ITopologyValidationService
{
    /// <summary>Valida una conexión candidata contra la topología actual.</summary>
    /// <param name="request">Solicitud.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado de la validación.</returns>
    Task<TopologyValidationResult> ValidateConnectionAsync(ConnectionValidationRequest request, CancellationToken ct = default);

    /// <summary>Valida la colocación de un equipo en un rack.</summary>
    /// <param name="request">Solicitud.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado de la validación.</returns>
    Task<TopologyValidationResult> ValidateDevicePlacementAsync(DevicePlacementValidationRequest request, CancellationToken ct = default);

    /// <summary>Valida un equipo final (IP/MAC, roseta, PoE).</summary>
    /// <param name="request">Solicitud.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado de la validación.</returns>
    Task<TopologyValidationResult> ValidateEndpointAsync(EndpointValidationRequest request, CancellationToken ct = default);

    /// <summary>Valida toda la topología actual.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado de la validación.</returns>
    Task<TopologyValidationResult> ValidateSnapshotAsync(CancellationToken ct = default);
}
