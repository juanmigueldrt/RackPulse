using RackPulse.Contracts;

namespace RackPulse.App.Services;

/// <summary>
/// Parámetro de navegación a <see cref="PageKeys.RackDetail"/> con foco (ORC-201). <c>RackDetailPage</c> sigue
/// aceptando un <see cref="RackId"/> suelto, así que los botones existentes no cambian.
/// </summary>
/// <param name="RackId">Rack a abrir.</param>
/// <param name="HighlightPortId">Puerto frontal a centrar y resaltar, o nulo.</param>
/// <param name="OpenTooltip">Si es verdadero, abre el <c>PortTraceTooltip</c> del puerto al terminar de cargar.</param>
/// <param name="SelectDeviceId">Equipo a seleccionar (y centrar si no hay puerto), o nulo.</param>
public sealed record RackNavigationRequest(
    RackId RackId,
    PortId? HighlightPortId = null,
    bool OpenTooltip = false,
    DeviceId? SelectDeviceId = null)
{
    /// <summary>Crea la petición a partir de los GUID de un resultado de búsqueda.</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="portId">Puerto, o nulo.</param>
    /// <param name="deviceId">Equipo, o nulo.</param>
    /// <param name="openTooltip">Abrir el tooltip del puerto.</param>
    /// <returns>La petición.</returns>
    public static RackNavigationRequest FromIds(Guid rackId, Guid? portId, Guid? deviceId, bool openTooltip) => new(
        new RackId(rackId),
        portId is Guid p ? new PortId(p) : null,
        openTooltip && portId is not null,
        deviceId is Guid d ? new DeviceId(d) : null);
}

/// <summary>
/// Parámetro de navegación a una página de lista (Rosetas, Equipos finales) que prefiltra por texto: lo usa
/// <c>Ctrl+K</c> cuando el elemento elegido no llega a ningún rack.
/// </summary>
/// <param name="Query">Texto con el que se rellena la búsqueda de la página.</param>
public sealed record ListFilterRequest(string Query);
