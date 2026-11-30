using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="IUserDirectoryService"/> sobre SQLite: usuarios, roles y permisos.</summary>
public sealed class SqliteUserDirectoryService : IUserDirectoryService
{
    private const Permission AllPermissions = Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks
        | Permission.ManageUsers | Permission.ManageBilling | Permission.ImportExport;

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteUserDirectoryService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<UserDto>> GetUsersAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<UserDto>>(async (db, token) =>
        {
            var users = await db.Users.OrderBy(u => u.SortOrder).ToListAsync(token).ConfigureAwait(false);
            return users.Select(ToDto).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<RoleDto>>(async (db, token) =>
        {
            var roles = await db.Roles.ToListAsync(token).ConfigureAwait(false);
            return roles.OrderBy(r => r.Role).Select(r => new RoleDto(new RoleId(r.Id), r.Role, r.DisplayName, r.DefaultPermissions)).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<UserDto> InviteAsync(UserDto user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(user.Name) || !user.Email.Contains('@', StringComparison.Ordinal))
        {
            throw new ArgumentException("El usuario necesita nombre y un correo válido.", nameof(user));
        }
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.ManageUsers, "invitar usuarios", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var emails = await db.Users.Select(u => u.Email).ToListAsync(token).ConfigureAwait(false);
            if (emails.Any(e => string.Equals(e, user.Email, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Ya existe un usuario con el correo {user.Email}.");
            }
            var defaults = await db.Roles.Where(r => r.Role == user.Role).Select(r => (Permission?)r.DefaultPermissions)
                .FirstOrDefaultAsync(token).ConfigureAwait(false) ?? DefaultsFor(user.Role);
            var saved = user with
            {
                Id = user.Id.Value == Guid.Empty ? new UserId(Guid.NewGuid()) : user.Id,
                Permissions = user.Permissions == Permission.None ? defaults : user.Permissions,
            };
            var order = await db.Users.Select(u => (int?)u.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
            var entity = new UserEntity { Id = saved.Id.Value, SortOrder = order + 1 };
            Apply(entity, saved);
            db.Users.Add(entity);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User, $"Usuario invitado como {RoleName(saved.Role)}", saved.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return saved;
        }, ct);
    }

    /// <inheritdoc />
    public Task UpdateUserAsync(UserDto user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.ManageUsers, "editar usuarios", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var entity = await db.Users.FirstOrDefaultAsync(u => u.Id == user.Id.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe el usuario.");
            var beforeRole = entity.Role;
            if (beforeRole == UserRole.Owner && (user.Role != UserRole.Owner || !user.Active)
                && await db.Users.CountAsync(u => u.Role == UserRole.Owner && u.Active, token).ConfigureAwait(false) == 1)
            {
                throw new InvalidOperationException("La organización debe conservar al menos un propietario activo.");
            }
            Apply(entity, user);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User,
                beforeRole != user.Role ? $"Rol cambiado: {RoleName(beforeRole)} → {RoleName(user.Role)}" : "Usuario y permisos editados", user.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task DeactivateAsync(UserId userId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.ManageUsers, "desactivar usuarios", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var entity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe el usuario.");
            if (!entity.Active) return;
            if (entity.Role == UserRole.Owner && await db.Users.CountAsync(u => u.Role == UserRole.Owner && u.Active, token).ConfigureAwait(false) == 1)
            {
                throw new InvalidOperationException("No se puede desactivar al único propietario activo.");
            }
            entity.Active = false;
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.User, "Usuario desactivado", entity.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    private static void Apply(UserEntity entity, UserDto user)
    {
        entity.Name = user.Name;
        entity.Email = user.Email;
        entity.Role = user.Role;
        entity.Permissions = user.Permissions;
        entity.Active = user.Active;
        entity.LastSeen = user.LastSeen;
        entity.Scope = user.Scope;
        // P1 · ORC-210: nulo = conservar el ámbito estructurado actual (las vistas antiguas no lo envían).
        if (user.ScopeLevel is { } level)
        {
            entity.ScopeLevel = level;
            entity.ScopeResourceId = level is ScopeLevel.Global or ScopeLevel.Organization ? null : user.ScopeResourceId;
        }

        // P3 · ORC-222: nulo = conservar el idioma preferido actual; cualquier valor se normaliza a uno soportado.
        if (!string.IsNullOrWhiteSpace(user.PreferredLanguage))
        {
            entity.PreferredLanguage = RackPulse.Contracts.Localization.SupportedLanguages.Normalize(user.PreferredLanguage);
        }
    }

    /// <summary>Usuario → DTO (con el ámbito estructurado siempre informado).</summary>
    internal static UserDto ToDto(UserEntity u)
        => new(new UserId(u.Id), u.Name, u.Email, u.Role, u.Permissions, u.Active, u.LastSeen, u.Scope, u.ScopeLevel, u.ScopeResourceId,
            u.PreferredLanguage is null ? null : RackPulse.Contracts.Localization.SupportedLanguages.Normalize(u.PreferredLanguage));

    /// <summary>Permisos por defecto de un rol si la tabla Roles no lo tiene (mismos que la Fase 1).</summary>
    private static Permission DefaultsFor(UserRole role) => role switch
    {
        UserRole.Owner => AllPermissions,
        UserRole.Admin => AllPermissions & ~Permission.ManageBilling,
        UserRole.Technician => Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks,
        _ => Permission.View,
    };

    private static string RoleName(UserRole role) => role switch
    {
        UserRole.Owner => "Propietario",
        UserRole.Admin => "Administrador",
        UserRole.Technician => "Técnico",
        _ => "Lector",
    };
}
