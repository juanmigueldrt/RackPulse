using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Organización (tenant) (P3 · ORC-229).</summary>
public class OrganizationEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="OrganizationId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Nombre (único).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Slug (único, <c>[a-z0-9-]</c>).</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>Descripción, o nulo.</summary>
    public string? Description { get; set; }

    /// <summary>Organización por defecto (como mucho una: índice único filtrado).</summary>
    public bool IsDefault { get; set; }

    /// <summary>Alta (UTC).</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>Última modificación (UTC).</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>Sitios.</summary>
    public List<SiteEntity> Sites { get; set; } = new();
}

/// <summary>Invitación de usuario con caducidad de 7 días (P3 · ORC-225).</summary>
public class UserInvitationEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="UserInvitationId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Correo invitado (minúsculas).</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Nombre sugerido, o nulo.</summary>
    public string? Name { get; set; }

    /// <summary>Rol que recibirá.</summary>
    public UserRole Role { get; set; }

    /// <summary>Organización, o nulo (global).</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Token secreto (único, Base64Url de 32 bytes aleatorios).</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>Usuario que invitó, o nulo.</summary>
    public Guid? InvitedByUserId { get; set; }

    /// <summary>Correo de quien invitó (copiado, sobrevive al borrado del usuario), o nulo.</summary>
    public string? InvitedByEmail { get; set; }

    /// <summary>Alta (UTC).</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>Caducidad (UTC) = último envío + 7 días.</summary>
    public DateTimeOffset ExpiresAtUtc { get; set; }

    /// <summary>Aceptación (UTC), o nulo.</summary>
    public DateTimeOffset? AcceptedAtUtc { get; set; }

    /// <summary>Revocación (UTC), o nulo.</summary>
    public DateTimeOffset? RevokedAtUtc { get; set; }

    /// <summary>Veces reenviada.</summary>
    public int ResentCount { get; set; }

    /// <summary>Último envío (UTC).</summary>
    public DateTimeOffset LastSentAtUtc { get; set; }

    /// <summary>Usuario creado al aceptar, o nulo.</summary>
    public Guid? AcceptedUserId { get; set; }

    /// <summary>Organización.</summary>
    public OrganizationEntity? Organization { get; set; }

    /// <summary>Usuario que invitó.</summary>
    public UserEntity? InvitedBy { get; set; }
}

/// <summary>Regla del esquema de nombres (P3 · ORC-224).</summary>
public class NamingSchemeRuleEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="NamingSchemeRuleId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Organización, o nulo = regla global.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>Categoría (<c>NamingCategory</c>: «Device.Switch», «Endpoint.Pc», «Rack», «Outlet»…).</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Nombre visible.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Prefijo.</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>Separador (puede ser vacío).</summary>
    public string Separator { get; set; } = "-";

    /// <summary>Dígitos mínimos del contador.</summary>
    public int ZeroPadding { get; set; } = 2;

    /// <summary>Primer valor del contador.</summary>
    public int StartIndex { get; set; } = 1;

    /// <summary>Patrón con tokens, o nulo para el de la categoría.</summary>
    public string? Pattern { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }

    /// <summary>Última modificación (UTC).</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>Organización.</summary>
    public OrganizationEntity? Organization { get; set; }
}
