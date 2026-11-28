using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Directorio de usuarios, roles y permisos.</summary>
public interface IUserDirectoryService
{
    /// <summary>Obtiene todos los usuarios.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de usuarios.</returns>
    Task<IReadOnlyList<UserDto>> GetUsersAsync(CancellationToken ct = default);

    /// <summary>Obtiene los roles con sus permisos por defecto.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de roles.</returns>
    Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct = default);

    /// <summary>Invita a un usuario nuevo. Si el identificador está vacío se asigna uno.</summary>
    /// <param name="user">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario creado.</returns>
    Task<UserDto> InviteAsync(UserDto user, CancellationToken ct = default);

    /// <summary>Actualiza un usuario existente.</summary>
    /// <param name="user">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task UpdateUserAsync(UserDto user, CancellationToken ct = default);

    /// <summary>Desactiva un usuario.</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task DeactivateAsync(UserId userId, CancellationToken ct = default);
}
