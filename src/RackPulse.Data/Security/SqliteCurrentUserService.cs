using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Security;

/// <summary>
/// <see cref="ICurrentUserService"/> sobre SQLite (P1 · ORC-210). Singleton: guarda la sesión en memoria (no se persiste
/// entre arranques). <c>InitializeRackPulseDatabaseAsync</c> llama a <see cref="EnsureDefaultSessionAsync"/> tras migrar y
/// sembrar, así la app arranca siempre con el administrador por defecto y AutoVerify puede recorrer todas las páginas.
/// </summary>
public sealed class SqliteCurrentUserService : ICurrentUserService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly object _gate = new();
    private UserDto? _current;
    private bool _explicitlySignedOut;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public SqliteCurrentUserService(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public UserDto? CurrentUser
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    /// <inheritdoc />
    public bool IsAuthenticated => CurrentUser is not null;

    /// <inheritdoc />
    public bool IsExplicitlySignedOut
    {
        get
        {
            lock (_gate) return _explicitlySignedOut && _current is null;
        }
    }

    /// <inheritdoc />
    public event EventHandler<CurrentUserChangedEventArgs>? CurrentUserChanged;

    /// <inheritdoc />
    public async Task<UserDto?> EnsureDefaultSessionAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_current is not null) return _current;
            if (_explicitlySignedOut) return null; // cierre de sesión explícito: no se reabre la sesión por defecto
        }
        var user = await _factory.ReadAsync(async (db, token) =>
        {
            var active = await db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.SortOrder).ToListAsync(token).ConfigureAwait(false);
            // Primero el usuario que firma la Actividad de la demo, luego cualquier administrador, luego el propietario.
            return active.FirstOrDefault(u => u.Name == ActivityRecorder.ActingUserName && u.Role is UserRole.Admin or UserRole.Owner)
                ?? active.FirstOrDefault(u => u.Role == UserRole.Admin)
                ?? active.FirstOrDefault(u => u.Role == UserRole.Owner);
        }, ct).ConfigureAwait(false);
        if (user is null) return null;
        var dto = SqliteUserDirectoryService.ToDto(user);
        UserDto? previous;
        lock (_gate)
        {
            if (_current is not null) return _current;
            if (_explicitlySignedOut) return null; // SignOutAsync concurrente
            previous = _current;
            _current = dto;
        }
        Raise(previous, dto);
        return dto;
    }

    /// <inheritdoc />
    public Task<CommandResult<UserDto>> SignInAsync(string emailOrName, string password, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var login = CommandGuard.Clean(emailOrName);
            if (login is null || string.IsNullOrEmpty(password))
                return CommandGuard.Required<UserDto>("El usuario y la contraseña");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var users = await db.Users.ToListAsync(token).ConfigureAwait(false);
                var user = users.FirstOrDefault(u => string.Equals(u.Email, login, StringComparison.OrdinalIgnoreCase))
                    ?? users.FirstOrDefault(u => string.Equals(u.Name, login, StringComparison.OrdinalIgnoreCase))
                    ?? users.FirstOrDefault(u => string.Equals(Alias(u.Email), login, StringComparison.OrdinalIgnoreCase));
                if (user is null || !user.Active || !LocalPasswordHasher.Verify(password, user.PasswordHash))
                    return CommandGuard.Invalid<UserDto>("Usuario o contraseña incorrectos.");
                user.LastSeen = DateTimeOffset.Now;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User, "Inicio de sesión", user.Name, user.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<UserDto>.Ok(SqliteUserDirectoryService.ToDto(user));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) SetCurrent(result.Value!);
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<UserDto>> SwitchUserAsync(UserId userId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId.Value, token).ConfigureAwait(false);
                if (user is null) return CommandResult<UserDto>.NotFound("El usuario no existe.", userId.Value);
                if (!user.Active) return CommandGuard.Invalid<UserDto>($"El usuario '{user.Name}' está desactivado.", user.Id);
                user.LastSeen = DateTimeOffset.Now;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User, "Cambio de usuario", user.Name, user.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<UserDto>.Ok(SqliteUserDirectoryService.ToDto(user));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) SetCurrent(result.Value!);
            return result;
        });

    /// <inheritdoc />
    public Task SignOutAsync(CancellationToken ct = default)
    {
        UserDto? previous;
        lock (_gate)
        {
            previous = _current;
            _current = null;
            _explicitlySignedOut = true;
        }
        if (previous is not null) Raise(previous, null);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<UserDto>> GetAvailableUsersAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<UserDto>>(async (db, token) =>
        {
            var users = await db.Users.AsNoTracking().Where(u => u.Active).OrderBy(u => u.SortOrder).ToListAsync(token).ConfigureAwait(false);
            return users.Select(SqliteUserDirectoryService.ToDto).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<CommandResult> SetPasswordAsync(UserId userId, string newPassword, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 4)
                return CommandResult.Fail(CommandErrorCode.InvalidInput, "La contraseña debe tener al menos 4 caracteres.", userId.Value);
            var hash = LocalPasswordHasher.Hash(newPassword);
            return await _factory.WriteAsync(async (db, token) =>
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId.Value, token).ConfigureAwait(false);
                if (user is null) return CommandResult.NotFound("El usuario no existe.", userId.Value);
                var denied = await CheckPasswordPermissionAsync(db, user, token).ConfigureAwait(false);
                if (denied is not null) return denied;
                user.PasswordHash = hash;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User, "Contraseña cambiada", user.Name, CurrentUser?.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
        });

    /// <summary>
    /// Regla de permisos de <see cref="SetPasswordAsync"/>: el propio usuario puede cambiar su contraseña; el propietario
    /// cualquiera; un administrador con <see cref="Permission.ManageUsers"/> de ámbito organización/global la de cualquiera
    /// salvo la de un propietario. Sin usuarios activos (base vacía) no hay restricción.
    /// </summary>
    private async Task<CommandResult?> CheckPasswordPermissionAsync(RackPulseDbContext db, UserEntity target, CancellationToken ct)
    {
        var actor = CurrentUser;
        if (actor is null)
        {
            var anyActive = await db.Users.AnyAsync(u => u.Active, ct).ConfigureAwait(false);
            return anyActive
                ? CommandResult.Fail(PermissionErrorCode.NotAuthenticated, "Permiso denegado: no puedes cambiar la contraseña. No hay ninguna sesión abierta.", target.Id)
                : null;
        }
        if (actor.Id.Value == target.Id || actor.Role == UserRole.Owner) return null;
        var level = actor.ScopeLevel ?? ScopeLevel.Global;
        var canManage = actor.Active
            && (actor.Permissions & Permission.ManageUsers) == Permission.ManageUsers
            && level is ScopeLevel.Global or ScopeLevel.Organization;
        if (!canManage)
            return CommandResult.Fail(PermissionErrorCode.Forbidden, $"Permiso denegado: no puedes cambiar la contraseña de '{target.Name}'. '{actor.Name}' no puede gestionar usuarios.", target.Id);
        if (target.Role == UserRole.Owner)
            return CommandResult.Fail(PermissionErrorCode.Forbidden, $"Permiso denegado: solo el propietario puede cambiar su contraseña.", target.Id);
        return null;
    }

    /// <summary>Alias de inicio de sesión: parte local del correo.</summary>
    /// <param name="email">Correo.</param>
    /// <returns>El alias.</returns>
    internal static string Alias(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? email[..at] : email;
    }

    private void SetCurrent(UserDto user)
    {
        UserDto? previous;
        lock (_gate)
        {
            previous = _current;
            _current = user;
            _explicitlySignedOut = false;
        }
        Raise(previous, user);
    }

    private void Raise(UserDto? previous, UserDto? current)
        => CurrentUserChanged?.Invoke(this, new CurrentUserChangedEventArgs(previous, current));
}
