using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Proyectos en memoria. Cada cambio queda en Actividad.</summary>
public sealed class MockProjectService : IProjectService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockProjectService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<ProjectDto>> GetProjectsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<ProjectDto>>(_store.Projects.ToArray());
        }
    }

    /// <inheritdoc />
    public Task<ProjectDto?> GetProjectAsync(ProjectId projectId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult(_store.Projects.FirstOrDefault(p => p.Id == projectId));
        }
    }

    /// <inheritdoc />
    public Task<ProjectDto> SaveProjectAsync(ProjectDto project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(project.Name)) throw new ArgumentException("El nombre del proyecto es obligatorio.", nameof(project));
        lock (_store.Gate)
        {
            var saved = project;
            if (project.Id.Value == Guid.Empty)
            {
                var code = string.IsNullOrWhiteSpace(project.Code)
                    ? $"PRJ-{project.Created.Year}-{_store.Projects.Count(p => p.Created.Year == project.Created.Year) + 1:000}"
                    : project.Code;
                saved = project with { Id = new ProjectId(Guid.NewGuid()), Code = code };
            }
            var index = _store.Projects.FindIndex(p => p.Id == saved.Id);
            if (index >= 0) _store.Projects[index] = saved;
            else _store.Projects.Add(saved);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Settings, index >= 0 ? "Proyecto editado" : "Proyecto creado", $"{saved.Code} · {saved.Name}");
            return Task.FromResult(saved);
        }
    }

    /// <inheritdoc />
    public Task LinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default)
        => Relink(projectId, siteId, link: true);

    /// <inheritdoc />
    public Task UnlinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default)
        => Relink(projectId, siteId, link: false);

    private Task Relink(ProjectId projectId, SiteId siteId, bool link)
    {
        lock (_store.Gate)
        {
            var index = _store.Projects.FindIndex(p => p.Id == projectId);
            if (index < 0) throw new KeyNotFoundException("No existe el proyecto.");
            var site = _store.Sites.FirstOrDefault(s => s.Id == siteId) ?? throw new KeyNotFoundException("No existe el local.");
            var project = _store.Projects[index];
            var has = project.SiteIds.Contains(siteId);
            if (has == link) return Task.CompletedTask;
            var sites = link ? project.SiteIds.Append(siteId).ToArray() : project.SiteIds.Where(s => s != siteId).ToArray();
            _store.Projects[index] = project with { SiteIds = sites };
            _store.Log(ActivitySeverity.Info, ActivityCategory.Settings,
                link ? $"Local vinculado: {site.Name}" : $"Local desvinculado: {site.Name}", $"{project.Code} · {project.Name}");
        }
        return Task.CompletedTask;
    }
}
