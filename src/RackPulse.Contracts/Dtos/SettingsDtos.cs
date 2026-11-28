namespace RackPulse.Contracts.Dtos;

/// <summary>Configuración del mapa libre (MapLibre / OpenStreetMap).</summary>
/// <param name="Provider">Proveedor.</param>
/// <param name="StyleUrl">URL del estilo MapLibre.</param>
/// <param name="TileUrlTemplate">Plantilla de URL de teselas raster.</param>
/// <param name="Attribution">Atribución visible.</param>
/// <param name="DefaultCenter">Centro por defecto.</param>
/// <param name="DefaultZoom">Zoom por defecto.</param>
public sealed record MapSettingsDto(
    MapProvider Provider,
    string StyleUrl,
    string TileUrlTemplate,
    string Attribution,
    GeoPoint DefaultCenter,
    double DefaultZoom);

/// <summary>Resumen de una exportación o importación.</summary>
/// <param name="Sites">Locales.</param>
/// <param name="Racks">Racks.</param>
/// <param name="Ports">Puertos.</param>
/// <param name="CableRuns">Tendidos de cable.</param>
/// <param name="Timestamp">Momento de la operación.</param>
public sealed record ExportSummaryDto(
    int Sites,
    int Racks,
    int Ports,
    int CableRuns,
    DateTimeOffset Timestamp);
