using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Users;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Security;
using RackPulse.Data.Services;

namespace RackPulse.Data.Users;

/// <summary>
/// Invitaciones de usuario sobre SQLite (P3 · ORC-225).
/// <list type="bullet">
/// <item>Crear / reenviar / revocar exigen <see cref="Permission.ManageUsers"/> (<see cref="PermissionGate"/>, ámbito
/// organización) y dejan rastro en la Actividad (<see cref="ActivityRecorder"/>) en la misma unidad de trabajo.</item>
/// <item>Crear con una invitación pendiente (vigente) para el mismo correo <b>revoca la anterior</b> y emite una nueva
/// (token nuevo): así el último enlace enviado es el único válido.</item>
/// <item>Reenviar (pendiente o caducada) <b>rota el token</b>: el enlace anterior deja de valer y el DTO devuelto trae
/// ya el enlace nuevo (<see cref="UserInvitationDto.Link"/>) listo para copiar o enviar. Caducidad = ahora + 7 días.</item>
/// <item>Validar y aceptar no requieren sesión (el invitado aún no tiene cuenta). Aceptar crea el usuario (o reactiva uno
/// inactivo con el mismo correo) con la contraseña cifrada por <see cref="LocalPasswordHasher"/> y marca la invitación
/// como aceptada en la misma transacción.</item>
/// </list>
/// Nunca lanza por errores de negocio: <see cref="CommandResult"/> con <see cref="CommandErrorCode"/> o
/// <see cref="InvitationErrorCode"/>.
/// </summary>
public sealed class SqliteUserInvitationService : IUserInvitationService
{
    /// <summary>Longitud mínima de la contraseña (misma regla que <c>SqliteCurrentUserService.SetPasswordAsync</c>).</summary>
    public const int MinPasswordLength = 4;

    /// <summary>Longitud máxima del correo.</summary>
    public const int MaxEmailLength = 254;

    /// <summary>Longitud máxima del nombre.</summary>
    public const int MaxNameLength = 128;

    private const Permission AllPermissions = Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks
        | Permission.ManageUsers | Permission.ManageBilling | Permission.ImportExport;

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;
    private readonly TimeProvider _clock;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    /// <param name="clock">Reloj (pruebas de caducidad), o nulo para <see cref="TimeProvider.System"/>.</param>
    public SqliteUserInvitationService(
        IDbContextFactory<RackPulseDbContext> factory,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        TimeProvider? clock = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<UserInvitationDto>> GetInvitationsAsync(InvitationStatus? status = null, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<UserInvitationDto>>(async (db, token) =>
        {
            var now = _clock.GetUtcNow();
            var rows = await db.UserInvitations.ToListAsync(token).ConfigureAwait(false);
            return rows.Select(r => ToDto(r, now))
                .Where(d => status is null || d.Status == status)
                .OrderByDescending(d => d.LastSentAtUtc)
                .ToList();
        }, ct);

    /// <inheritdoc />
    public Task<CommandResult<UserInvitationDto>> CreateInvitationAsync(CreateInvitationRequest request, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (request is null) return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.InvalidInput, "Faltan los datos de la invitación.");
            var email = InvitationRules.NormalizeEmail(request.Email);
            if (!IsValidEmail(email))
                return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.InvalidInput, "Introduce un correo electrónico válido.");
            if (!Enum.IsDefined(request.Role))
                return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.InvalidInput, "Selecciona un rol válido.");
            var suggestedName = string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim();
            if (suggestedName is { Length: > MaxNameLength })
                return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.InvalidInput, $"El nombre no puede superar {MaxNameLength} caracteres.");

            if (await _gate.CheckAsync<UserInvitationDto>(Permission.ManageUsers, "invitar usuarios", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var inviter = await _gate.CurrentUserAsync(ct).ConfigureAwait(false);

            return await _factory.WriteAsync(async (db, token) =>
            {
                var now = _clock.GetUtcNow();
                var users = await db.Users.Where(u => u.Active).Select(u => u.Email).ToListAsync(token).ConfigureAwait(false);
                if (users.Any(e => string.Equals(InvitationRules.NormalizeEmail(e), email, StringComparison.Ordinal)))
                    return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.Conflict, $"Ya existe un usuario activo con el correo {email}.");

                var orgId = request.OrganizationId?.Value ?? await ActiveOrganizationAsync(db, token).ConfigureAwait(false);
                if (orgId is { } o && !await db.Organizations.AnyAsync(x => x.Id == o, token).ConfigureAwait(false))
                    return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.NotFound, "La organización indicada no existe.", o);

                // Invitación pendiente anterior para el mismo correo: se revoca (el nuevo enlace es el único válido).
                var previous = await db.UserInvitations
                    .Where(i => i.Email == email && i.AcceptedAtUtc == null && i.RevokedAtUtc == null)
                    .ToListAsync(token).ConfigureAwait(false);
                foreach (var old in previous) old.RevokedAtUtc = now;

                var entity = new UserInvitationEntity
                {
                    Id = Guid.NewGuid(),
                    Email = email,
                    Name = suggestedName,
                    Role = request.Role,
                    OrganizationId = orgId,
                    Token = await UniqueTokenAsync(db, token).ConfigureAwait(false),
                    InvitedByUserId = inviter?.Id.Value,
                    InvitedByEmail = inviter?.Email,
                    CreatedAtUtc = now,
                    LastSentAtUtc = now,
                    ExpiresAtUtc = InvitationRules.ExpiresAt(now),
                    ResentCount = 0,
                };
                db.UserInvitations.Add(entity);
                var renewed = previous.Count > 0 ? " (sustituye a la invitación pendiente anterior)" : string.Empty;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User,
                    $"Invitación enviada como {RoleName(entity.Role)}; caduca el {entity.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}{renewed}",
                    email, inviter?.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<UserInvitationDto>.Ok(ToDto(entity, now));
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<UserInvitationDto>> ResendInvitationAsync(UserInvitationId id, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<UserInvitationDto>(Permission.ManageUsers, "reenviar invitaciones", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var actor = await _gate.CurrentUserAsync(ct).ConfigureAwait(false);

            return await _factory.WriteAsync(async (db, token) =>
            {
                var now = _clock.GetUtcNow();
                var entity = await db.UserInvitations.FirstOrDefaultAsync(i => i.Id == id.Value, token).ConfigureAwait(false);
                if (entity is null) return CommandResult<UserInvitationDto>.NotFound("La invitación no existe.", id.Value);
                var status = InvitationRules.StatusOf(entity.ExpiresAtUtc, entity.AcceptedAtUtc, entity.RevokedAtUtc, now);
                if (status == InvitationStatus.Accepted)
                    return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.InvalidInput, "La invitación ya fue aceptada; no se puede reenviar.", id.Value);
                if (status == InvitationStatus.Revoked)
                    return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.InvalidInput, "La invitación está revocada; crea una nueva.", id.Value);
                if (await db.Users.AnyAsync(u => u.Active && u.Email.ToLower() == entity.Email, token).ConfigureAwait(false))
                    return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.Conflict, $"Ya existe un usuario activo con el correo {entity.Email}.", id.Value);

                // Rotación del token: el enlace anterior deja de valer; el DTO trae el enlace nuevo.
                entity.Token = await UniqueTokenAsync(db, token).ConfigureAwait(false);
                entity.LastSentAtUtc = now;
                entity.ExpiresAtUtc = InvitationRules.ExpiresAt(now);
                entity.ResentCount++;
                var was = status == InvitationStatus.Expired ? "caducada" : "pendiente";
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User,
                    $"Invitación {was} reenviada (envío n.º {entity.ResentCount + 1}); caduca el {entity.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}",
                    entity.Email, actor?.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<UserInvitationDto>.Ok(ToDto(entity, now));
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult> RevokeInvitationAsync(UserInvitationId id, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.ManageUsers, "revocar invitaciones", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var actor = await _gate.CurrentUserAsync(ct).ConfigureAwait(false);

            return await _factory.WriteAsync(async (db, token) =>
            {
                var now = _clock.GetUtcNow();
                var entity = await db.UserInvitations.FirstOrDefaultAsync(i => i.Id == id.Value, token).ConfigureAwait(false);
                if (entity is null) return CommandResult.NotFound("La invitación no existe.", id.Value);
                if (entity.AcceptedAtUtc is not null)
                    return CommandResult.Fail(CommandErrorCode.InvalidInput, "La invitación ya fue aceptada; desactiva el usuario si hace falta.", id.Value);
                if (entity.RevokedAtUtc is not null) return CommandResult.Ok(); // idempotente
                entity.RevokedAtUtc = now;
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.User, "Invitación revocada", entity.Email, actor?.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<UserInvitationDto>> ValidateTokenAsync(string token, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var clean = CleanToken(token);
            if (clean is null) return InvalidToken<UserInvitationDto>();
            return await _factory.ReadAsync(async (db, t) =>
            {
                var entity = await db.UserInvitations.FirstOrDefaultAsync(i => i.Token == clean, t).ConfigureAwait(false);
                if (entity is null) return InvalidToken<UserInvitationDto>();
                var dto = ToDto(entity, _clock.GetUtcNow());
                return StatusFailure<UserInvitationDto>(dto) ?? CommandResult<UserInvitationDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<AcceptInvitationResult>> AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (request is null) return CommandResult<AcceptInvitationResult>.Fail(CommandErrorCode.InvalidInput, "Faltan los datos.");
            var clean = CleanToken(request.Token);
            if (clean is null) return InvalidToken<AcceptInvitationResult>();
            var name = (request.Name ?? string.Empty).Trim();
            if (name.Length == 0)
                return CommandResult<AcceptInvitationResult>.Fail(CommandErrorCode.InvalidInput, "Introduce tu nombre completo.");
            if (name.Length > MaxNameLength)
                return CommandResult<AcceptInvitationResult>.Fail(CommandErrorCode.InvalidInput, $"El nombre no puede superar {MaxNameLength} caracteres.");
            if (string.IsNullOrEmpty(request.Password) || request.Password.Length < MinPasswordLength)
                return CommandResult<AcceptInvitationResult>.Fail(CommandErrorCode.InvalidInput, $"La contraseña debe tener al menos {MinPasswordLength} caracteres.");
            var hash = LocalPasswordHasher.Hash(request.Password); // fuera de la transacción (PBKDF2 es costoso)

            return await _factory.WriteAsync(async (db, token) =>
            {
                var now = _clock.GetUtcNow();
                var invitation = await db.UserInvitations.FirstOrDefaultAsync(i => i.Token == clean, token).ConfigureAwait(false);
                if (invitation is null) return InvalidToken<AcceptInvitationResult>();
                if (StatusFailure<AcceptInvitationResult>(ToDto(invitation, now)) is { } bad) return bad;

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var existing = (await db.Users.ToListAsync(token).ConfigureAwait(false))
                    .FirstOrDefault(u => string.Equals(InvitationRules.NormalizeEmail(u.Email), invitation.Email, StringComparison.Ordinal));
                if (existing is { Active: true })
                    return CommandResult<AcceptInvitationResult>.Fail(CommandErrorCode.Conflict, "Ya existe una cuenta activa con este correo. Inicia sesión con ella.");

                var defaults = await db.Roles.Where(r => r.Role == invitation.Role).Select(r => (Permission?)r.DefaultPermissions)
                    .FirstOrDefaultAsync(token).ConfigureAwait(false) ?? DefaultsFor(invitation.Role);
                var created = existing is null;
                var user = existing;
                if (user is null)
                {
                    var order = await db.Users.Select(u => (int?)u.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                    user = new UserEntity
                    {
                        Id = Guid.NewGuid(),
                        Email = invitation.Email,
                        SortOrder = order + 1,
                        ScopeLevel = ScopeLevel.Global,
                    };
                    db.Users.Add(user);
                }
                user.Name = name;
                user.Role = invitation.Role;
                user.Permissions = defaults;
                user.Active = true;
                user.PasswordHash = hash;
                user.PreferredLanguage = string.IsNullOrWhiteSpace(request.PreferredLanguage) ? user.PreferredLanguage : request.PreferredLanguage.Trim();

                invitation.AcceptedAtUtc = now;
                invitation.AcceptedUserId = user.Id;
                invitation.Name ??= name;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User,
                    created ? $"Invitación aceptada: cuenta creada como {RoleName(user.Role)}" : $"Invitación aceptada: cuenta reactivada como {RoleName(user.Role)}",
                    user.Name, user.Name, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<AcceptInvitationResult>.Ok(new AcceptInvitationResult(
                    ToDto(invitation, now), SqliteUserDirectoryService.ToDto(user) with { PreferredLanguage = user.PreferredLanguage }, created));
            }, ct).ConfigureAwait(false);
        });

    /// <summary>Entidad → DTO con el estado calculado en <paramref name="nowUtc"/>.</summary>
    /// <param name="e">Entidad.</param>
    /// <param name="nowUtc">Instante de referencia.</param>
    /// <returns>DTO.</returns>
    internal static UserInvitationDto ToDto(UserInvitationEntity e, DateTimeOffset nowUtc) => new(
        new UserInvitationId(e.Id),
        e.Email,
        e.Role,
        e.OrganizationId is { } org ? new OrganizationId(org) : null,
        e.Token,
        e.InvitedByUserId is { } by ? new UserId(by) : null,
        e.InvitedByEmail,
        e.CreatedAtUtc,
        e.ExpiresAtUtc,
        e.AcceptedAtUtc,
        e.RevokedAtUtc,
        e.ResentCount,
        e.LastSentAtUtc,
        InvitationRules.StatusOf(e.ExpiresAtUtc, e.AcceptedAtUtc, e.RevokedAtUtc, nowUtc),
        InvitationLinks.Build(e.Token));

    /// <summary>Validación básica de correo (ya normalizado).</summary>
    /// <param name="email">Correo.</param>
    /// <returns>Verdadero si es un correo con forma válida.</returns>
    internal static bool IsValidEmail(string email)
    {
        if (string.IsNullOrEmpty(email) || email.Length > MaxEmailLength || email.Any(char.IsWhiteSpace)) return false;
        var at = email.IndexOf('@');
        if (at <= 0 || at != email.LastIndexOf('@') || at == email.Length - 1) return false;
        var domain = email[(at + 1)..];
        if (!domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains("..")) return false;
        return MailAddress.TryCreate(email, out var parsed) && string.Equals(parsed.Address, email, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Token aceptable (o enlace completo pegado) recortado, o nulo.</summary>
    private static string? CleanToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var value = token.Trim();
        if (InvitationLinks.TryParseToken(value, out var parsed)) value = parsed;
        return value.Length is 0 or > InvitationRules.TokenMaxLength ? null : value;
    }

    private static CommandResult<T> InvalidToken<T>()
        => CommandResult<T>.Fail(InvitationErrorCode.InvalidToken, "El enlace de invitación no es válido. Pide a un administrador que te envíe uno nuevo.");

    /// <summary>Fallo tipado si la invitación no está pendiente.</summary>
    private static CommandResult<T>? StatusFailure<T>(UserInvitationDto dto) => dto.Status switch
    {
        InvitationStatus.Expired => CommandResult<T>.Fail(InvitationErrorCode.Expired,
            $"La invitación caducó el {dto.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}. Pide a un administrador que la reenvíe.", dto.Id.Value),
        InvitationStatus.Revoked => CommandResult<T>.Fail(InvitationErrorCode.Revoked,
            "Esta invitación fue revocada por un administrador.", dto.Id.Value),
        InvitationStatus.Accepted => CommandResult<T>.Fail(InvitationErrorCode.AlreadyAccepted,
            "Esta invitación ya se aceptó. Inicia sesión con tu cuenta.", dto.Id.Value),
        _ => null,
    };

    private static async Task<string> UniqueTokenAsync(RackPulseDbContext db, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = InvitationRules.GenerateToken();
            if (attempt >= 4 || !await db.UserInvitations.AnyAsync(i => i.Token == token, ct).ConfigureAwait(false)) return token;
        }
    }

    private static async Task<Guid?> ActiveOrganizationAsync(RackPulseDbContext db, CancellationToken ct)
    {
        var active = await db.AppSettings.Select(s => s.ActiveOrganizationId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (active is { } a && await db.Organizations.AnyAsync(o => o.Id == a, ct).ConfigureAwait(false)) return a;
        var fallback = await db.Organizations.Where(o => o.IsDefault).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return fallback ?? (await db.Organizations.AnyAsync(o => o.Id == OrganizationDefaults.DefaultOrganizationGuid, ct).ConfigureAwait(false)
            ? OrganizationDefaults.DefaultOrganizationGuid
            : null);
    }

    /// <summary>Permisos por defecto de un rol si la tabla Roles no lo tiene (mismos que <c>SqliteUserDirectoryService</c>).</summary>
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
