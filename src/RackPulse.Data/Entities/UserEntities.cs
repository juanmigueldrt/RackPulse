using RackPulse.Contracts;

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

    /// <summary>Ámbito legible, o nulo.</summary>
    public string? Scope { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }
}
