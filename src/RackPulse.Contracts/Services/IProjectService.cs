using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Gestión de proyectos.</summary>
public interface IProjectService
{
    /// <summary>Obtiene todos los proyectos.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de proyectos.</returns>
    Task<IReadOnlyList<ProjectDto>> GetProjectsAsync(CancellationToken ct = default);

    /// <summary>Obtiene un proyecto.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El proyecto, o nulo.</returns>
    Task<ProjectDto?> GetProjectAsync(ProjectId projectId, CancellationToken ct = default);

    /// <summary>Crea o actualiza un proyecto. Si el identificador está vacío se crea.</summary>
    /// <param name="project">Proyecto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El proyecto guardado.</returns>
    Task<ProjectDto> SaveProjectAsync(ProjectDto project, CancellationToken ct = default);

    /// <summary>Vincula un local a un proyecto.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="siteId">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task LinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default);

    /// <summary>Desvincula un local de un proyecto.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="siteId">Local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task UnlinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default);
}
