namespace RackPulse.Contracts.Catalogs;

// ORC-268 — Catálogo de mobiliario y elementos arquitectónicos colocables en el plano.

/// <summary>Categoría de la paleta de mobiliario.</summary>
public enum FurnitureCategory
{
    /// <summary>Arquitectura y accesos.</summary>
    Architecture,

    /// <summary>Hostelería (bares y restaurantes).</summary>
    Hospitality,

    /// <summary>Oficina y espacios comunes.</summary>
    Office,
}

/// <summary>Tipo de elemento de mobiliario (se persiste por nombre en <c>FloorFurniture.Kind</c>).</summary>
public enum FurnitureKind
{
    /// <summary>Puerta abatible simple.</summary>
    DoorSingle,
    /// <summary>Puerta doble.</summary>
    DoorDouble,
    /// <summary>Puerta corredera.</summary>
    DoorSliding,
    /// <summary>Ventana o cristalera.</summary>
    Window,
    /// <summary>Pilar o columna.</summary>
    Column,
    /// <summary>Escalera.</summary>
    Stairs,
    /// <summary>Tabique o pared divisoria.</summary>
    PartitionWall,
    /// <summary>Barra de bar recta.</summary>
    BarStraight,
    /// <summary>Barra en L o esquina.</summary>
    BarCorner,
    /// <summary>Mesa rectangular de 2 plazas.</summary>
    TableRect2,
    /// <summary>Mesa rectangular de 4 plazas.</summary>
    TableRect4,
    /// <summary>Mesa rectangular de 6 plazas.</summary>
    TableRect6,
    /// <summary>Mesa redonda.</summary>
    TableRound,
    /// <summary>Mesa alta.</summary>
    TableHigh,
    /// <summary>Silla.</summary>
    Chair,
    /// <summary>Taburete.</summary>
    Stool,
    /// <summary>Mostrador, recepción o caja TPV.</summary>
    Counter,
    /// <summary>Encimera o cocina.</summary>
    KitchenCounter,
    /// <summary>Terraza o sombrilla.</summary>
    TerraceUmbrella,
    /// <summary>Escritorio o puesto de trabajo.</summary>
    Desk,
    /// <summary>Mesa de reuniones.</summary>
    MeetingTable,
    /// <summary>Silla de oficina.</summary>
    OfficeChair,
    /// <summary>Sofá o sillón.</summary>
    Sofa,
    /// <summary>Armario o estantería.</summary>
    Cabinet,
    /// <summary>Planta decorativa.</summary>
    Plant,
    /// <summary>Aseo (WC y lavabo).</summary>
    Restroom,
}

/// <summary>Descripción de un tipo de mobiliario.</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="Category">Categoría de la paleta.</param>
/// <param name="Key">Clave estable de paleta (<c>furn-door-single</c>).</param>
/// <param name="ResourceKey">Clave del <c>.resw</c> con el nombre (<c>Furniture_Kind_DoorSingle</c>).</param>
/// <param name="WidthM">Ancho por defecto (m).</param>
/// <param name="DepthM">Fondo por defecto (m).</param>
/// <param name="IsCircular">Forma circular: ancho y fondo van enlazados.</param>
/// <param name="Keywords">Palabras clave de búsqueda (es/en, sin acentos).</param>
/// <param name="LabelEs">Nombre en español (informes PDF; la interfaz usa <paramref name="ResourceKey"/>).</param>
/// <param name="LabelEn">Nombre en inglés.</param>
public sealed record FurnitureInfo(
    FurnitureKind Kind,
    FurnitureCategory Category,
    string Key,
    string ResourceKey,
    double WidthM,
    double DepthM,
    bool IsCircular,
    string Keywords,
    string LabelEs = "",
    string LabelEn = "");

/// <summary>Catálogo de 26 elementos de mobiliario (puro, sin XAML).</summary>
public static class FurnitureCatalog
{
    /// <summary>Escala base (px/m) cuando la planta no tiene una válida.</summary>
    public const double FallbackPxPerMeter = 50;

    private static readonly Dictionary<FurnitureKind, (string Es, string En)> Labels = new()
    {
        [FurnitureKind.DoorSingle] = ("Puerta abatible", "Single door"),
        [FurnitureKind.DoorDouble] = ("Puerta doble", "Double door"),
        [FurnitureKind.DoorSliding] = ("Puerta corredera", "Sliding door"),
        [FurnitureKind.Window] = ("Ventana", "Window"),
        [FurnitureKind.Column] = ("Pilar", "Column"),
        [FurnitureKind.Stairs] = ("Escalera", "Stairs"),
        [FurnitureKind.PartitionWall] = ("Tabique", "Partition wall"),
        [FurnitureKind.BarStraight] = ("Barra recta", "Straight bar"),
        [FurnitureKind.BarCorner] = ("Barra en L", "Corner bar"),
        [FurnitureKind.TableRect2] = ("Mesa 2 plazas", "Table for 2"),
        [FurnitureKind.TableRect4] = ("Mesa 4 plazas", "Table for 4"),
        [FurnitureKind.TableRect6] = ("Mesa 6 plazas", "Table for 6"),
        [FurnitureKind.TableRound] = ("Mesa redonda", "Round table"),
        [FurnitureKind.TableHigh] = ("Mesa alta", "High table"),
        [FurnitureKind.Chair] = ("Silla", "Chair"),
        [FurnitureKind.Stool] = ("Taburete", "Stool"),
        [FurnitureKind.Counter] = ("Mostrador", "Counter"),
        [FurnitureKind.KitchenCounter] = ("Encimera", "Kitchen counter"),
        [FurnitureKind.TerraceUmbrella] = ("Terraza / sombrilla", "Terrace / umbrella"),
        [FurnitureKind.Desk] = ("Escritorio", "Desk"),
        [FurnitureKind.MeetingTable] = ("Mesa de reuniones", "Meeting table"),
        [FurnitureKind.OfficeChair] = ("Silla de oficina", "Office chair"),
        [FurnitureKind.Sofa] = ("Sofá", "Sofa"),
        [FurnitureKind.Cabinet] = ("Armario", "Cabinet"),
        [FurnitureKind.Plant] = ("Planta", "Plant"),
        [FurnitureKind.Restroom] = ("Aseo", "Restroom"),
    };

    /// <summary>Todos los tipos, en el orden de la paleta.</summary>
    public static IReadOnlyList<FurnitureInfo> All { get; } = new[]
    {
        A(FurnitureKind.DoorSingle, "door-single", 0.9, 0.9, "puerta abatible simple door swing single acceso"),
        A(FurnitureKind.DoorDouble, "door-double", 1.6, 0.8, "puerta doble hojas double door acceso"),
        A(FurnitureKind.DoorSliding, "door-sliding", 1.2, 0.15, "puerta corredera sliding door acceso"),
        A(FurnitureKind.Window, "window", 1.2, 0.15, "ventana cristalera window glass"),
        A(FurnitureKind.Column, "column", 0.4, 0.4, "pilar columna column pillar"),
        A(FurnitureKind.Stairs, "stairs", 1.0, 3.0, "escalera stairs peldaños steps"),
        A(FurnitureKind.PartitionWall, "partition-wall", 2.0, 0.1, "tabique pared divisoria partition wall"),
        H(FurnitureKind.BarStraight, "bar-straight", 3.0, 0.6, false, "barra bar recta straight"),
        H(FurnitureKind.BarCorner, "bar-corner", 2.4, 2.4, false, "barra bar esquina l corner"),
        H(FurnitureKind.TableRect2, "table-rect-2", 0.7, 0.7, false, "mesa 2 plazas rectangular table"),
        H(FurnitureKind.TableRect4, "table-rect-4", 1.2, 0.8, false, "mesa 4 plazas rectangular table"),
        H(FurnitureKind.TableRect6, "table-rect-6", 1.8, 0.9, false, "mesa 6 plazas rectangular table"),
        H(FurnitureKind.TableRound, "table-round", 0.9, 0.9, true, "mesa redonda round table"),
        H(FurnitureKind.TableHigh, "table-high", 0.6, 0.6, true, "mesa alta high table"),
        H(FurnitureKind.Chair, "chair", 0.45, 0.45, false, "silla chair"),
        H(FurnitureKind.Stool, "stool", 0.4, 0.4, true, "taburete stool"),
        H(FurnitureKind.Counter, "counter", 1.8, 0.6, false, "mostrador recepcion caja tpv counter reception"),
        H(FurnitureKind.KitchenCounter, "kitchen-counter", 2.4, 0.65, false, "encimera cocina kitchen counter"),
        H(FurnitureKind.TerraceUmbrella, "terrace-umbrella", 2.5, 2.5, true, "terraza sombrilla terrace umbrella parasol"),
        O(FurnitureKind.Desk, "desk", 1.4, 0.7, false, "escritorio puesto trabajo desk workstation"),
        O(FurnitureKind.MeetingTable, "meeting-table", 2.4, 1.1, false, "mesa reuniones meeting table"),
        O(FurnitureKind.OfficeChair, "office-chair", 0.55, 0.55, false, "silla oficina office chair"),
        O(FurnitureKind.Sofa, "sofa", 1.8, 0.85, false, "sofa sillon couch"),
        O(FurnitureKind.Cabinet, "cabinet", 1.0, 0.45, false, "armario estanteria cabinet shelf"),
        O(FurnitureKind.Plant, "plant", 0.5, 0.5, true, "planta decorativa plant"),
        O(FurnitureKind.Restroom, "restroom", 1.2, 1.5, false, "aseo wc lavabo bano restroom toilet"),
    };

    private static readonly Dictionary<FurnitureKind, FurnitureInfo> ByKind = All.ToDictionary(i => i.Kind);

    /// <summary>Información de un tipo.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Descripción.</returns>
    public static FurnitureInfo Get(FurnitureKind kind) => ByKind[kind];

    /// <summary>Tipos de una categoría, en el orden de la paleta.</summary>
    /// <param name="category">Categoría.</param>
    /// <returns>Tipos.</returns>
    public static IReadOnlyList<FurnitureInfo> InCategory(FurnitureCategory category) => All.Where(i => i.Category == category).ToArray();

    /// <summary>Tamaño por defecto en px de plano (ancho, fondo).</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="pxPerMeter">Escala de la planta (≤ 0 → <see cref="FallbackPxPerMeter"/>).</param>
    /// <returns>Ancho y fondo en px.</returns>
    public static (double WidthPx, double DepthPx) DefaultSizePx(FurnitureKind kind, double pxPerMeter)
    {
        var scale = pxPerMeter > 0 && double.IsFinite(pxPerMeter) ? pxPerMeter : FallbackPxPerMeter;
        var info = Get(kind);
        return (info.WidthM * scale, info.DepthM * scale);
    }

    /// <summary>Indica si el texto de búsqueda coincide con el tipo (nombre ya localizado opcional).</summary>
    /// <param name="info">Tipo.</param>
    /// <param name="query">Texto (vacío = coincide).</param>
    /// <param name="localizedName">Nombre localizado.</param>
    /// <returns>Verdadero si coincide.</returns>
    public static bool Matches(FurnitureInfo info, string? query, string? localizedName = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        return info.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)
            || info.Key.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (localizedName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static FurnitureInfo A(FurnitureKind k, string key, double w, double d, string kw)
        => new(k, FurnitureCategory.Architecture, "furn-" + key, "Furniture_Kind_" + k, w, d, false, kw, Labels[k].Es, Labels[k].En);

    private static FurnitureInfo H(FurnitureKind k, string key, double w, double d, bool circ, string kw)
        => new(k, FurnitureCategory.Hospitality, "furn-" + key, "Furniture_Kind_" + k, w, d, circ, kw, Labels[k].Es, Labels[k].En);

    private static FurnitureInfo O(FurnitureKind k, string key, double w, double d, bool circ, string kw)
        => new(k, FurnitureCategory.Office, "furn-" + key, "Furniture_Kind_" + k, w, d, circ, kw, Labels[k].Es, Labels[k].En);
}
