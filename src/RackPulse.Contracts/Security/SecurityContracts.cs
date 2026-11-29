using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Security;

// Sesión local y permisos en cascada (P1 · ORC-210).
// Cascada hacia abajo: Global/Organization → Site → Floor → Room → Rack → Device. Un usuario con ámbito en un nivel
// tiene sus permisos sobre ese recurso y todo lo que cuelga de él; nunca sobre sus padres ni sobre hermanos.

/// <summary>Nivel del ámbito estructurado de un usuario.</summary>
public enum ScopeLevel
{
    /// <summary>Sin restricción (toda la organización).</summary>
    Global,

    /// <summary>Toda la organización (equivalente a Global en una instalación de una sola organización).</summary>
    Organization,

    /// <summary>Un local y todo su contenido.</summary>
    Site,

    /// <summary>Una planta y todo su contenido.</summary>
    Floor,

    /// <summary>Una habitación y lo que contiene (racks, rosetas, equipos finales).</summary>
    Room,

    /// <summary>Un rack y sus equipos y puertos.</summary>
    Rack,

    /// <summary>Un equipo y sus puertos.</summary>
    Device
}

/// <summary>Tipo de recurso sobre el que se comprueba un permiso.</summary>
public enum ResourceScopeKind
{
    /// <summary>La organización completa (acciones globales: crear locales, usuarios…).</summary>
    Organization,

    /// <summary>Local.</summary>
    Site,

    /// <summary>Planta.</summary>
    Floor,

    /// <summary>Habitación.</summary>
    Room,

    /// <summary>Rack.</summary>
    Rack,

    /// <summary>Equipo montado.</summary>
    Device,

    /// <summary>Puerto (cuelga de su equipo).</summary>
    Port,

    /// <summary>Roseta (cuelga de su habitación/planta).</summary>
    Outlet,

    /// <summary>Equipo final (cuelga de la roseta a la que está conectado).</summary>
    Endpoint
}

/// <summary>Recurso objetivo de una comprobación de permisos.</summary>
/// <param name="Kind">Tipo de recurso.</param>
/// <param name="Id">Identificador (ignorado para <see cref="ResourceScopeKind.Organization"/>).</param>
public sealed record ResourceScopeTarget(ResourceScopeKind Kind, Guid Id)
{
    /// <summary>La organización completa.</summary>
    public static ResourceScopeTarget Organization { get; } = new(ResourceScopeKind.Organization, Guid.Empty);

    /// <summary>Local.</summary>
    public static ResourceScopeTarget Of(SiteId id) => new(ResourceScopeKind.Site, id.Value);

    /// <summary>Planta.</summary>
    public static ResourceScopeTarget Of(FloorId id) => new(ResourceScopeKind.Floor, id.Value);

    /// <summary>Habitación.</summary>
    public static ResourceScopeTarget Of(RoomId id) => new(ResourceScopeKind.Room, id.Value);

    /// <summary>Rack.</summary>
    public static ResourceScopeTarget Of(RackId id) => new(ResourceScopeKind.Rack, id.Value);

    /// <summary>Equipo.</summary>
    public static ResourceScopeTarget Of(DeviceId id) => new(ResourceScopeKind.Device, id.Value);

    /// <summary>Puerto.</summary>
    public static ResourceScopeTarget Of(PortId id) => new(ResourceScopeKind.Port, id.Value);

    /// <summary>Roseta.</summary>
    public static ResourceScopeTarget Of(OutletId id) => new(ResourceScopeKind.Outlet, id.Value);

    /// <summary>Equipo final.</summary>
    public static ResourceScopeTarget Of(EndpointId id) => new(ResourceScopeKind.Endpoint, id.Value);
}

/// <summary>Argumentos de <see cref="ICurrentUserService.CurrentUserChanged"/>.</summary>
public sealed class CurrentUserChangedEventArgs : EventArgs
{
    /// <summary>Crea los argumentos.</summary>
    /// <param name="previous">Usuario anterior, o nulo.</param>
    /// <param name="current">Usuario actual, o nulo si se cerró sesión.</param>
    public CurrentUserChangedEventArgs(UserDto? previous, UserDto? current)
    {
        Previous = previous;
        Current = current;
    }

    /// <summary>Usuario anterior, o nulo.</summary>
    public UserDto? Previous { get; }

    /// <summary>Usuario actual, o nulo si se cerró sesión.</summary>
    public UserDto? Current { get; }
}

/// <summary>
/// Sesión local de la app. Al arrancar (<c>InitializeRackPulseDatabase</c>) se abre automáticamente con el administrador
/// por defecto para que la app (y AutoVerify) nunca quede bloqueada en un muro de login; el usuario puede cerrar sesión,
/// entrar con otro usuario o cambiar de rol en cualquier momento.
/// </summary>
public interface ICurrentUserService
{
    /// <summary>Usuario con la sesión abierta, o nulo.</summary>
    UserDto? CurrentUser { get; }

    /// <summary>Indica si hay sesión abierta.</summary>
    bool IsAuthenticated { get; }

    /// <summary>Se lanza al iniciar/cerrar sesión o cambiar de usuario (puede llegar desde cualquier hilo).</summary>
    event EventHandler<CurrentUserChangedEventArgs>? CurrentUserChanged;

    /// <summary>
    /// Indica si la sesión se cerró explícitamente con <see cref="SignOutAsync"/> (y no se ha vuelto a abrir con
    /// <see cref="SignInAsync"/> o <see cref="SwitchUserAsync"/>). Mientras sea verdadero <see cref="EnsureDefaultSessionAsync"/>
    /// no reabre la sesión por defecto.
    /// </summary>
    bool IsExplicitlySignedOut { get; }

    /// <summary>
    /// Abre la sesión por defecto (primer administrador activo; si no hay, el propietario) si no hay ninguna abierta y la
    /// sesión no se cerró explícitamente (<see cref="IsExplicitlySignedOut"/>).
    /// </summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario de la sesión, o nulo si no hay usuarios activos o la sesión se cerró explícitamente.</returns>
    Task<UserDto?> EnsureDefaultSessionAsync(CancellationToken ct = default);

    /// <summary>Inicia sesión validando la contraseña local (PBKDF2).</summary>
    /// <param name="emailOrName">Correo, nombre completo o alias (parte local del correo).</param>
    /// <param name="password">Contraseña.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario autenticado, o fallo con <see cref="CommandErrorCode.InvalidInput"/>.</returns>
    Task<CommandResult<UserDto>> SignInAsync(string emailOrName, string password, CancellationToken ct = default);

    /// <summary>Cambio rápido de usuario sin contraseña (selector de rol de la demo).</summary>
    /// <param name="userId">Usuario activo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario de la nueva sesión.</returns>
    Task<CommandResult<UserDto>> SwitchUserAsync(UserId userId, CancellationToken ct = default);

    /// <summary>Cierra la sesión actual.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task SignOutAsync(CancellationToken ct = default);

    /// <summary>Usuarios activos que pueden iniciar sesión.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Usuarios activos en orden de presentación.</returns>
    Task<IReadOnlyList<UserDto>> GetAvailableUsersAsync(CancellationToken ct = default);

    /// <summary>Cambia la contraseña local de un usuario (mínimo 4 caracteres).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="newPassword">Nueva contraseña.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> SetPasswordAsync(UserId userId, string newPassword, CancellationToken ct = default);
}

/// <summary>Evaluación de permisos del usuario actual con cascada por la jerarquía real de SQLite.</summary>
public interface IPermissionService
{
    /// <summary>
    /// Indica si el usuario actual tiene todos los permisos de <paramref name="required"/> sobre <paramref name="target"/>.
    /// Sin objetivo solo se comprueban los flags; con objetivo, además, que el recurso cuelgue de su ámbito.
    /// Sin sesión o con el usuario inactivo devuelve falso; el rol <see cref="UserRole.Owner"/> siempre puede.
    /// </summary>
    /// <param name="required">Permisos requeridos (todos).</param>
    /// <param name="target">Recurso, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si puede.</returns>
    Task<bool> CanAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default);

    /// <summary>Como <see cref="CanAsync"/> pero devuelve un fallo legible (<see cref="PermissionErrorCode.Forbidden"/>).</summary>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="target">Recurso, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Éxito o fallo con el motivo.</returns>
    Task<CommandResult> EnsureAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default);

    /// <summary>Cadena de ancestros del recurso, del propio recurso hacia arriba (Device → Rack → Room → Floor → Site).</summary>
    /// <param name="target">Recurso.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Ancestros incluido el propio recurso; vacío si no existe.</returns>
    Task<IReadOnlyList<ResourceScopeTarget>> ResolveAncestryAsync(ResourceScopeTarget target, CancellationToken ct = default);
}

/// <summary>Códigos de error de permisos.</summary>
public static class PermissionErrorCode
{
    /// <summary>El usuario no tiene el permiso o el recurso está fuera de su ámbito.</summary>
    public const string Forbidden = nameof(Forbidden);

    /// <summary>No hay sesión abierta.</summary>
    public const string NotAuthenticated = nameof(NotAuthenticated);
}
