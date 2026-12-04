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
/// <param name="OrganizationId">Organización propietaria (P3 · ORC-229), o nula si la consulta no la informa.</param>
/// <param name="ResponsiblePerson">Persona responsable propia (P3 · ORC-228; el sitio no hereda), o nulo.</param>
/// <param name="Category">Categoría del local (ORC-236; clave de <c>Catalogs.SiteCategoryCatalog</c>), o nula = sin categoría.</param>
/// <param name="HasLocation">ORC-251: <c>false</c> = local sin pin en el mapa (<c>Location</c> conserva la ultima posicion).</param>
/// <param name="Tags">Etiquetas del local (ORC-259), o nulo si la consulta no las informa.</param>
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
    string? Notes = null,
    OrganizationId? OrganizationId = null,
    string? ResponsiblePerson = null,
    string? Category = null,
    bool HasLocation = true,
    IReadOnlyList<Tags.TagRefDto>? Tags = null);

/// <summary>Planta de un local, con las dimensiones de su plano.</summary>
/// <param name="Id">Identificador de la planta.</param>
/// <param name="SiteId">Local al que pertenece.</param>
/// <param name="Name">Nombre de la planta (por ejemplo «P0 · Planta baja»).</param>
/// <param name="Level">Nivel de la planta (0 = planta baja).</param>
/// <param name="PlanWidthPx">Ancho del plano en píxeles.</param>
/// <param name="PlanHeightPx">Alto del plano en píxeles.</param>
/// <param name="PxPerMeter">Escala del plano en píxeles por metro.</param>
/// <param name="PlanImage">Plano de fondo subido (imagen renderizada), o nulo si la planta no tiene (P1 · ORC-208).</param>
/// <param name="ResponsiblePerson">Persona responsable de la planta (P3 · ORC-228; raíz de la herencia), o nulo.</param>
/// <param name="Code">ID corto de la planta, o nulo (ORC-252).</param>
/// <param name="Notes">Notas de la planta, o nulo (ORC-252).</param>
/// <param name="PlanOpacity">Opacidad del plano (0..1), o nulo = por defecto (ORC-252).</param>
/// <param name="PlanContrast">Contraste del plano (0..2), o nulo = 1 (ORC-252).</param>
public sealed record FloorDto(
    FloorId Id,
    SiteId SiteId,
    string Name,
    int Level,
    double PlanWidthPx,
    double PlanHeightPx,
    double PxPerMeter,
    FloorPlanImageDto? PlanImage = null,
    string? ResponsiblePerson = null,
    string? Code = null,
    string? Notes = null,
    double? PlanOpacity = null,
    double? PlanContrast = null);

/// <summary>Plano de fondo de una planta (imagen local ya renderizada; un PDF subido se guarda rasterizado).</summary>
/// <param name="ImagePath">Ruta local de la imagen renderizada (normalmente bajo la carpeta de datos de la app).</param>
/// <param name="SourceFileName">Nombre del archivo original subido, o nulo.</param>
/// <param name="MediaType">Tipo MIME del original («image/png», «image/jpeg», «application/pdf»…), o nulo.</param>
/// <param name="WidthPx">Ancho de la imagen renderizada (px), o nulo si se desconoce.</param>
/// <param name="HeightPx">Alto de la imagen renderizada (px), o nulo si se desconoce.</param>
public sealed record FloorPlanImageDto(
    string ImagePath,
    string? SourceFileName = null,
    string? MediaType = null,
    double? WidthPx = null,
    double? HeightPx = null);

/// <summary>Rectángulo alineado con los ejes en coordenadas de plano (px).</summary>
/// <param name="X">Borde izquierdo.</param>
/// <param name="Y">Borde superior.</param>
/// <param name="Width">Ancho.</param>
/// <param name="Height">Alto.</param>
public readonly record struct PlanRect(double X, double Y, double Width, double Height)
{
    /// <summary>Borde derecho.</summary>
    public double Right => X + Width;

    /// <summary>Borde inferior.</summary>
    public double Bottom => Y + Height;

    /// <summary>Indica si el ancho o el alto no son positivos.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>Forma de una habitación.</summary>
public enum RoomShapeKind
{
    /// <summary>Rectángulo alineado con los ejes (4 vértices).</summary>
    Rectangle,

    /// <summary>Polígono libre (L, U, irregular…).</summary>
    Polygon
}

/// <summary>Habitación de una planta, con su contorno ortogonal.</summary>
/// <param name="Id">Identificador de la habitación.</param>
/// <param name="FloorId">Planta a la que pertenece.</param>
/// <param name="Name">Nombre de la habitación.</param>
/// <param name="Category">Categoría (por ejemplo «Técnica», «Oficina», «Almacén»).</param>
/// <param name="Outline">Vértices del contorno en orden, sin repetir el primero (es el polígono: columna <c>OutlineJson</c>).</param>
/// <param name="ShapeKind">Forma (rectángulo o polígono).</param>
/// <param name="IsDefault">
/// Sala <c>DEFAULT</c> de la planta: sala lógica sin contorno que recoge los racks y rosetas que no caen en ninguna otra
/// habitación. Hay como mucho una por planta y no se pinta en el plano.
/// </param>
/// <param name="ResponsiblePerson">Persona responsable propia (P3 · ORC-228), o nulo si hereda de la planta.</param>
/// <param name="EffectiveResponsiblePerson">Responsable efectivo (propio o heredado de la planta), o nulo.</param>
/// <param name="Code">Código corto de la sala (vacío = sin código; ORC-268, preparación de ORC-267).</param>
/// <param name="Notes">Notas de la sala (vacío = sin notas).</param>
public sealed record RoomDto(
    RoomId Id,
    FloorId FloorId,
    string Name,
    string Category,
    IReadOnlyList<PlanPoint> Outline,
    RoomShapeKind ShapeKind = RoomShapeKind.Polygon,
    bool IsDefault = false,
    string? ResponsiblePerson = null,
    string? EffectiveResponsiblePerson = null,
    string Code = "",
    string Notes = "")
{
    /// <summary>Indica si el responsable efectivo viene heredado de la planta (P3 · ORC-228).</summary>
    public bool IsResponsibleInherited => string.IsNullOrWhiteSpace(ResponsiblePerson) && !string.IsNullOrWhiteSpace(EffectiveResponsiblePerson);

    /// <summary>Caja envolvente del contorno (vacía si no tiene vértices, como la sala <c>DEFAULT</c>).</summary>
    public PlanRect Bounds
    {
        get
        {
            if (Outline is null || Outline.Count == 0) return default;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in Outline)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return new PlanRect(minX, minY, maxX - minX, maxY - minY);
        }
    }

    /// <summary>X de la caja envolvente (px).</summary>
    public double X => Bounds.X;

    /// <summary>Y de la caja envolvente (px).</summary>
    public double Y => Bounds.Y;

    /// <summary>Ancho de la caja envolvente (px).</summary>
    public double Width => Bounds.Width;

    /// <summary>Alto de la caja envolvente (px).</summary>
    public double Height => Bounds.Height;
}
