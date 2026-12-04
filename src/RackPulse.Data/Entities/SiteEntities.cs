using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;

namespace RackPulse.Data.Entities;

/// <summary>Local (sede física) con su ubicación OSM.</summary>
public class SiteEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="SiteId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Nombre.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Dirección postal.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Ciudad.</summary>
    public string City { get; set; } = string.Empty;

    /// <summary>Estado operativo legible.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Latitud WGS84.</summary>
    public double Latitude { get; set; }

    /// <summary>Longitud WGS84.</summary>
    public double Longitude { get; set; }

    /// <summary>
    /// ORC-251: <c>false</c> = el local no tiene pin en el mapa (Latitude/Longitude se conservan para restaurarlo con «Ajustar pin»).
    /// </summary>
    public bool HasLocation { get; set; } = true;

    /// <summary>Notas, o nulo.</summary>
    public string? Notes { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }

    /// <summary>
    /// Organización propietaria (P3 · ORC-229). Por defecto «Acme Industrial S.L.» para que cualquier alta que no la
    /// indique (semilla, importación JSON, comandos previos) quede siempre con una FK válida.
    /// </summary>
    public Guid OrganizationId { get; set; } = OrganizationDefaults.DefaultOrganizationGuid;

    /// <summary>Persona responsable propia, o nulo (P3 · ORC-228; ver <c>ResponsiblePersonResolver</c>).</summary>
    public string? ResponsiblePerson { get; set; }

    /// <summary>
    /// Categoría del local (ORC-236; clave de <c>SiteCategoryCatalog</c>: «Restaurant», «Office»…), o nula = sin categoría.
    /// Columna <c>Sites.Category</c> TEXT NULL (máx. 32), migración <c>UxSiteCategory</c>.
    /// </summary>
    public string? Category { get; set; }

    /// <summary>Organización.</summary>
    public OrganizationEntity? Organization { get; set; }

    /// <summary>Plantas.</summary>
    public List<FloorEntity> Floors { get; set; } = new();
}

/// <summary>Planta de un local con las dimensiones de su plano.</summary>
public class FloorEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="FloorId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Local.</summary>
    public Guid SiteId { get; set; }

    /// <summary>Nombre («P0 · Planta baja»).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Nivel (0 = planta baja), único por local.</summary>
    public int Level { get; set; }

    /// <summary>Ancho del plano (px).</summary>
    public double PlanWidthPx { get; set; }

    /// <summary>Alto del plano (px).</summary>
    public double PlanHeightPx { get; set; }

    /// <summary>Escala (px/m).</summary>
    public double PxPerMeter { get; set; }

    /// <summary>Ruta local de la imagen de plano subida (ya renderizada), o nulo (P1 · ORC-208).</summary>
    public string? FloorPlanImagePath { get; set; }

    /// <summary>Nombre del archivo original subido, o nulo.</summary>
    public string? FloorPlanSourceFileName { get; set; }

    /// <summary>Tipo MIME del original («image/png», «application/pdf»…), o nulo.</summary>
    public string? FloorPlanMediaType { get; set; }

    /// <summary>Ancho de la imagen renderizada (px), o nulo.</summary>
    public double? FloorPlanWidthPx { get; set; }

    /// <summary>Alto de la imagen renderizada (px), o nulo.</summary>
    public double? FloorPlanHeightPx { get; set; }

    /// <summary>Persona responsable de la planta (raíz de la herencia), o nulo (P3 · ORC-228; ver <c>ResponsiblePersonResolver</c>).</summary>
    public string? ResponsiblePerson { get; set; }

    /// <summary>Código/ID corto de la planta (único por local), o nulo (ORC-252).</summary>
    public string? Code { get; set; }

    /// <summary>Notas de la planta, o nulo (ORC-252).</summary>
    public string? Notes { get; set; }

    /// <summary>Opacidad del plano de fondo (0..1), o nulo = 0,65 (ORC-252).</summary>
    public double? PlanOpacity { get; set; }

    /// <summary>Contraste del plano de fondo (0..2), o nulo = 1,0 (ORC-252).</summary>
    public double? PlanContrast { get; set; }

    /// <summary>Local.</summary>
    public SiteEntity? Site { get; set; }

    /// <summary>Habitaciones.</summary>
    public List<RoomEntity> Rooms { get; set; } = new();
}

/// <summary>Habitación de una planta con contorno ortogonal (vértices serializados en JSON).</summary>
public class RoomEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="RoomId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Planta.</summary>
    public Guid FloorId { get; set; }

    /// <summary>Nombre.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Categoría («Técnica», «Oficina»…).</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Vértices del contorno en orden, sin repetir el primero (vacío en la sala DEFAULT).</summary>
    public List<PlanVertex> Outline { get; set; } = new();

    /// <summary>Forma del contorno (P1 · ORC-212).</summary>
    public RoomShapeKind ShapeKind { get; set; } = RoomShapeKind.Rectangle;

    /// <summary>Sala lógica DEFAULT de la planta (sin contorno; recoge lo que no cae en otra habitación).</summary>
    public bool IsDefault { get; set; }

    /// <summary>Orden de presentación dentro de la planta.</summary>
    public int SortOrder { get; set; }

    /// <summary>Persona responsable propia, o nulo para heredar la de la planta (P3 · ORC-228; ver <c>ResponsiblePersonResolver</c>).</summary>
    public string? ResponsiblePerson { get; set; }

    /// <summary>Código corto de la sala (vacío = sin código; ORC-268).</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Notas de la sala (vacío = sin notas; ORC-268).</summary>
    public string Notes { get; set; } = string.Empty;

    /// <summary>Planta.</summary>
    public FloorEntity? Floor { get; set; }
}

/// <summary>Tendido de cable UTP ortogonal en L dibujado en un plano (waypoints en JSON).</summary>
public class CableRunEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="CableRunId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Planta.</summary>
    public Guid FloorId { get; set; }

    /// <summary>Puerto de origen en el rack, o nulo.</summary>
    public Guid? FromPortId { get; set; }

    /// <summary>Roseta de destino, o nulo.</summary>
    public Guid? ToOutletId { get; set; }

    /// <summary>Vértices (waypoints), incluidos los extremos.</summary>
    public List<PlanVertex> Vertices { get; set; } = new();

    /// <summary>Orden del primer tramo de la L.</summary>
    public CableBendOrder FirstBend { get; set; }

    /// <summary>Etiqueta.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Categoría del cable.</summary>
    public string Category { get; set; } = "Cat6A";

    /// <summary>Token de color (por VLAN), o nulo.</summary>
    public string? ColorTokenKey { get; set; }

    /// <summary>Orden de presentación dentro de la planta.</summary>
    public int SortOrder { get; set; }

    /// <summary>Planta.</summary>
    public FloorEntity? Floor { get; set; }

    /// <summary>Puerto de origen.</summary>
    public PortEntity? FromPort { get; set; }

    /// <summary>Roseta de destino.</summary>
    public OutletEntity? ToOutlet { get; set; }
}

/// <summary>Vértice de plano serializado en las columnas JSON.</summary>
/// <param name="X">Coordenada X (px).</param>
/// <param name="Y">Coordenada Y (px).</param>
public sealed record PlanVertex(double X, double Y);
