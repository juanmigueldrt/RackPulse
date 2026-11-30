using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Users;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Users;

/// <summary>
/// Invitaciones de usuario sobre SQLite (P3 · ORC-225). Ola P3-0: lectura y mapeo completos; crear, reenviar, revocar,
/// validar y aceptar devuelven <see cref="CommandErrorCode.NotImplemented"/> hasta que el worker de ORC-225 (P3-A) los
/// implemente en ESTE archivo (PermissionGate <see cref="Permission.ManageUsers"/>, ActivityRecorder,
/// <see cref="InvitationRules"/>, <c>LocalPasswordHasher</c> al aceptar).
/// </summary>
public sealed class SqliteUserInvitationService : IUserInvitationService
{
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
        => NotYet<UserInvitationDto>("Crear invitaciones");

    /// <inheritdoc />
    public Task<CommandResult<UserInvitationDto>> ResendInvitationAsync(UserInvitationId id, CancellationToken ct = default)
        => NotYet<UserInvitationDto>("Reenviar invitaciones");

    /// <inheritdoc />
    public Task<CommandResult> RevokeInvitationAsync(UserInvitationId id, CancellationToken ct = default)
        => Task.FromResult(CommandResult.Fail(CommandErrorCode.NotImplemented, "Revocar invitaciones: pendiente (ORC-225)."));

    /// <inheritdoc />
    public Task<CommandResult<UserInvitationDto>> ValidateTokenAsync(string token, CancellationToken ct = default)
        => NotYet<UserInvitationDto>("Validar invitaciones");

    /// <inheritdoc />
    public Task<CommandResult<AcceptInvitationResult>> AcceptInvitationAsync(AcceptInvitationRequest request, CancellationToken ct = default)
        => NotYet<AcceptInvitationResult>("Aceptar invitaciones");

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

    private static Task<CommandResult<T>> NotYet<T>(string what)
        => Task.FromResult(CommandResult<T>.Fail(CommandErrorCode.NotImplemented, $"{what}: pendiente (ORC-225)."));

    // Reservado para la implementación de ORC-225.
    internal PermissionGate Gate => _gate;
}
