namespace RackPulse.Contracts.Dtos;

/// <summary>Proyecto que agrupa locales y racks.</summary>
/// <param name="Id">Identificador del proyecto.</param>
/// <param name="Code">Código del proyecto.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Customer">Cliente u organización.</param>
/// <param name="SiteIds">Locales vinculados.</param>
/// <param name="RackIds">Racks vinculados.</param>
/// <param name="Created">Fecha de creación.</param>
/// <param name="Status">Estado legible (Activo, Borrador, Completado).</param>
/// <param name="Summary">Resumen, o nulo.</param>
public sealed record ProjectDto(
    ProjectId Id,
    string Code,
    string Name,
    string Customer,
    IReadOnlyList<SiteId> SiteIds,
    IReadOnlyList<RackId> RackIds,
    DateOnly Created,
    string Status,
    string? Summary = null);
