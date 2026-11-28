namespace RackPulse.Contracts.Dtos;

/// <summary>Coordenada geográfica WGS84.</summary>
/// <param name="Lat">Latitud en grados.</param>
/// <param name="Lon">Longitud en grados.</param>
public readonly record struct GeoPoint(
    double Lat,
    double Lon);

/// <summary>Punto en el plano de planta, en píxeles del plano.</summary>
/// <param name="X">Coordenada horizontal en píxeles (crece hacia la derecha).</param>
/// <param name="Y">Coordenada vertical en píxeles (crece hacia abajo).</param>
public readonly record struct PlanPoint(
    double X,
    double Y);

/// <summary>Local (sede física) de la organización.</summary>
/// <param name="Id">Identificador del local.</param>
/// <param name="Name">Nombre del local.</param>
/// <param name="Address">Dirección postal.</param>
/// <param name="City">Ciudad.</param>
/// <param name="Status">Estado operativo legible (por ejemplo «Operativo»).</param>
/// <param name="Location">Ubicación geográfica para el mapa.</param>
/// <param name="FloorCount">Número de plantas.</param>
/// <param name="RackCount">Número de racks colocados en sus plantas.</param>
/// <param name="OutletCount">Número de rosetas colocadas en sus plantas.</param>
/// <param name="Notes">Notas libres del local, o nulo.</param>
public sealed record SiteDto(
    SiteId Id,
    string Name,
    string Address,
    string City,
    string Status,
    GeoPoint Location,
    int FloorCount,
    int RackCount,
    int OutletCount,
    string? Notes = null);

/// <summary>Planta de un local, con las dimensiones de su plano.</summary>
/// <param name="Id">Identificador de la planta.</param>
/// <param name="SiteId">Local al que pertenece.</param>
/// <param name="Name">Nombre de la planta (por ejemplo «P0 · Planta baja»).</param>
/// <param name="Level">Nivel de la planta (0 = planta baja).</param>
/// <param name="PlanWidthPx">Ancho del plano en píxeles.</param>
/// <param name="PlanHeightPx">Alto del plano en píxeles.</param>
/// <param name="PxPerMeter">Escala del plano en píxeles por metro.</param>
public sealed record FloorDto(
    FloorId Id,
    SiteId SiteId,
    string Name,
    int Level,
    double PlanWidthPx,
    double PlanHeightPx,
    double PxPerMeter);

/// <summary>Habitación de una planta, con su contorno ortogonal.</summary>
/// <param name="Id">Identificador de la habitación.</param>
/// <param name="FloorId">Planta a la que pertenece.</param>
/// <param name="Name">Nombre de la habitación.</param>
/// <param name="Category">Categoría (por ejemplo «Técnica», «Oficina», «Almacén»).</param>
/// <param name="Outline">Vértices del contorno en orden, sin repetir el primero.</param>
public sealed record RoomDto(
    RoomId Id,
    FloorId FloorId,
    string Name,
    string Category,
    IReadOnlyList<PlanPoint> Outline);
