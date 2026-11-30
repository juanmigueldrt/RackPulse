namespace RackPulse.Contracts.Dtos;

/// <summary>Usuario de la organización.</summary>
/// <param name="Id">Identificador del usuario.</param>
/// <param name="Name">Nombre completo.</param>
/// <param name="Email">Correo electrónico.</param>
/// <param name="Role">Rol.</param>
/// <param name="Permissions">Permisos efectivos.</param>
/// <param name="Active">Indica si está activo.</param>
/// <param name="LastSeen">Último acceso, o nulo.</param>
/// <param name="Scope">Ámbito legible de acceso, o nulo.</param>
/// <param name="ScopeLevel">
/// Nivel del ámbito estructurado (P1 · ORC-210). Al guardar, nulo = conservar el actual; al leer de SQLite siempre viene informado.
/// </param>
/// <param name="ScopeResourceId">Recurso raíz del ámbito (local, planta, habitación, rack o equipo), o nulo si es global.</param>
/// <param name="PreferredLanguage">
/// Idioma preferido del perfil (P3 · ORC-222, «es-ES» / «en-US»), o nulo = <c>SupportedLanguages.Default</c>.
/// Al guardar con <c>UpdateUserAsync</c>, nulo = conservar el actual.
/// </param>
public sealed record UserDto(
    UserId Id,
    string Name,
    string Email,
    UserRole Role,
    Permission Permissions,
    bool Active,
    DateTimeOffset? LastSeen,
    string? Scope = null,
    Security.ScopeLevel? ScopeLevel = null,
    Guid? ScopeResourceId = null,
    string? PreferredLanguage = null);

/// <summary>Rol con sus permisos por defecto.</summary>
/// <param name="Id">Identificador del rol.</param>
/// <param name="Role">Rol.</param>
/// <param name="DisplayName">Nombre visible.</param>
/// <param name="Defaults">Permisos por defecto.</param>
public sealed record RoleDto(
    RoleId Id,
    UserRole Role,
    string DisplayName,
    Permission Defaults);
