using System.Security.Cryptography;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Users;

// P3 · ORC-225 — Invitaciones reales de usuario: caducan a los 7 días y se pueden reenviar (renueva caducidad + token
// de envío). Tabla UserInvitations (P3SchemaUpdate): Token único indexado, FK SET NULL a Organizations y Users.
// Enlace: rackpulse://invite?token=<token> (InvitationLinks). La activación por protocolo existente
// (App.xaml.cs → ProtocolRegistration → DeepLinkRouter) solo entiende rackpulse://<tipo>/<guid>; ORC-225 debe enrutar
// el host «invite» con InvitationLinks.TryParseToken ANTES de RackPulseUriParser.

/// <summary>Estado de una invitación (derivado: no se persiste como columna).</summary>
public enum InvitationStatus
{
    /// <summary>Pendiente de aceptar y aún vigente.</summary>
    Pending,

    /// <summary>Aceptada (se creó o activó el usuario).</summary>
    Accepted,

    /// <summary>Caducada sin aceptar.</summary>
    Expired,

    /// <summary>Revocada por un administrador.</summary>
    Revoked
}

/// <summary>Invitación de usuario.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Email">Correo invitado (normalizado a minúsculas).</param>
/// <param name="Role">Rol que recibirá.</param>
/// <param name="OrganizationId">Organización, o nula (global).</param>
/// <param name="Token">Token secreto del enlace.</param>
/// <param name="InvitedByUserId">Usuario que invitó, o nulo.</param>
/// <param name="InvitedByEmail">Correo de quien invitó (copiado), o nulo.</param>
/// <param name="CreatedAtUtc">Alta (UTC).</param>
/// <param name="ExpiresAtUtc">Caducidad (UTC).</param>
/// <param name="AcceptedAtUtc">Aceptación (UTC), o nula.</param>
/// <param name="RevokedAtUtc">Revocación (UTC), o nula.</param>
/// <param name="ResentCount">Veces reenviada.</param>
/// <param name="LastSentAtUtc">Último envío (UTC).</param>
/// <param name="Status">Estado calculado con <see cref="InvitationRules.StatusOf"/>.</param>
/// <param name="Link">Enlace <c>rackpulse://invite?token=…</c>.</param>
public sealed record UserInvitationDto(
    UserInvitationId Id,
    string Email,
    UserRole Role,
    OrganizationId? OrganizationId,
    string Token,
    UserId? InvitedByUserId,
    string? InvitedByEmail,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? AcceptedAtUtc,
    DateTimeOffset? RevokedAtUtc,
    int ResentCount,
    DateTimeOffset LastSentAtUtc,
    InvitationStatus Status,
    string Link);

/// <summary>Alta de invitación.</summary>
/// <param name="Email">Correo (obligatorio; si ya hay un usuario activo con ese correo → <see cref="CommandErrorCode.Conflict"/>).</param>
/// <param name="Role">Rol.</param>
/// <param name="OrganizationId">Organización, o nula para la activa.</param>
/// <param name="Name">Nombre sugerido para el usuario, o nulo.</param>
public sealed record CreateInvitationRequest(string Email, UserRole Role, OrganizationId? OrganizationId = null, string? Name = null);

/// <summary>Aceptación de invitación.</summary>
/// <param name="Token">Token del enlace.</param>
/// <param name="Name">Nombre completo del nuevo usuario.</param>
/// <param name="Password">Contraseña local (se guarda con <c>LocalPasswordHasher</c>).</param>
/// <param name="PreferredLanguage">Idioma preferido (ORC-222), o nulo.</param>
public sealed record AcceptInvitationRequest(string Token, string Name, string Password, string? PreferredLanguage = null);

/// <summary>Resultado de aceptar una invitación.</summary>
/// <param name="Invitation">Invitación ya marcada como aceptada.</param>
/// <param name="User">Usuario creado (o reactivado).</param>
/// <param name="CreatedNewUser">Verdadero si se creó un usuario nuevo; falso si se reactivó uno existente.</param>
public sealed record AcceptInvitationResult(UserInvitationDto Invitation, UserDto User, bool CreatedNewUser);

/// <summary>Códigos de error propios de las invitaciones (además de <see cref="CommandErrorCode"/>).</summary>
public static class InvitationErrorCode
{
    /// <summary>Token desconocido.</summary>
    public const string InvalidToken = nameof(InvalidToken);

    /// <summary>Invitación caducada.</summary>
    public const string Expired = nameof(Expired);

    /// <summary>Invitación revocada.</summary>
    public const string Revoked = nameof(Revoked);

    /// <summary>Invitación ya aceptada.</summary>
    public const string AlreadyAccepted = nameof(AlreadyAccepted);
}

/// <summary>Reglas puras de invitaciones (caducidad, estado, tokens).</summary>
public static class InvitationRules
{
    /// <summary>Vigencia de una invitación (y de cada reenvío).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>Longitud máxima persistida del token.</summary>
    public const int TokenMaxLength = 128;

    /// <summary>Caducidad a partir de un instante de envío.</summary>
    /// <param name="sentAtUtc">Envío (UTC).</param>
    /// <returns>Envío + <see cref="Lifetime"/>.</returns>
    public static DateTimeOffset ExpiresAt(DateTimeOffset sentAtUtc) => sentAtUtc + Lifetime;

    /// <summary>Estado de una invitación en <paramref name="nowUtc"/> (revocada &gt; aceptada &gt; caducada &gt; pendiente).</summary>
    /// <param name="expiresAtUtc">Caducidad.</param>
    /// <param name="acceptedAtUtc">Aceptación, o nula.</param>
    /// <param name="revokedAtUtc">Revocación, o nula.</param>
    /// <param name="nowUtc">Instante de referencia.</param>
    /// <returns>Estado.</returns>
    public static InvitationStatus StatusOf(DateTimeOffset expiresAtUtc, DateTimeOffset? acceptedAtUtc, DateTimeOffset? revokedAtUtc, DateTimeOffset nowUtc)
    {
        if (revokedAtUtc is not null) return InvitationStatus.Revoked;
        if (acceptedAtUtc is not null) return InvitationStatus.Accepted;
        return nowUtc >= expiresAtUtc ? InvitationStatus.Expired : InvitationStatus.Pending;
    }

    /// <summary>Token criptográficamente seguro (32 bytes de <see cref="RandomNumberGenerator"/>, Base64Url sin relleno: 43 caracteres).</summary>
    /// <returns>Token.</returns>
    public static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Normaliza un correo (recorte + minúsculas invariantes).</summary>
    /// <param name="email">Correo.</param>
    /// <returns>Correo normalizado (vacío si nulo).</returns>
    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();
}

/// <summary>Enlaces <c>rackpulse://invite?token=…</c>.</summary>
public static class InvitationLinks
{
    /// <summary>Host del enlace de invitación.</summary>
    public const string Host = "invite";

    /// <summary>Construye el enlace de una invitación.</summary>
    /// <param name="token">Token.</param>
    /// <returns>Enlace.</returns>
    public static string Build(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        return $"{Navigation.RackPulseDeepLink.Scheme}://{Host}?token={Uri.EscapeDataString(token)}";
    }

    /// <summary>Extrae el token de un enlace de invitación (esquema/host sin distinguir mayúsculas).</summary>
    /// <param name="link">Enlace (se admiten espacios alrededor y barra final).</param>
    /// <param name="token">Token, si es un enlace de invitación válido.</param>
    /// <returns>Verdadero si es un enlace de invitación con token.</returns>
    public static bool TryParseToken(string? link, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(link) || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Navigation.RackPulseDeepLink.Scheme, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (!string.Equals(pair[..eq], "token", StringComparison.OrdinalIgnoreCase)) continue;
            var value = Uri.UnescapeDataString(pair[(eq + 1)..]).Trim();
            if (value.Length == 0 || value.Length > InvitationRules.TokenMaxLength) return false;
            token = value;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Invitaciones de usuario. Comandos con <c>PermissionGate</c> (<see cref="Permission.ManageUsers"/>; aceptar NO requiere
/// sesión) y Actividad con <c>ActivityRecorder</c>. Nunca lanzan por errores de negocio.
/// </summary>
public interface IUserInvitationService
{
    /// <summary>Invitaciones (más recientes primero), opcionalmente filtradas por estado.</summary>
    /// <param name="status">Estado, o nulo para todas.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Invitaciones.</returns>
    Task<IReadOnlyList<UserInvitationDto>> GetInvitationsAsync(InvitationStatus? status = null, CancellationToken ct = default);

    /// <summary>
    /// Crea una invitación (token nuevo, caduca a los 7 días). Si ya hay una invitación abierta (pendiente o caducada) para
    /// el correo, se revoca y se emite una nueva; si ya existe un usuario activo con ese correo →
    /// <see cref="CommandErrorCode.Conflict"/>.
    /// </summary>
    /// <param name="request">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La invitación.</returns>
    Task<CommandResult<UserInvitationDto>> CreateInvitationAsync(CreateInvitationRequest request, CancellationToken ct = default);

    /// <summary>
    /// Reenvía una invitación pendiente o caducada: <c>LastSentAtUtc</c> = ahora, <c>ExpiresAtUtc</c> = ahora + 7 días,
    /// <c>ResentCount</c>++ y token nuevo (el anterior deja de valer). Aceptada o revocada → <see cref="CommandErrorCode.InvalidInput"/>.
    /// </summary>
    /// <param name="id">Invitación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La invitación renovada.</returns>
    Task<CommandResult<UserInvitationDto>> ResendInvitationAsync(UserInvitationId id, CancellationToken ct = default);

    /// <summary>Revoca una invitación pendiente o caducada.</summary>
    /// <param name="id">Invitación.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> RevokeInvitationAsync(UserInvitationId id, CancellationToken ct = default);

    /// <summary>Valida un token sin consumirlo (errores con <see cref="InvitationErrorCode"/>).</summary>
    /// <param name="token">Token.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La invitación pendiente.</returns>
    Task<CommandResult<UserInvitationDto>> ValidateTokenAsync(string token, CancellationToken ct = default);

    /// <summary>Acepta una invitación: crea (o reactiva) el usuario con el rol y sus permisos por defecto.</summary>
    /// <param name="request">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult<AcceptInvitationResult>> AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken ct = default);

    /// <summary>Enlace de una invitación (atajo de <see cref="InvitationLinks.Build"/>).</summary>
    /// <param name="invitation">Invitación.</param>
    /// <returns>Enlace <c>rackpulse://invite?token=…</c>.</returns>
    string BuildInvitationLink(UserInvitationDto invitation) => InvitationLinks.Build(invitation.Token);
}
