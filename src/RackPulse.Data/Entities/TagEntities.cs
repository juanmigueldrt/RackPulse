namespace RackPulse.Data.Entities;

/// <summary>Etiqueta del catálogo de una organización (ORC-259).</summary>
public class TagEntity
{
    /// <summary>Identificador (mismo GUID que <c>TagId</c>).</summary>
    public Guid Id { get; set; }

    /// <summary>Organización propietaria.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Nombre visible (≤48, recortado).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Nombre en minúsculas y sin diacríticos; único por organización.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    /// <summary>Clave de token de color del tema (<c>Rp*Brush</c>).</summary>
    public string ColorTokenKey { get; set; } = string.Empty;

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }
}

/// <summary>Asignación etiqueta ↔ equipo.</summary>
public class DeviceTagEntity
{
    /// <summary>Etiqueta.</summary>
    public Guid TagId { get; set; }

    /// <summary>Equipo.</summary>
    public Guid DeviceId { get; set; }
}

/// <summary>Asignación etiqueta ↔ local.</summary>
public class SiteTagEntity
{
    /// <summary>Etiqueta.</summary>
    public Guid TagId { get; set; }

    /// <summary>Local.</summary>
    public Guid SiteId { get; set; }
}

/// <summary>Asignación etiqueta ↔ red (las redes son globales; la etiqueta pertenece a una organización).</summary>
public class NetworkTagEntity
{
    /// <summary>Etiqueta.</summary>
    public Guid TagId { get; set; }

    /// <summary>Red.</summary>
    public Guid NetworkId { get; set; }
}
