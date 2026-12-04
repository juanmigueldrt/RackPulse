using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Tags;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="ITagService"/> sobre SQLite (ORC-259): catálogo por organización y asignación a equipos, locales y redes.</summary>
public sealed class SqliteTagService : ITagService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos, o nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    /// <param name="activeOrg">Organización activa; nulo = organización por defecto.</param>
    public SqliteTagService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null, IActiveOrganizationContext? activeOrg = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _activeOrg = activeOrg;
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TagDto>> GetTagsAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<TagDto>>(async (db, token) =>
        {
            var tags = await db.Tags.Where(t => t.OrganizationId == scope.Id).OrderBy(t => t.SortOrder).ToListAsync(token).ConfigureAwait(false);
            var devices = await db.DeviceTags.GroupBy(x => x.TagId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, token).ConfigureAwait(false);
            var sites = await db.SiteTags.GroupBy(x => x.TagId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, token).ConfigureAwait(false);
            var networks = await db.NetworkTags.GroupBy(x => x.TagId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, token).ConfigureAwait(false);
            return tags.Select(t => new TagDto(new TagId(t.Id), t.Name, t.ColorTokenKey, t.SortOrder,
                devices.GetValueOrDefault(t.Id), sites.GetValueOrDefault(t.Id), networks.GetValueOrDefault(t.Id))).ToArray();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult<TagDto>> SaveTagAsync(TagId? id, TagDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (await CheckCatalogAsync("gestionar etiquetas", ct).ConfigureAwait(false) is { } denied) return CommandResult<TagDto>.FromFailure(denied);

        var name = (draft.Name ?? string.Empty).Trim();
        if (name.Length == 0 || name.Length > TagColorTokens.MaxNameLength)
            return CommandResult<TagDto>.Fail(CommandErrorCode.InvalidInput, $"El nombre de la etiqueta debe tener entre 1 y {TagColorTokens.MaxNameLength} caracteres.");
        // El filtro «#etiqueta» no admite espacios ni los separadores de la sintaxis.
        if (name.Any(c => char.IsWhiteSpace(c) || c is '#' or ':'))
            return CommandResult<TagDto>.Fail(CommandErrorCode.InvalidInput, "El nombre de la etiqueta no puede tener espacios, «#» ni «:».");
        if (!TagColorTokens.IsValid(draft.ColorTokenKey))
            return CommandResult<TagDto>.Fail(CommandErrorCode.InvalidInput, "El color de la etiqueta no es un token válido del tema.");
        var normalized = TagQuery.Fold(name);
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);

        return await _factory.WriteAsync(async (db, token) =>
        {
            TagEntity? entity = null;
            if (id is { } existing)
            {
                entity = await db.Tags.FirstOrDefaultAsync(t => t.Id == existing.Value && t.OrganizationId == scope.Id, token).ConfigureAwait(false);
                if (entity is null) return CommandResult<TagDto>.NotFound("La etiqueta no existe en esta organización.", existing.Value);
            }

            var currentId = entity?.Id ?? Guid.Empty;
            if (await db.Tags.AnyAsync(t => t.OrganizationId == scope.Id && t.NormalizedName == normalized && t.Id != currentId, token).ConfigureAwait(false))
                return CommandResult<TagDto>.Fail(CommandErrorCode.Conflict, $"Ya existe una etiqueta «{name}» (sin distinguir mayúsculas ni acentos).");

            var isNew = entity is null;
            if (entity is null)
            {
                var order = await db.Tags.Where(t => t.OrganizationId == scope.Id).Select(t => (int?)t.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                entity = new TagEntity { Id = Guid.NewGuid(), OrganizationId = scope.Id, SortOrder = order + 1 };
                db.Tags.Add(entity);
            }

            entity.Name = name;
            entity.NormalizedName = normalized;
            entity.ColorTokenKey = draft.ColorTokenKey;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                isNew ? "Etiqueta creada" : "Etiqueta editada", name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            WorkspaceDataVersion.Bump();
            return CommandResult<TagDto>.Ok(new TagDto(new TagId(entity.Id), entity.Name, entity.ColorTokenKey, entity.SortOrder));
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult> DeleteTagAsync(TagId id, CancellationToken ct = default)
    {
        if (await CheckCatalogAsync("eliminar etiquetas", ct).ConfigureAwait(false) is { } denied) return denied;
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.WriteAsync(async (db, token) =>
        {
            var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id.Value && t.OrganizationId == scope.Id, token).ConfigureAwait(false);
            if (tag is null) return CommandResult.NotFound("La etiqueta no existe en esta organización.", id.Value);
            db.Tags.Remove(tag); // los puentes caen en cascada (FK)
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings, "Etiqueta eliminada", tag.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            WorkspaceDataVersion.Bump();
            return CommandResult.Ok();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult> SetDeviceTagsAsync(DeviceId deviceId, IReadOnlyCollection<TagId> tags, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (await _gate.CheckAsync(Permission.EditRacks, "etiquetar este equipo", ct, ResourceScopeTarget.Of(deviceId)).ConfigureAwait(false) is { } denied) return denied;
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.WriteAsync(async (db, token) =>
        {
            var name = await db.Devices.ForOrganization(scope).Where(d => d.Id == deviceId.Value).Select(d => d.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (name is null) return CommandResult.NotFound("El equipo no existe en esta organización.", deviceId.Value);
            if (await ValidateTagsAsync(db, scope, tags, token).ConfigureAwait(false) is { } invalid) return invalid;

            var wanted = tags.Select(t => t.Value).ToHashSet();
            var current = await db.DeviceTags.Where(x => x.DeviceId == deviceId.Value).ToListAsync(token).ConfigureAwait(false);
            db.DeviceTags.RemoveRange(current.Where(x => !wanted.Contains(x.TagId)));
            foreach (var tagId in wanted.Except(current.Select(x => x.TagId))) db.DeviceTags.Add(new DeviceTagEntity { TagId = tagId, DeviceId = deviceId.Value });
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack, $"Etiquetas del equipo actualizadas ({wanted.Count})", name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            WorkspaceDataVersion.Bump();
            return CommandResult.Ok();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult> SetSiteTagsAsync(SiteId siteId, IReadOnlyCollection<TagId> tags, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (await _gate.CheckAsync(Permission.EditRacks, "etiquetar este local", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false) is { } denied) return denied;
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.WriteAsync(async (db, token) =>
        {
            var name = await db.Sites.ForOrganization(scope).Where(s => s.Id == siteId.Value).Select(s => s.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (name is null) return CommandResult.NotFound("El local no existe en esta organización.", siteId.Value);
            if (await ValidateTagsAsync(db, scope, tags, token).ConfigureAwait(false) is { } invalid) return invalid;

            var wanted = tags.Select(t => t.Value).ToHashSet();
            var current = await db.SiteTags.Where(x => x.SiteId == siteId.Value).ToListAsync(token).ConfigureAwait(false);
            db.SiteTags.RemoveRange(current.Where(x => !wanted.Contains(x.TagId)));
            foreach (var tagId in wanted.Except(current.Select(x => x.TagId))) db.SiteTags.Add(new SiteTagEntity { TagId = tagId, SiteId = siteId.Value });
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack, $"Etiquetas del local actualizadas ({wanted.Count})", name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            WorkspaceDataVersion.Bump();
            return CommandResult.Ok();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult> SetNetworkTagsAsync(NetworkId networkId, IReadOnlyCollection<TagId> tags, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (await _gate.CheckAsync(Permission.EditNetworks, "etiquetar esta red", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied) return denied;
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.WriteAsync(async (db, token) =>
        {
            var name = await db.Networks.Where(n => n.Id == networkId.Value).Select(n => n.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (name is null) return CommandResult.NotFound("La red no existe.", networkId.Value);
            if (await ValidateTagsAsync(db, scope, tags, token).ConfigureAwait(false) is { } invalid) return invalid;

            // Las redes son globales: solo se tocan las asignaciones de etiquetas de la organización activa.
            var wanted = tags.Select(t => t.Value).ToHashSet();
            var current = await (from x in db.NetworkTags
                                 join t in db.Tags on x.TagId equals t.Id
                                 where x.NetworkId == networkId.Value && t.OrganizationId == scope.Id
                                 select x).ToListAsync(token).ConfigureAwait(false);
            db.NetworkTags.RemoveRange(current.Where(x => !wanted.Contains(x.TagId)));
            foreach (var tagId in wanted.Except(current.Select(x => x.TagId))) db.NetworkTags.Add(new NetworkTagEntity { TagId = tagId, NetworkId = networkId.Value });
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network, $"Etiquetas de la red actualizadas ({wanted.Count})", name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            WorkspaceDataVersion.Bump();
            return CommandResult.Ok();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult<IReadOnlyList<TagRefDto>>> GetTagsForAsync(TagTargetKind kind, Guid entityId, CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync(async (db, token) =>
        {
            var exists = kind switch
            {
                TagTargetKind.Device => await db.Devices.ForOrganization(scope).AnyAsync(d => d.Id == entityId, token).ConfigureAwait(false),
                TagTargetKind.Site => await db.Sites.ForOrganization(scope).AnyAsync(s => s.Id == entityId, token).ConfigureAwait(false),
                _ => await db.Networks.AnyAsync(n => n.Id == entityId, token).ConfigureAwait(false),
            };
            if (!exists) return CommandResult<IReadOnlyList<TagRefDto>>.NotFound("La entidad no existe en esta organización.", entityId);
            var map = kind switch
            {
                TagTargetKind.Device => await TagLoader.ForDevicesAsync(db, scope.Id, token).ConfigureAwait(false),
                TagTargetKind.Site => await TagLoader.ForSitesAsync(db, scope.Id, token).ConfigureAwait(false),
                _ => await TagLoader.ForNetworksAsync(db, scope.Id, token).ConfigureAwait(false),
            };
            return CommandResult<IReadOnlyList<TagRefDto>>.Ok(TagLoader.Get(map, entityId) ?? Array.Empty<TagRefDto>());
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult<int>> SetDeviceTagsBatchAsync(
        IReadOnlyCollection<DeviceId> deviceIds, IReadOnlyCollection<TagId> tags, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deviceIds);
        ArgumentNullException.ThrowIfNull(tags);
        if (deviceIds.Count == 0) return CommandResult<int>.Ok(0);
        if (await _gate.CheckAsync<int>(Permission.EditRacks, "etiquetar equipos en lote", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
            return denied;
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.WriteAsync(async (db, token) =>
        {
            if (await ValidateTagsAsync(db, scope, tags, token).ConfigureAwait(false) is { } invalid)
                return CommandResult<int>.FromFailure(invalid);

            var ids = deviceIds.Select(d => d.Value).ToList();
            var deviceNames = await db.Devices.ForOrganization(scope)
                .Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.Name }).ToListAsync(token).ConfigureAwait(false);
            if (deviceNames.Count != ids.Count)
                return CommandResult<int>.NotFound("Uno o más equipos no existen en esta organización.");

            var wanted = tags.Select(t => t.Value).ToHashSet();
            var current = await db.DeviceTags.Where(x => ids.Contains(x.DeviceId)).ToListAsync(token).ConfigureAwait(false);
            db.DeviceTags.RemoveRange(current.Where(x => !wanted.Contains(x.TagId)));
            var existingByDevice = current.GroupBy(x => x.DeviceId).ToDictionary(g => g.Key, g => g.Select(x => x.TagId).ToHashSet());
            foreach (var d in deviceNames)
                foreach (var tagId in wanted.Except(existingByDevice.TryGetValue(d.Id, out var ex) ? ex : []))
                    db.DeviceTags.Add(new DeviceTagEntity { TagId = tagId, DeviceId = d.Id });

            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                $"Etiquetas actualizadas en lote ({deviceNames.Count} equipos)", string.Empty, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            WorkspaceDataVersion.Bump();
            return CommandResult<int>.Ok(deviceNames.Count);
        }, ct).ConfigureAwait(false);
    }

    // El catálogo es de la organización: lo gestiona quien pueda editar racks/equipos o redes (basta uno de los dos).
    private async Task<CommandResult?> CheckCatalogAsync(string action, CancellationToken ct)
    {
        var racks = await _gate.CheckAsync(Permission.EditRacks, action, ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        if (racks is null) return null;
        var networks = await _gate.CheckAsync(Permission.EditNetworks, action, ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        return networks is null ? null : racks;
    }

    private static async Task<CommandResult?> ValidateTagsAsync(RackPulseDbContext db, OrganizationScope scope, IReadOnlyCollection<TagId> tags, CancellationToken ct)
    {
        var ids = tags.Select(t => t.Value).Distinct().ToArray();
        if (ids.Length == 0) return null;
        var ok = await db.Tags.CountAsync(t => t.OrganizationId == scope.Id && ids.Contains(t.Id), ct).ConfigureAwait(false);
        return ok == ids.Length ? null : CommandResult.Fail(CommandErrorCode.InvalidInput, "Alguna etiqueta no existe en la organización activa.");
    }
}
