using RackPulse.Data.Organizations;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Maps;
using RackPulse.Data.Entities;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>Redes, librería, proyectos, usuarios/roles y configuración.</summary>
public sealed partial class SqliteWorkspaceCommandService
{
    private static readonly string[] Themes = { "Dark", "Light", "System" };

    // =================================================================================================
    // Redes LAN/VLAN, WLAN y asignación de puertos
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<NetworkDto>> SaveNetworkAsync(NetworkDto network, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(network);
        if (string.IsNullOrWhiteSpace(network.Name)) return Task.FromResult(CommandGuard.Required<NetworkDto>("El nombre de la red"));
        if (string.IsNullOrWhiteSpace(network.Cidr)) return Task.FromResult(CommandGuard.Required<NetworkDto>("La subred (CIDR)"));
        return CommandGuard.RunAsync(async () =>
            await _gate.CheckAsync<NetworkDto>(Permission.EditNetworks, "gestionar redes", ct, ResourceScopeTarget.Organization).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _networks.SaveNetworkAsync(network with { Name = network.Name.Trim(), Cidr = network.Cidr.Trim() }, ct)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteNetworkAsync(NetworkId networkId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditNetworks, "eliminar redes", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var tag = await _factory.ReadAsync((db, token) => db.Networks.Where(n => n.Id == networkId.Value)
                .Select(n => new { n.VlanTag }).FirstOrDefaultAsync(token), ct).ConfigureAwait(false);
            if (tag is null) return CommandResult.NotFound("La red no existe.", networkId.Value);
            var portIds = await _factory.ReadAsync((db, token) => db.PortAssignments
                .Where(a => a.NetworkId == networkId.Value && a.PortId != null).Select(a => a.PortId!.Value).Distinct().ToListAsync(token), ct).ConfigureAwait(false);
            var result = await CommandGuard.DelegateAsync(() => _networks.DeleteNetworkAsync(networkId, ct)).ConfigureAwait(false);
            if (result.Succeeded && portIds.Count > 0) await SyncPortVlanLabelsAsync(portIds, ct).ConfigureAwait(false);
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<WlanDto>> SaveWlanAsync(WlanDto wlan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(wlan);
        if (string.IsNullOrWhiteSpace(wlan.Ssid)) return Task.FromResult(CommandGuard.Required<WlanDto>("El SSID"));
        return CommandGuard.RunAsync(async () =>
            await _gate.CheckAsync<WlanDto>(Permission.EditNetworks, "gestionar redes WLAN", ct, ResourceScopeTarget.Organization).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _networks.SaveWlanAsync(wlan with { Ssid = wlan.Ssid.Trim() }, ct)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteWlanAsync(WlanId wlanId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
            await _gate.CheckAsync(Permission.EditNetworks, "eliminar redes WLAN", ct, ResourceScopeTarget.Organization).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _networks.DeleteWlanAsync(wlanId, ct)).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<CommandResult> AssignPortAsync(FloorId floorId, PortAssignmentDto assignment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditNetworks, "asignar redes en esta planta", ct,
                    ResourceScopeTarget.Of(floorId), PermissionTargets.Of(assignment.PortId), PermissionTargets.Of(assignment.OutletId)).ConfigureAwait(false) is { } denied)
                return denied;
            if (assignment.PortId is { } p
                && !await _factory.ReadAsync((db, token) => db.Ports.AnyAsync(x => x.Id == p.Value, token), ct).ConfigureAwait(false))
            {
                return CommandResult.NotFound("El puerto no existe.", p.Value);
            }
            if (assignment.OutletId is { } o
                && !await _factory.ReadAsync((db, token) => db.Outlets.AnyAsync(x => x.Id == o.Value, token), ct).ConfigureAwait(false))
            {
                return CommandResult.NotFound("La roseta no existe.", o.Value);
            }
            var result = await CommandGuard.DelegateAsync(() => _networks.AssignAsync(floorId, assignment, ct)).ConfigureAwait(false);
            if (result.Succeeded && assignment.PortId is { } port) await SyncPortVlanLabelsAsync(new[] { port.Value }, ct).ConfigureAwait(false);
            return result;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> UnassignPortAsync(FloorId floorId, PortId? portId, OutletId? outletId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (portId is null && outletId is null) return CommandResult.Fail(CommandErrorCode.InvalidInput, "Indica un puerto o una roseta.");
            if (await _gate.CheckAsync(Permission.EditNetworks, "retirar asignaciones de red en esta planta", ct,
                    ResourceScopeTarget.Of(floorId), PermissionTargets.Of(portId), PermissionTargets.Of(outletId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await CommandGuard.DelegateAsync(() => _networks.UnassignAsync(floorId, portId, outletId, ct)).ConfigureAwait(false);
            if (result.Succeeded && portId is { } port) await SyncPortVlanLabelsAsync(new[] { port.Value }, ct).ConfigureAwait(false);
            return result;
        });

    /// <summary>
    /// Refleja en <see cref="PortEntity.VlanLabel"/> la VLAN cableada asignada al puerto («VLAN 20»), o la quita si ya no
    /// tiene asignación. Invalida el grafo si algún puerto cambia (el tooltip muestra la VLAN).
    /// </summary>
    private async Task SyncPortVlanLabelsAsync(IReadOnlyCollection<Guid> portIds, CancellationToken ct)
    {
        var changed = await _factory.WriteAsync(async (db, token) =>
        {
            var ids = portIds.ToList();
            var ports = await db.Ports.Where(p => ids.Contains(p.Id)).ToListAsync(token).ConfigureAwait(false);
            var nullable = ids.Select(i => (Guid?)i).ToList();
            var tags = await db.PortAssignments.Where(a => !a.IsWireless && nullable.Contains(a.PortId))
                .OrderByDescending(a => a.SortOrder)
                .Select(a => new { PortId = a.PortId!.Value, a.Network!.VlanTag, a.Network.Name })
                .ToListAsync(token).ConfigureAwait(false);
            var count = 0;
            foreach (var port in ports)
            {
                var latest = tags.FirstOrDefault(t => t.PortId == port.Id);
                var label = latest is null ? null : latest.VlanTag is { } tag ? $"VLAN {tag}" : latest.Name;
                if (label == port.VlanLabel || (latest is null && port.VlanLabel is null)) continue;
                port.VlanLabel = label;
                count++;
            }
            if (count > 0) await db.SaveChangesAsync(token).ConfigureAwait(false);
            return count;
        }, ct).ConfigureAwait(false);
        if (changed > 0) InvalidateGraph();
    }

    // =================================================================================================
    // Librería de plantillas Front/Back
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<DeviceTemplateDto>> SaveTemplateAsync(DeviceTemplateDto template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (string.IsNullOrWhiteSpace(template.Vendor) || string.IsNullOrWhiteSpace(template.Model))
            return Task.FromResult(CommandGuard.Required<DeviceTemplateDto>("El fabricante y el modelo"));
        if (template.Kind == DeviceKind.PatchPanel && template.Ports.Any(p => p.Medium != PortMedium.Rj45))
            return Task.FromResult(CommandGuard.Invalid<DeviceTemplateDto>("Un patch panel solo admite puertos RJ45."));
        return CommandGuard.RunAsync(async () =>
        {
            var result = await _gate.CheckAsync<DeviceTemplateDto>(Permission.EditRacks, "editar la librería de equipos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false)
                ?? await CommandGuard.DelegateAsync(() => _library.SaveTemplateAsync(template with { Vendor = template.Vendor.Trim(), Model = template.Model.Trim() }, ct)).ConfigureAwait(false);
            // OPT-B2 · B4: el fabricante de la plantilla aparece en la búsqueda Ctrl+K de equipos.
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "editar la librería de equipos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var exists = await _factory.ReadAsync((db, token) => db.DeviceTemplates.AnyAsync(t => t.Id == templateId.Value, token), ct).ConfigureAwait(false);
            if (!exists) return CommandResult.NotFound("La plantilla no existe.", templateId.Value);
            var result = await CommandGuard.DelegateAsync(() => _library.DeleteTemplateAsync(templateId, ct)).ConfigureAwait(false);
            // OPT-B2 · B4: los equipos montados pierden el fabricante de la plantilla (búsqueda Ctrl+K).
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<RackDeviceDto>> ApplyTemplateToRackAsync(RackId rackId, DeviceTemplateId templateId, int positionU, string? deviceName = null, CancellationToken ct = default)
        // Pasa por IRackCommandService.CreateDeviceAsync: misma validación de U/nombre, puertos Front/Back, Actividad e invalidación.
        => _racks.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Accessory, positionU, Name: deviceName, TemplateId: templateId), ct);

    // =================================================================================================
    // Proyectos
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<ProjectDto>> SaveProjectAsync(ProjectDto project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<ProjectDto>(Permission.EditRacks, "gestionar proyectos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            if (string.IsNullOrWhiteSpace(project.Name)) return CommandGuard.Required<ProjectDto>("El nombre del proyecto");
            var code = CommandGuard.Clean(project.Code);
            if (code is not null)
            {
                var selfId = project.Id.Value;
                var clash = await _factory.ReadAsync((db, token) => db.Projects.AnyAsync(p => p.Id != selfId && p.Code == code, token), ct).ConfigureAwait(false);
                if (clash) return CommandGuard.Conflict<ProjectDto>($"Ya existe un proyecto con el código '{code}'.");
            }
            var saved = await _projects.SaveProjectAsync(project with { Name = project.Name.Trim(), Code = code ?? string.Empty }, ct).ConfigureAwait(false);
            return CommandResult<ProjectDto>.Ok(saved);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteProjectAsync(ProjectId projectId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await _gate.CheckAsync(Permission.EditRacks, "eliminar proyectos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false)
            ?? await _factory.WriteAsync(async (db, token) =>
        {
            // ORC-253: solo se eliminan proyectos de la organización activa.
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, token).ConfigureAwait(false);
            var project = await db.Projects.ForOrganization(scope).FirstOrDefaultAsync(p => p.Id == projectId.Value, token).ConfigureAwait(false);
            if (project is null) return CommandResult.NotFound("El proyecto no existe.", projectId.Value);
            db.Projects.Remove(project); // vínculos con locales y racks en cascada
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings, "Proyecto eliminado", $"{project.Code} · {project.Name}", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    /// <inheritdoc />
    public Task<CommandResult> LinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
            await _gate.CheckAsync(Permission.EditRacks, "vincular este local a proyectos", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _projects.LinkSiteAsync(projectId, siteId, ct)).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<CommandResult> UnlinkSiteAsync(ProjectId projectId, SiteId siteId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
            await _gate.CheckAsync(Permission.EditRacks, "desvincular este local de proyectos", ct, ResourceScopeTarget.Of(siteId)).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _projects.UnlinkSiteAsync(projectId, siteId, ct)).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<CommandResult> LinkRackAsync(ProjectId projectId, RackId rackId, CancellationToken ct = default)
        => RelinkRackAsync(projectId, rackId, link: true, ct);

    /// <inheritdoc />
    public Task<CommandResult> UnlinkRackAsync(ProjectId projectId, RackId rackId, CancellationToken ct = default)
        => RelinkRackAsync(projectId, rackId, link: false, ct);

    private Task<CommandResult> RelinkRackAsync(ProjectId projectId, RackId rackId, bool link, CancellationToken ct)
        => CommandGuard.RunAsync(async () => await _gate.CheckAsync(Permission.EditRacks, link ? "vincular este rack a proyectos" : "desvincular este rack de proyectos", ct, ResourceScopeTarget.Of(rackId)).ConfigureAwait(false)
            ?? await _factory.WriteAsync(async (db, token) =>
        {
            var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId.Value, token).ConfigureAwait(false);
            if (project is null) return CommandResult.NotFound("El proyecto no existe.", projectId.Value);
            var rack = await db.Racks.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rackId.Value, token).ConfigureAwait(false);
            if (rack is null) return CommandResult.NotFound("El rack no existe.", rackId.Value);
            var existing = await db.ProjectRacks.FirstOrDefaultAsync(l => l.ProjectId == project.Id && l.RackId == rack.Id, token).ConfigureAwait(false);
            if ((existing is not null) == link) return CommandResult.Ok();
            if (link)
            {
                var order = await db.ProjectRacks.Where(l => l.ProjectId == project.Id).Select(l => (int?)l.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                db.ProjectRacks.Add(new ProjectRackEntity { ProjectId = project.Id, RackId = rack.Id, SortOrder = order + 1 });
            }
            else
            {
                db.ProjectRacks.Remove(existing!);
            }
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                link ? $"Rack vinculado: {rack.Name}" : $"Rack desvinculado: {rack.Name}", $"{project.Code} · {project.Name}", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    // =================================================================================================
    // Usuarios, roles y permisos
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<UserDto>> InviteUserAsync(UserDto user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        return CommandGuard.RunAsync(async () =>
            await GuardUserChangeAsync<UserDto>("invitar usuarios", null, user.Role, user.Permissions, removal: false, ct).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _users.InviteAsync(user with { Name = user.Name.Trim(), Email = user.Email.Trim() }, ct)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task<CommandResult<UserDto>> UpdateUserAsync(UserDto user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        return CommandGuard.RunAsync(async () =>
        {
            if (await GuardUserChangeAsync<UserDto>("editar usuarios", user.Id, user.Role, user.Permissions, removal: !user.Active, ct).ConfigureAwait(false) is { } denied)
                return denied;
            if (string.IsNullOrWhiteSpace(user.Name) || !user.Email.Contains('@', StringComparison.Ordinal))
                return CommandGuard.Invalid<UserDto>("El usuario necesita nombre y un correo válido.", user.Id.Value);
            var email = user.Email.Trim();
            var clash = await _factory.ReadAsync(async (db, token) =>
                (await db.Users.Where(u => u.Id != user.Id.Value).Select(u => u.Email).ToListAsync(token).ConfigureAwait(false))
                    .Any(e => string.Equals(e, email, StringComparison.OrdinalIgnoreCase)), ct).ConfigureAwait(false);
            if (clash) return CommandGuard.Conflict<UserDto>($"Ya existe otro usuario con el correo {email}.", user.Id.Value);
            var saved = user with { Name = user.Name.Trim(), Email = email };
            await _users.UpdateUserAsync(saved, ct).ConfigureAwait(false);
            return CommandResult<UserDto>.Ok(saved);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DeactivateUserAsync(UserId userId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
            await GuardUserChangeAsync("desactivar usuarios", userId, null, null, removal: true, ct).ConfigureAwait(false)
                ?? await CommandGuard.DelegateAsync(() => _users.DeactivateAsync(userId, ct)).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<CommandResult> DeleteUserAsync(UserId userId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await GuardUserChangeAsync("eliminar usuarios", userId, null, null, removal: true, ct).ConfigureAwait(false)
            ?? await _factory.WriteAsync(async (db, token) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId.Value, token).ConfigureAwait(false);
            if (user is null) return CommandResult.NotFound("El usuario no existe.", userId.Value);
            if (user.Role == UserRole.Owner && user.Active
                && await db.Users.CountAsync(u => u.Role == UserRole.Owner && u.Active, token).ConfigureAwait(false) == 1)
            {
                return CommandResult.Fail(CommandErrorCode.InUse, "No se puede borrar al único propietario activo de la organización.", user.Id);
            }
            db.Users.Remove(user); // la actividad conserva UserName (FK a NULL)
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.User, "Usuario eliminado", user.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    /// <inheritdoc />
    public Task<CommandResult<RoleDto>> UpdateRoleAsync(UserRole role, Permission defaults, string? displayName = null, bool applyToExistingUsers = false, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await GuardUserChangeAsync<RoleDto>("cambiar los permisos de los roles", null, role, defaults, removal: false, ct).ConfigureAwait(false)
            ?? await _factory.WriteAsync(async (db, token) =>
        {
            if (role == UserRole.Owner && !defaults.HasFlag(Permission.ManageUsers))
                return CommandGuard.Invalid<RoleDto>("El rol Propietario debe conservar el permiso de gestionar usuarios.");
            var entity = await db.Roles.FirstOrDefaultAsync(r => r.Role == role, token).ConfigureAwait(false);
            if (entity is null)
            {
                entity = new RoleEntity { Id = Guid.NewGuid(), Role = role, DisplayName = role.ToString() };
                db.Roles.Add(entity);
            }
            entity.DefaultPermissions = defaults;
            if (CommandGuard.Clean(displayName) is { } name) entity.DisplayName = name;
            var affected = 0;
            if (applyToExistingUsers)
            {
                foreach (var u in await db.Users.Where(u => u.Role == role).ToListAsync(token).ConfigureAwait(false))
                {
                    u.Permissions = defaults;
                    affected++;
                }
            }
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User,
                $"Permisos por defecto del rol actualizados: {defaults}{(applyToExistingUsers ? $" · aplicados a {affected} usuario(s)" : string.Empty)}",
                entity.DisplayName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult<RoleDto>.Ok(new RoleDto(new RoleId(entity.Id), entity.Role, entity.DisplayName, entity.DefaultPermissions));
        }, ct));

    /// <summary>
    /// Gestión de usuarios y roles: requiere <see cref="Permission.ManageUsers"/> sobre la organización y, para quien no
    /// es propietario, además no tocar propietarios ni conceder permisos que no tiene; nadie puede desactivarse ni
    /// borrarse a sí mismo con la sesión abierta.
    /// </summary>
    private async Task<CommandResult?> GuardUserChangeAsync(string action, UserId? targetUserId, UserRole? newRole, Permission? newPermissions, bool removal, CancellationToken ct)
    {
        if (await _gate.CheckAsync(Permission.ManageUsers, action, ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
            return denied;
        if (!_gate.Enforced || await _gate.CurrentUserAsync(ct).ConfigureAwait(false) is not { } me) return null;

        if (removal && targetUserId is { } self && self == me.Id)
            return CommandResult.Fail(PermissionErrorCode.Forbidden, $"Permiso denegado: no puedes {action} sobre tu propio usuario con la sesión abierta. Cierra sesión o entra con otro administrador.", self.Value);
        if (me.Role == UserRole.Owner) return null;

        UserRole? currentRole = null;
        if (targetUserId is { } id)
        {
            currentRole = await _factory.ReadAsync((db, token) => db.Users.AsNoTracking().Where(u => u.Id == id.Value)
                .Select(u => (UserRole?)u.Role).FirstOrDefaultAsync(token), ct).ConfigureAwait(false);
        }
        if (currentRole == UserRole.Owner || newRole == UserRole.Owner)
            return CommandResult.Fail(PermissionErrorCode.Forbidden, $"Permiso denegado: no puedes {action}. Solo un propietario puede gestionar a los propietarios.", targetUserId?.Value);
        if (newPermissions is { } granted && (granted & ~me.Permissions) is var extra && extra != Permission.None)
            return CommandResult.Fail(PermissionErrorCode.Forbidden, $"Permiso denegado: no puedes conceder permisos que tú no tienes ({extra}).", targetUserId?.Value);
        return null;
    }

    private async Task<CommandResult<T>?> GuardUserChangeAsync<T>(string action, UserId? targetUserId, UserRole? newRole, Permission? newPermissions, bool removal, CancellationToken ct)
        => await GuardUserChangeAsync(action, targetUserId, newRole, newPermissions, removal, ct).ConfigureAwait(false) is { } failure
            ? CommandResult<T>.FromFailure(failure)
            : null;

    // =================================================================================================
    // Configuración
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<MapSettingsDto>> SaveMapSettingsAsync(MapSettingsDto settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.DefaultZoom is < 0 or > 22) return Task.FromResult(CommandGuard.Invalid<MapSettingsDto>("El zoom por defecto debe estar entre 0 y 22."));
        if (settings.DefaultCenter.Lat is < -90 or > 90 || settings.DefaultCenter.Lon is < -180 or > 180)
            return Task.FromResult(CommandGuard.Invalid<MapSettingsDto>("El centro del mapa no es válido."));
        // UX · ORC-235: misma validación segura que la vista y el servicio SQLite (plantilla XYZ, URL http/https sin
        // credenciales ni HTML, atribución en texto plano).
        if (MapTileTemplateValidator.Normalize(settings, out var errorKey) is not { } normalized)
            return Task.FromResult(CommandGuard.Invalid<MapSettingsDto>(MapTileTemplateValidator.DescribeError(errorKey)));
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<MapSettingsDto>(Permission.ManageUsers, "cambiar la configuración del mapa", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            await _settings.SaveMapSettingsAsync(normalized, ct).ConfigureAwait(false);
            return CommandResult<MapSettingsDto>.Ok(normalized);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> SetThemeAsync(string theme, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            // El tema es una preferencia de presentación: basta con tener sesión (solo flags de lectura).
            if (await _gate.CheckAsync(Permission.View, "cambiar el tema", ct).ConfigureAwait(false) is { } denied)
                return denied;
            var match = Themes.FirstOrDefault(t => string.Equals(t, theme?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null) return CommandResult.Fail(CommandErrorCode.InvalidInput, $"Tema no admitido. Usa {string.Join(", ", Themes)}.");
            return await _factory.WriteAsync(async (db, token) =>
            {
                var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Id == AppSettingsEntity.SingletonId, token).ConfigureAwait(false);
                if (s is null)
                {
                    var defaults = SqliteAppSettingsService.DefaultMapSettings;
                    s = new AppSettingsEntity
                    {
                        MapProvider = defaults.Provider,
                        MapStyleUrl = defaults.StyleUrl,
                        MapTileUrlTemplate = defaults.TileUrlTemplate,
                        MapAttribution = defaults.Attribution,
                        MapCenterLatitude = defaults.DefaultCenter.Lat,
                        MapCenterLongitude = defaults.DefaultCenter.Lon,
                        MapDefaultZoom = defaults.DefaultZoom,
                    };
                    db.AppSettings.Add(s);
                }
                if (s.Theme == match && db.Entry(s).State != EntityState.Added) return CommandResult.Ok();
                s.Theme = match;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings, $"Tema: {match}", "Configuración · Apariencia y mapa", ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
        });
}
