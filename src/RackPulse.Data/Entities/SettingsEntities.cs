using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Configuración de la aplicación (fila única, <see cref="Id"/> = 1).</summary>
public class AppSettingsEntity
{
    /// <summary>Identificador fijo de la fila única.</summary>
    public const int SingletonId = 1;

    /// <summary>Identificador (siempre 1).</summary>
    public int Id { get; set; } = SingletonId;

    /// <summary>Tema de la UI («Dark» o «Light»).</summary>
    public string Theme { get; set; } = "Dark";

    /// <summary>Proveedor libre de mapas.</summary>
    public MapProvider MapProvider { get; set; }

    /// <summary>URL del estilo MapLibre.</summary>
    public string MapStyleUrl { get; set; } = string.Empty;

    /// <summary>Plantilla de teselas raster.</summary>
    public string MapTileUrlTemplate { get; set; } = string.Empty;

    /// <summary>Atribución visible.</summary>
    public string MapAttribution { get; set; } = string.Empty;

    /// <summary>Latitud del centro por defecto.</summary>
    public double MapCenterLatitude { get; set; }

    /// <summary>Longitud del centro por defecto.</summary>
    public double MapCenterLongitude { get; set; }

    /// <summary>Zoom por defecto.</summary>
    public double MapDefaultZoom { get; set; }

    /// <summary>Organización activa persistida (P3 · ORC-229), o nulo = la por defecto. Sin FK (si se borra, se ignora).</summary>
    public Guid? ActiveOrganizationId { get; set; }
}

/// <summary>Marca de siembra aplicada (garantiza que la semilla demo solo se inserta una vez).</summary>
public class SeedHistoryEntity
{
    /// <summary>Clave del conjunto sembrado (p. ej. «phase1-demo»).</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Momento de aplicación (UTC).</summary>
    public DateTimeOffset AppliedAt { get; set; }
}
