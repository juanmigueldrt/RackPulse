namespace RackPulse.Contracts.Search;

/// <summary>
/// Tipo de resultado de la búsqueda global <c>Ctrl+K</c> (ORC-201). El orden numérico es el orden en que
/// se muestran los grupos en el desplegable.
/// </summary>
public enum GlobalSearchCategory
{
    /// <summary>Racks.</summary>
    Rack = 0,

    /// <summary>Equipos montados en rack (switch, router, patch panel…).</summary>
    Device = 1,

    /// <summary>Puertos de equipos de rack.</summary>
    Port = 2,

    /// <summary>Rosetas de pared.</summary>
    Outlet = 3,

    /// <summary>Equipos finales (PC, AP, cámara, impresora…).</summary>
    Endpoint = 4,

    /// <summary>Locales (ORC-236: por nombre, ciudad o categoría «restaurante», «oficina»…).</summary>
    Site = 5,

    /// <summary>Salas / zonas (ORC-236: por nombre o categoría «cocina», «barra»…).</summary>
    Room = 6,

    /// <summary>Redes LAN/VLAN (ORC-259: por nombre, VLAN ID, subred o etiqueta).</summary>
    Network = 7,
}

/// <summary>Etiquetas visibles de <see cref="GlobalSearchCategory"/>.</summary>
public static class GlobalSearchCategoryLabels
{
    /// <summary>Etiqueta amigable en español del grupo.</summary>
    /// <param name="category">Categoría.</param>
    /// <returns>«Racks», «Equipos», «Puertos», «Rosetas» o «Equipos finales».</returns>
    public static string For(GlobalSearchCategory category) => category switch
    {
        GlobalSearchCategory.Rack => "Racks",
        GlobalSearchCategory.Device => "Equipos",
        GlobalSearchCategory.Port => "Puertos",
        GlobalSearchCategory.Outlet => "Rosetas",
        GlobalSearchCategory.Endpoint => "Equipos finales",
        GlobalSearchCategory.Site => "Locales",
        GlobalSearchCategory.Room => "Salas",
        GlobalSearchCategory.Network => "Redes",
        _ => category.ToString(),
    };
}

/// <summary>Un resultado de la búsqueda global.</summary>
/// <param name="Category">Tipo de resultado.</param>
/// <param name="CategoryLabel">Etiqueta del tipo («Rosetas»…).</param>
/// <param name="EntityId">GUID de la entidad encontrada.</param>
/// <param name="Title">Texto principal (nombre, código de roseta, «SW-CORE-01 · Puerto 12»…).</param>
/// <param name="Subtitle">Texto secundario (ubicación, modelo, rack de destino…).</param>
/// <param name="Badge">Distintivo corto opcional (IP, MAC, VLAN, código de roseta, nombre de rack…).</param>
/// <param name="TargetRackId">Rack al que saltar, o nulo si el elemento no llega a ningún rack.</param>
/// <param name="TargetDeviceId">Equipo de rack a seleccionar, o nulo.</param>
/// <param name="TargetPortId">
/// Puerto frontal a resaltar con su tooltip abierto, o nulo. Para rosetas y equipos finales se resuelve con el grafo
/// de trazabilidad (puerto de switch/router activo o, si falta latiguillo, puerto del patch panel).
/// </param>
/// <param name="MatchScore">Relevancia (mayor es mejor): coincidencia exacta de código/IP/MAC &gt; prefijo &gt; parcial.</param>
/// <param name="TargetSiteId">Local al que saltar (ORC-236: resultados de locales), o nulo.</param>
/// <param name="TargetFloorId">Planta cuyo plano abrir (ORC-236: resultados de salas), o nula.</param>
public sealed record GlobalSearchResultDto(
    GlobalSearchCategory Category,
    string CategoryLabel,
    Guid EntityId,
    string Title,
    string Subtitle,
    string? Badge,
    Guid? TargetRackId,
    Guid? TargetDeviceId,
    Guid? TargetPortId,
    int MatchScore,
    Guid? TargetSiteId = null,
    Guid? TargetFloorId = null);

/// <summary>Grupo de resultados de un mismo tipo, ya ordenado por relevancia.</summary>
/// <param name="Category">Tipo de los resultados.</param>
/// <param name="Header">Encabezado visible del grupo.</param>
/// <param name="Items">Resultados (como máximo el límite por categoría pedido).</param>
public sealed record GlobalSearchGroupDto(
    GlobalSearchCategory Category,
    string Header,
    IReadOnlyList<GlobalSearchResultDto> Items);

/// <summary>Búsqueda rápida global de infraestructura (<c>Ctrl+K</c>, ORC-201).</summary>
public interface IGlobalSearchService
{
    /// <summary>
    /// Busca racks, equipos, puertos, rosetas y equipos finales. Sin distinguir mayúsculas; varias palabras
    /// deben aparecer todas. Devuelve solo los grupos con resultados, en el orden de <see cref="GlobalSearchCategory"/>.
    /// </summary>
    /// <param name="query">Texto buscado.</param>
    /// <param name="maxPerCategory">Máximo de resultados por grupo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Grupos de resultados (vacío si la consulta está vacía).</returns>
    Task<IReadOnlyList<GlobalSearchGroupDto>> SearchAsync(string query, int maxPerCategory = 6, CancellationToken ct = default);
}
