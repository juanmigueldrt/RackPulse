using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Users;
using RackPulse.Data.Persistence;
using RackPulse.Data.Security;
using RackPulse.Data.Users;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-225: invitaciones reales (alta, reenvío, revocación, validación y aceptación).</summary>
public sealed class P3InvitationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Reloj manual para controlar la caducidad.</summary>
    private sealed class ManualClock : TimeProvider
    {
        public ManualClock(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    private static (SqliteUserInvitationService Service, ManualClock Clock) Create(SqliteTestFixture fx)
    {
        var clock = new ManualClock(T0);
        var service = new SqliteUserInvitationService(
            fx.Get<IDbContextFactory<RackPulseDbContext>>(), fx.Get<IPermissionService>(), fx.Get<ICurrentUserService>(), clock);
        return (service, clock);
    }

    [Fact]
    public async Task DependencyInjection_RegistersSqliteInvitationService()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        Assert.IsType<SqliteUserInvitationService>(fx.Get<IUserInvitationService>());
    }

    // =====================================================================================================
    // Alta
    // =====================================================================================================

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sin-arroba.example.com")]
    [InlineData("a@b")]
    [InlineData("dos@@example.com")]
    [InlineData("con espacio@example.com")]
    [InlineData("punto@.example.com")]
    [InlineData("final@example.com.")]
    public async Task Create_RejectsInvalidEmails(string email)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, _) = Create(fx);
        AssertFails(await invitations.CreateInvitationAsync(new CreateInvitationRequest(email, UserRole.Viewer)), CommandErrorCode.InvalidInput);
        await using var db = fx.CreateDbContext();
        Assert.Empty(await db.UserInvitations.ToListAsync());
    }

    [Fact]
    public async Task Create_RejectsExistingActiveUser_GeneratesUniqueTokenLinkAndExactExpiry_AndRevokesPrevious()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, clock) = Create(fx);

        // Usuario activo existente (sin distinguir mayúsculas/espacios) → Conflict.
        AssertFails(await invitations.CreateInvitationAsync(new CreateInvitationRequest("  LAURA.Gomez@acme-industrial.es ", UserRole.Viewer)), CommandErrorCode.Conflict);
        AssertFails(await invitations.CreateInvitationAsync(new CreateInvitationRequest("x@example.com", (UserRole)99)), CommandErrorCode.InvalidInput);
        AssertFails(await invitations.CreateInvitationAsync(new CreateInvitationRequest("x@example.com", UserRole.Viewer, new OrganizationId(Guid.NewGuid()))), CommandErrorCode.NotFound);

        var first = await invitations.CreateInvitationAsync(new CreateInvitationRequest("  Nueva.Persona@Example.COM ", UserRole.Technician, Name: "Nueva Persona"));
        Assert.True(first.Succeeded, first.ToString());
        var inv = first.Value!;
        Assert.Equal("nueva.persona@example.com", inv.Email);
        Assert.Equal(UserRole.Technician, inv.Role);
        Assert.Equal(InvitationStatus.Pending, inv.Status);
        Assert.Equal(T0, inv.CreatedAtUtc);
        Assert.Equal(T0, inv.LastSentAtUtc);
        Assert.Equal(T0.AddDays(7), inv.ExpiresAtUtc);
        Assert.Equal(0, inv.ResentCount);
        Assert.Null(inv.AcceptedAtUtc);
        Assert.Null(inv.RevokedAtUtc);
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, inv.OrganizationId);
        Assert.NotNull(inv.InvitedByUserId);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", inv.Token); // 32 bytes aleatorios en Base64url
        Assert.Equal($"rackpulse://invite?token={inv.Token}", inv.Link);
        Assert.Equal(inv.Link, ((IUserInvitationService)invitations).BuildInvitationLink(inv));

        // Tokens únicos.
        var tokens = new HashSet<string>(StringComparer.Ordinal) { inv.Token };
        for (var i = 0; i < 15; i++)
        {
            var other = await invitations.CreateInvitationAsync(new CreateInvitationRequest($"persona{i}@example.com", UserRole.Viewer));
            Assert.True(other.Succeeded, other.ToString());
            Assert.True(tokens.Add(other.Value!.Token), "Token repetido.");
        }

        // Reinvitar el mismo correo revoca la pendiente anterior.
        clock.Advance(TimeSpan.FromHours(1));
        var second = await invitations.CreateInvitationAsync(new CreateInvitationRequest("nueva.persona@example.com", UserRole.Admin));
        Assert.True(second.Succeeded, second.ToString());
        Assert.NotEqual(inv.Token, second.Value!.Token);
        Assert.Equal(clock.Now.AddDays(7), second.Value.ExpiresAtUtc);
        await using (var db = fx.CreateDbContext())
        {
            var old = await db.UserInvitations.AsNoTracking().SingleAsync(i => i.Id == inv.Id.Value);
            Assert.Equal(clock.Now, old.RevokedAtUtc);
            Assert.Equal(1, await db.UserInvitations.CountAsync(i => i.Email == "nueva.persona@example.com" && i.RevokedAtUtc == null && i.AcceptedAtUtc == null));
        }
        AssertFails(await invitations.ValidateTokenAsync(inv.Token), InvitationErrorCode.Revoked);
        Assert.Equal(InvitationStatus.Revoked, (await invitations.GetInvitationsAsync()).Single(i => i.Id == inv.Id).Status);
        Assert.Equal(16, (await invitations.GetInvitationsAsync(InvitationStatus.Pending)).Count);

        var messages = await fx.ActivityMessagesAsync();
        Assert.Contains(messages, m => m.StartsWith("Invitación enviada como Técnico", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("Invitación enviada como Administrador", StringComparison.Ordinal) && m.EndsWith("(sustituye a la invitación pendiente anterior)", StringComparison.Ordinal));
    }

    // =====================================================================================================
    // Reenvío
    // =====================================================================================================

    [Fact]
    public async Task Resend_RenewsPendingAndExpired_RotatesTokenAndCount_RejectsAcceptedAndRevoked()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, clock) = Create(fx);
        var inv = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("reenvio@example.com", UserRole.Viewer))).Value!;

        // Pendiente.
        clock.Advance(TimeSpan.FromDays(2));
        var resent = await invitations.ResendInvitationAsync(inv.Id);
        Assert.True(resent.Succeeded, resent.ToString());
        Assert.Equal(1, resent.Value!.ResentCount);
        Assert.Equal(clock.Now, resent.Value.LastSentAtUtc);
        Assert.Equal(clock.Now.AddDays(7), resent.Value.ExpiresAtUtc);
        Assert.Equal(T0, resent.Value.CreatedAtUtc);
        Assert.NotEqual(inv.Token, resent.Value.Token);
        Assert.Equal(InvitationLinks.Build(resent.Value.Token), resent.Value.Link);
        Assert.NotEqual(inv.Link, resent.Value.Link);
        AssertFails(await invitations.ValidateTokenAsync(inv.Token), InvitationErrorCode.InvalidToken); // token rotado

        // Caducada → se puede reenviar y vuelve a estar pendiente.
        clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(InvitationStatus.Expired, (await invitations.GetInvitationsAsync()).Single().Status);
        var revived = await invitations.ResendInvitationAsync(inv.Id);
        Assert.True(revived.Succeeded, revived.ToString());
        Assert.Equal(InvitationStatus.Pending, revived.Value!.Status);
        Assert.Equal(2, revived.Value.ResentCount);
        Assert.Equal(clock.Now.AddDays(7), revived.Value.ExpiresAtUtc);
        Assert.NotEqual(resent.Value.Token, revived.Value.Token);
        Assert.True((await invitations.ValidateTokenAsync(revived.Value.Token)).Succeeded);

        var messages = await fx.ActivityMessagesAsync();
        Assert.Contains(messages, m => m.StartsWith("Invitación pendiente reenviada (envío n.º 2)", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("Invitación caducada reenviada (envío n.º 3)", StringComparison.Ordinal));

        // Aceptada → no se reenvía.
        Assert.True((await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(revived.Value.Token, "Persona Reenvío", "clave-segura"))).Succeeded);
        AssertFails(await invitations.ResendInvitationAsync(inv.Id), CommandErrorCode.InvalidInput);

        // Revocada → no se reenvía.
        var other = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("revocada@example.com", UserRole.Viewer))).Value!;
        Assert.True((await invitations.RevokeInvitationAsync(other.Id)).Succeeded);
        AssertFails(await invitations.ResendInvitationAsync(other.Id), CommandErrorCode.InvalidInput);
        AssertFails(await invitations.ResendInvitationAsync(new UserInvitationId(Guid.NewGuid())), CommandErrorCode.NotFound);
    }

    // =====================================================================================================
    // Revocación y validación en los cuatro estados
    // =====================================================================================================

    [Fact]
    public async Task RevokeAndValidate_CoverPendingExpiredAcceptedRevokedAndUnknown()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, clock) = Create(fx);
        var pending = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("pendiente@example.com", UserRole.Viewer))).Value!;
        var toExpire = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("caduca@example.com", UserRole.Viewer))).Value!;
        var toAccept = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("acepta@example.com", UserRole.Viewer))).Value!;
        var toRevoke = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("revoca@example.com", UserRole.Viewer))).Value!;

        // Pending: válida por token y por enlace completo (con espacios).
        var valid = await invitations.ValidateTokenAsync(pending.Token);
        Assert.True(valid.Succeeded, valid.ToString());
        Assert.Equal(InvitationStatus.Pending, valid.Value!.Status);
        Assert.True((await invitations.ValidateTokenAsync("  " + pending.Link + "  ")).Succeeded);

        // Accepted.
        Assert.True((await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(toAccept.Token, "Acepta", "clave-segura"))).Succeeded);
        AssertFails(await invitations.ValidateTokenAsync(toAccept.Token), InvitationErrorCode.AlreadyAccepted);
        AssertFails(await invitations.RevokeInvitationAsync(toAccept.Id), CommandErrorCode.InvalidInput);

        // Revoked (idempotente).
        Assert.True((await invitations.RevokeInvitationAsync(toRevoke.Id)).Succeeded);
        var revokedAt = clock.Now;
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await invitations.RevokeInvitationAsync(toRevoke.Id)).Succeeded);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(revokedAt, (await db.UserInvitations.AsNoTracking().SingleAsync(i => i.Id == toRevoke.Id.Value)).RevokedAtUtc);
        AssertFails(await invitations.ValidateTokenAsync(toRevoke.Token), InvitationErrorCode.Revoked);
        Assert.Single(await fx.ActivityMessagesAsync(), m => m == "Invitación revocada");

        // Expired: exactamente a los 7 días.
        clock.Now = toExpire.ExpiresAtUtc.AddTicks(-1);
        Assert.True((await invitations.ValidateTokenAsync(toExpire.Token)).Succeeded);
        clock.Now = toExpire.ExpiresAtUtc;
        AssertFails(await invitations.ValidateTokenAsync(toExpire.Token), InvitationErrorCode.Expired);
        AssertFails(await invitations.ValidateTokenAsync(pending.Token), InvitationErrorCode.Expired);
        Assert.Equal(InvitationStatus.Accepted, (await invitations.GetInvitationsAsync(InvitationStatus.Accepted)).Single().Status);
        Assert.Equal(2, (await invitations.GetInvitationsAsync(InvitationStatus.Expired)).Count);
        Assert.Single(await invitations.GetInvitationsAsync(InvitationStatus.Revoked));

        // Revocar una caducada también es posible.
        Assert.True((await invitations.RevokeInvitationAsync(toExpire.Id)).Succeeded);
        AssertFails(await invitations.ValidateTokenAsync(toExpire.Token), InvitationErrorCode.Revoked);

        // Inexistente / vacío / enlace ajeno.
        AssertFails(await invitations.ValidateTokenAsync(InvitationRules.GenerateToken()), InvitationErrorCode.InvalidToken);
        AssertFails(await invitations.ValidateTokenAsync(""), InvitationErrorCode.InvalidToken);
        AssertFails(await invitations.ValidateTokenAsync(new string('x', InvitationRules.TokenMaxLength + 1)), InvitationErrorCode.InvalidToken);
        AssertFails(await invitations.RevokeInvitationAsync(new UserInvitationId(Guid.NewGuid())), CommandErrorCode.NotFound);
    }

    // =====================================================================================================
    // Aceptación
    // =====================================================================================================

    [Fact]
    public async Task Accept_CreatesRealUserWithVerifiableHash_MarksAcceptedAtomically_AndRejectsReuse()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, clock) = Create(fx);
        var inv = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("tecnica.nueva@example.com", UserRole.Technician))).Value!;
        clock.Advance(TimeSpan.FromDays(3));

        // Validaciones de entrada: no consumen la invitación.
        AssertFails(await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(inv.Token, "   ", "clave-segura")), CommandErrorCode.InvalidInput);
        AssertFails(await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(inv.Token, "Técnica Nueva", "abc")), CommandErrorCode.InvalidInput);
        AssertFails(await invitations.AcceptInvitationAsync(new AcceptInvitationRequest("token-que-no-existe", "Técnica Nueva", "clave-segura")), InvitationErrorCode.InvalidToken);
        Assert.True((await invitations.ValidateTokenAsync(inv.Token)).Succeeded);

        var accepted = await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(inv.Link, "  Técnica Nueva ", "clave-segura", "en-US"));
        Assert.True(accepted.Succeeded, accepted.ToString());
        Assert.True(accepted.Value!.CreatedNewUser);
        Assert.Equal("Técnica Nueva", accepted.Value.User.Name);
        Assert.Equal(UserRole.Technician, accepted.Value.User.Role);
        Assert.Equal(InvitationStatus.Accepted, accepted.Value.Invitation.Status);
        Assert.Equal(clock.Now, accepted.Value.Invitation.AcceptedAtUtc);

        await using (var db = fx.CreateDbContext())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "tecnica.nueva@example.com");
            Assert.Equal(accepted.Value.User.Id.Value, user.Id);
            Assert.True(user.Active);
            Assert.Equal("en-US", user.PreferredLanguage);
            Assert.True(user.Permissions.HasFlag(Permission.EditRacks));
            Assert.False(user.Permissions.HasFlag(Permission.ManageUsers));
            Assert.True(LocalPasswordHasher.Verify("clave-segura", user.PasswordHash));
            Assert.False(LocalPasswordHasher.Verify("otra-clave", user.PasswordHash));
            var row = await db.UserInvitations.AsNoTracking().SingleAsync(i => i.Id == inv.Id.Value);
            Assert.Equal(clock.Now, row.AcceptedAtUtc);
            Assert.Equal(user.Id, row.AcceptedUserId);
        }

        // Login real con las credenciales elegidas.
        var session = fx.Get<ICurrentUserService>();
        Assert.True((await session.SignInAsync("tecnica.nueva@example.com", "clave-segura")).Succeeded);
        Assert.True((await session.SignInAsync("tecnica.nueva@example.com", "incorrecta")).Failed);

        // Segundo uso del mismo token.
        AssertFails(await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(inv.Token, "Otra", "clave-segura")), InvitationErrorCode.AlreadyAccepted);
        await using (var db = fx.CreateDbContext())
            Assert.Equal(1, await db.Users.CountAsync(u => u.Email == "tecnica.nueva@example.com"));
        Assert.Contains("Invitación aceptada: cuenta creada como Técnico", await fx.ActivityMessagesAsync());
    }

    [Fact]
    public async Task Accept_ExpiredOrRevoked_DoesNotCreateUser()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, clock) = Create(fx);
        var expired = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("tarde@example.com", UserRole.Viewer))).Value!;
        var revoked = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("revocado@example.com", UserRole.Viewer))).Value!;
        Assert.True((await invitations.RevokeInvitationAsync(revoked.Id)).Succeeded);
        clock.Advance(TimeSpan.FromDays(7));

        AssertFails(await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(expired.Token, "Tarde", "clave-segura")), InvitationErrorCode.Expired);
        AssertFails(await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(revoked.Token, "Revocado", "clave-segura")), InvitationErrorCode.Revoked);
        await using var db = fx.CreateDbContext();
        Assert.False(await db.Users.AnyAsync(u => u.Email == "tarde@example.com" || u.Email == "revocado@example.com"));
        Assert.False(await db.UserInvitations.AnyAsync(i => i.AcceptedAtUtc != null));
    }

    // =====================================================================================================
    // Permisos y Actividad
    // =====================================================================================================

    [Fact]
    public async Task PermissionGate_NonAdminsCannotManageInvitations_AdminIsRecordedAsInviter()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (invitations, _) = Create(fx);
        var existing = (await invitations.CreateInvitationAsync(new CreateInvitationRequest("existente@example.com", UserRole.Viewer))).Value!;

        foreach (var user in new[] { "Sara Benítez", "Carlos Méndez" })
        {
            await fx.SwitchToAsync(user);
            var before = await fx.ActivityCountAsync();
            AssertDenied(await invitations.CreateInvitationAsync(new CreateInvitationRequest("intruso@example.com", UserRole.Owner)));
            AssertDenied(await invitations.ResendInvitationAsync(existing.Id));
            AssertDenied(await invitations.RevokeInvitationAsync(existing.Id));
            Assert.Equal(before, await fx.ActivityCountAsync());
        }
        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await db.UserInvitations.AnyAsync(i => i.Email == "intruso@example.com"));
            var row = await db.UserInvitations.AsNoTracking().SingleAsync(i => i.Id == existing.Id.Value);
            Assert.Null(row.RevokedAtUtc);
            Assert.Equal(0, row.ResentCount);
        }

        var laura = await fx.SwitchToAsync("Laura Gómez");
        var created = await invitations.CreateInvitationAsync(new CreateInvitationRequest("de.laura@example.com", UserRole.Viewer));
        Assert.True(created.Succeeded, created.ToString());
        Assert.Equal(laura.Id, created.Value!.InvitedByUserId);
        Assert.Equal(laura.Email, created.Value.InvitedByEmail);
        await using (var db = fx.CreateDbContext())
        {
            var entry = await db.ActivityEntries.AsNoTracking().Where(e => e.Target == "de.laura@example.com").SingleAsync();
            Assert.Equal("Laura Gómez", entry.UserName);
            Assert.Equal(ActivityCategory.User, entry.Category);
        }

        // Aceptar no exige permisos de gestión (la persona invitada aún no tiene cuenta).
        await fx.Get<ICurrentUserService>().SignOutAsync();
        var accepted = await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(created.Value.Token, "Invitada de Laura", "clave-segura"));
        Assert.True(accepted.Succeeded, accepted.ToString());
        Assert.Equal(UserRole.Viewer, accepted.Value!.User.Role);
    }
}
