using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="IProjectService"/> sobre SQLite: proyectos con sus vínculos ordenados a locales y racks.</summary>
public sealed class SqliteProjectService : IProjectService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    public SqliteProjectService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _activeOrg = activeOrg;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProjectDto>> GetProjectsAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync((db, token) => LoadAsync(db, scope, null, token), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProjectDto?> GetProjectAsync(ProjectId projectId, CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync(async (db, token) => (await LoadAsync(db, scope, projectId.Value, token).ConfigureAwait(false)).FirstOrDefault(), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProjectDto> SaveProjectAsync(ProjectDto project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(project.Name)) throw new ArgumentException("El nombre del proyecto es obligatorio.", nameof(project));
        await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "gestionar proyectos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        // ORC-253: el código autogenerado puede chocar con otro alta concurrente (índice único global): se reintenta.
        var autoCode = project.Id.Value == Guid.Empty && string.IsNullOrWhiteSpace(project.Code);
        Guid id = default;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                id = await _factory.WriteAsync((db, token) => SaveCoreAsync(db, project, scope, token), ct).ConfigureAwait(false);
                break;
            }
            catch (DbUpdateException) when (autoCode && attempt < 4)
            {
                // Reintento con el siguiente sufijo libre.
            }
        }

        return await GetProjectAsync(new ProjectId(id), ct).ConfigureAwait(false) ?? throw new InvalidOperationException("No se pudo guardar el proyecto.");
    }

    /// <inheritdoc />
    public Task LinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default)
        => RelinkAsync(projectId, siteId, link: true, ct);

    /// <inheritdoc />
    public Task UnlinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default)
        => RelinkAsync(projectId, siteId, link: false, ct);

    private Task RelinkAsync(ProjectId projectId, SiteId siteId, bool link, CancellationToken ct)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "vincular este local a proyectos", token, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false);
            var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe el proyecto.");
            var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.Id == siteId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe el local.");
            var existing = await db.ProjectSites.FirstOrDefaultAsync(l => l.ProjectId == project.Id && l.SiteId == site.Id, token).ConfigureAwait(false);
            if ((existing is not null) == link) return;

            if (link)
            {
                var order = await db.ProjectSites.Where(l => l.ProjectId == project.Id).Select(l => (int?)l.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                db.ProjectSites.Add(new ProjectSiteEntity { ProjectId = project.Id, SiteId = site.Id, SortOrder = order + 1 });
            }
            else
            {
                db.ProjectSites.Remove(existing!);
            }
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                link ? $"Local vinculado: {site.Name}" : $"Local desvinculado: {site.Name}", $"{project.Code} · {project.Name}", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    private static async Task<Guid> SaveCoreAsync(RackPulseDbContext db, ProjectDto project, OrganizationScope scope, CancellationToken token)
    {
        var saved = project;
        if (project.Id.Value == Guid.Empty)
        {
            var code = string.IsNullOrWhiteSpace(project.Code) ? await NextCodeAsync(db, project.Created.Year, token).ConfigureAwait(false) : project.Code;
            saved = project with { Id = new ProjectId(Guid.NewGuid()), Code = code };
        }

        // Edición: solo proyectos de la organización activa (uno de otra organización no se puede editar).
        var entity = await db.Projects.ForOrganization(scope).FirstOrDefaultAsync(p => p.Id == saved.Id.Value, token).ConfigureAwait(false);
        if (entity is null && await db.Projects.AnyAsync(p => p.Id == saved.Id.Value, token).ConfigureAwait(false))
        {
            throw new KeyNotFoundException("No existe el proyecto en la organización activa.");
        }

        var isNew = entity is null;
        if (entity is null)
        {
            // P3 · ORC-229: los proyectos nuevos pertenecen a la organización activa.
            entity = new ProjectEntity { Id = saved.Id.Value, OrganizationId = scope.Id };
            db.Projects.Add(entity);
        }
        entity.Code = saved.Code;
        entity.Name = saved.Name.Trim();
        entity.Customer = saved.Customer;
        entity.Created = saved.Created;
        entity.Status = saved.Status;
        entity.Summary = saved.Summary;

        // Vínculos: se sustituyen por los del DTO (solo locales y racks existentes, en el orden recibido).
        var siteIds = saved.SiteIds.Select(s => s.Value).Distinct().ToArray();
        var rackIds = saved.RackIds.Select(r => r.Value).Distinct().ToArray();
        var existingSites = (await db.Sites.Where(s => siteIds.Contains(s.Id)).Select(s => s.Id).ToListAsync(token).ConfigureAwait(false)).ToHashSet();
        var existingRacks = (await db.Racks.Where(r => rackIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(token).ConfigureAwait(false)).ToHashSet();
        if (!isNew)
        {
            db.ProjectSites.RemoveRange(await db.ProjectSites.Where(l => l.ProjectId == entity.Id).ToListAsync(token).ConfigureAwait(false));
            db.ProjectRacks.RemoveRange(await db.ProjectRacks.Where(l => l.ProjectId == entity.Id).ToListAsync(token).ConfigureAwait(false));
        }
        var i = 0;
        foreach (var s in siteIds.Where(existingSites.Contains)) db.ProjectSites.Add(new ProjectSiteEntity { ProjectId = entity.Id, SiteId = s, SortOrder = i++ });
        i = 0;
        foreach (var r in rackIds.Where(existingRacks.Contains)) db.ProjectRacks.Add(new ProjectRackEntity { ProjectId = entity.Id, RackId = r, SortOrder = i++ });

        await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
            isNew ? "Proyecto creado" : "Proyecto editado", $"{saved.Code} · {saved.Name}", ct: token).ConfigureAwait(false);
        await db.SaveChangesAsync(token).ConfigureAwait(false);
        return entity.Id;
    }

    /// <summary>ORC-253: siguiente <c>PRJ-{año}-NNN</c> = máximo sufijo existente en TODAS las organizaciones + 1.</summary>
    internal static async Task<string> NextCodeAsync(RackPulseDbContext db, int year, CancellationToken token)
    {
        var prefix = $"PRJ-{year}-";
        var codes = await db.Projects.IgnoreQueryFilters().AsNoTracking().Where(p => p.Code.StartsWith(prefix)).Select(p => p.Code).ToListAsync(token).ConfigureAwait(false);
        var max = 0;
        foreach (var code in codes)
        {
            if (int.TryParse(code.AsSpan(prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > max)
            {
                max = n;
            }
        }

        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{prefix}{max + 1:000}");
    }

    private static async Task<IReadOnlyList<ProjectDto>> LoadAsync(RackPulseDbContext db, OrganizationScope scope, Guid? only, CancellationToken ct)
    {
        var projectsQuery = db.Projects.ForOrganization(scope);
        var sitesQuery = db.ProjectSites.AsQueryable();
        var racksQuery = db.ProjectRacks.AsQueryable();
        if (only is { } id)
        {
            projectsQuery = projectsQuery.Where(p => p.Id == id);
            sitesQuery = sitesQuery.Where(l => l.ProjectId == id);
            racksQuery = racksQuery.Where(l => l.ProjectId == id);
        }
        var projects = await projectsQuery.ToListAsync(ct).ConfigureAwait(false);
        var sites = (await sitesQuery.ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.ProjectId);
        var racks = (await racksQuery.ToListAsync(ct).ConfigureAwait(false)).ToLookup(l => l.ProjectId);
        return projects
            .OrderBy(p => p.Created).ThenBy(p => p.Code, StringComparer.Ordinal)
            .Select(p => new ProjectDto(
                new ProjectId(p.Id), p.Code, p.Name, p.Customer,
                sites[p.Id].OrderBy(l => l.SortOrder).Select(l => new SiteId(l.SiteId)).ToArray(),
                racks[p.Id].OrderBy(l => l.SortOrder).Select(l => new RackId(l.RackId)).ToArray(),
                p.Created, p.Status, p.Summary))
            .ToArray();
    }
}
