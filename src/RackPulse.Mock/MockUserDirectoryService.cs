using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Directorio de usuarios y roles en memoria. Cada cambio queda en Actividad.</summary>
public sealed class MockUserDirectoryService : IUserDirectoryService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockUserDirectoryService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<UserDto>> GetUsersAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<UserDto>>(_store.Users.ToArray());
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<RoleDto>>(_store.Roles.ToArray());
        }
    }

    /// <inheritdoc />
    public Task<UserDto> InviteAsync(UserDto user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(user.Name) || !user.Email.Contains('@', StringComparison.Ordinal))
        {
            throw new ArgumentException("El usuario necesita nombre y un correo válido.", nameof(user));
        }
        lock (_store.Gate)
        {
            if (_store.Users.Any(u => string.Equals(u.Email, user.Email, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"Ya existe un usuario con el correo {user.Email}.");
            }
            var saved = user with
            {
                Id = user.Id.Value == Guid.Empty ? new UserId(Guid.NewGuid()) : user.Id,
                Permissions = user.Permissions == Permission.None ? MockWorkspaceStore.DefaultsFor(user.Role) : user.Permissions,
            };
            _store.Users.Add(saved);
            _store.Log(ActivitySeverity.Info, ActivityCategory.User, $"Usuario invitado como {RoleName(saved.Role)}", saved.Name);
            return Task.FromResult(saved);
        }
    }

    /// <inheritdoc />
    public Task UpdateUserAsync(UserDto user, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_store.Gate)
        {
            var index = _store.Users.FindIndex(u => u.Id == user.Id);
            if (index < 0) throw new KeyNotFoundException("No existe el usuario.");
            var before = _store.Users[index];
            if (before.Role == UserRole.Owner && (user.Role != UserRole.Owner || !user.Active)
                && _store.Users.Count(u => u.Role == UserRole.Owner && u.Active) == 1)
            {
                throw new InvalidOperationException("La organización debe conservar al menos un propietario activo.");
            }
            _store.Users[index] = user;
            _store.Log(ActivitySeverity.Info, ActivityCategory.User,
                before.Role != user.Role ? $"Rol cambiado: {RoleName(before.Role)} → {RoleName(user.Role)}" : "Usuario y permisos editados", user.Name);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeactivateAsync(UserId userId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var index = _store.Users.FindIndex(u => u.Id == userId);
            if (index < 0) throw new KeyNotFoundException("No existe el usuario.");
            var user = _store.Users[index];
            if (!user.Active) return Task.CompletedTask;
            if (user.Role == UserRole.Owner && _store.Users.Count(u => u.Role == UserRole.Owner && u.Active) == 1)
            {
                throw new InvalidOperationException("No se puede desactivar al único propietario activo.");
            }
            _store.Users[index] = user with { Active = false };
            _store.Log(ActivitySeverity.Warning, ActivityCategory.User, "Usuario desactivado", user.Name);
        }
        return Task.CompletedTask;
    }

    private static string RoleName(UserRole role) => role switch
    {
        UserRole.Owner => "Propietario",
        UserRole.Admin => "Administrador",
        UserRole.Technician => "Técnico",
        _ => "Lector",
    };
}
