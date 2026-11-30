using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Proyecto que agrupa locales y racks.</summary>
public class ProjectEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="ProjectId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Código único («PRJ-2026-001»).</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Nombre.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Cliente u organización.</summary>
    public string Customer { get; set; } = string.Empty;

    /// <summary>Fecha de creación.</summary>
    public DateOnly Created { get; set; }

    /// <summary>Estado legible (Activo, Borrador, Completado).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Resumen, o nulo.</summary>
    public string? Summary { get; set; }

    /// <summary>
    /// Organización (P3 · ORC-229) del proyecto, o nulo = organización por defecto. Columna indexada sin
    /// clave foránea (como <c>Racks.RoomId</c>: evita reconstruir la tabla en SQLite).
    /// </summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Locales vinculados.</summary>
    public List<ProjectSiteEntity> Sites { get; set; } = new();

    /// <summary>Racks vinculados.</summary>
    public List<ProjectRackEntity> Racks { get; set; } = new();
}

/// <summary>Vínculo proyecto-local.</summary>
public class ProjectSiteEntity
{
    /// <summary>Proyecto.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>Local.</summary>
    public Guid SiteId { get; set; }

    /// <summary>Orden dentro del proyecto.</summary>
    public int SortOrder { get; set; }

    /// <summary>Proyecto.</summary>
    public ProjectEntity? Project { get; set; }

    /// <summary>Local.</summary>
    public SiteEntity? Site { get; set; }
}

/// <summary>Vínculo proyecto-rack.</summary>
public class ProjectRackEntity
{
    /// <summary>Proyecto.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>Rack.</summary>
    public Guid RackId { get; set; }

    /// <summary>Orden dentro del proyecto.</summary>
    public int SortOrder { get; set; }

    /// <summary>Proyecto.</summary>
    public ProjectEntity? Project { get; set; }

    /// <summary>Rack.</summary>
    public RackEntity? Rack { get; set; }
}
