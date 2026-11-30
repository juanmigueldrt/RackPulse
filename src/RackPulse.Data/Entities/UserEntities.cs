using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.Data.Entities;

/// <summary>Rol con sus permisos por defecto.</summary>
public class RoleEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="RoleId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Rol (único).</summary>
    public UserRole Role { get; set; }

    /// <summary>Nombre visible.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Permisos por defecto (flags).</summary>
    public Permission DefaultPermissions { get; set; }
}

/// <summary>Usuario de la organización.</summary>
public class UserEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="UserId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Nombre completo.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Correo (único).</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Rol.</summary>
    public UserRole Role { get; set; }

    /// <summary>Permisos efectivos (flags).</summary>
    public Permission Permissions { get; set; }

    /// <summary>Activo.</summary>
    public bool Active { get; set; }

    /// <summary>Último acceso, o nulo.</summary>
    public DateTimeOffset? LastSeen { get; set; }

    /// <summary>Ámbito legible, o nulo (se mantiene junto a <see cref="ScopeLevel"/> para las vistas existentes).</summary>
    public string? Scope { get; set; }

    /// <summary>
    /// Hash local de la contraseña (<c>PBKDF2-SHA256$iteraciones$sal$hash</c>), o nulo si no puede iniciar sesión con
    /// contraseña (P1 · ORC-210).
    /// </summary>
    public string? PasswordHash { get; set; }

    /// <summary>Nivel del ámbito estructurado.</summary>
    public ScopeLevel ScopeLevel { get; set; } = ScopeLevel.Global;

    /// <summary>Recurso raíz del ámbito (local, planta, habitación, rack o equipo), o nulo si es global.</summary>
    public Guid? ScopeResourceId { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }

    /// <summary>Idioma preferido («es-ES», «en-US»), o nulo = «es-ES» (P3 · ORC-222; ver <c>SupportedLanguages</c>).</summary>
    public string? PreferredLanguage { get; set; }
}
