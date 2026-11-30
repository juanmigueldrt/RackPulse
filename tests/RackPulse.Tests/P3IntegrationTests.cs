using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Users;

namespace RackPulse.Tests;

/// <summary>Ola P3-A (integración): aislamiento por organización activa (ORC-229) e invitaciones reales (ORC-225).</summary>
public sealed class P3IntegrationTests
{
    [Fact]
    public async Task OrganizationScope_SitesAndProjects_FollowActiveOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();
        var active = fx.Get<IActiveOrganizationContext>();
        var sitesQuery = fx.Get<ISiteQueryService>();
        var sitesCmd = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackQueryService>();

        await active.InitializeAsync();
        var defaultSites = await sitesQuery.GetSitesAsync();
        var defaultRacks = await racks.GetRacksAsync();
        Assert.NotEmpty(defaultSites);
        Assert.NotEmpty(defaultRacks);

        var created = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Beta Logistics"));
        Assert.True(created.Succeeded, created.ErrorMessage);
        var switched = await active.SwitchAsync(created.Value!.Id);
        Assert.True(switched.Succeeded, switched.ErrorMessage);

        // La nueva organización empieza vacía: nada de la por defecto se filtra.
        Assert.Empty(await sitesQuery.GetSitesAsync());
        Assert.Empty(await racks.GetRacksAsync());

        // El local nuevo pertenece a la organización activa.
        var site = await sitesCmd.CreateSiteAsync(new SiteDraft("Almacén Beta", "C/ Uno 1", "Valencia", "Activo", new GeoPoint(39.47, -0.38)));
        Assert.True(site.Succeeded, site.ErrorMessage);
        var betaSites = await sitesQuery.GetSitesAsync();
        Assert.Single(betaSites);
        Assert.Equal(created.Value.Id, betaSites[0].OrganizationId);

        // De vuelta en la por defecto, el local de Beta no aparece.
        Assert.True((await active.SwitchAsync(OrganizationDefaults.DefaultOrganizationId)).Succeeded);
        var back = await sitesQuery.GetSitesAsync();
        Assert.Equal(defaultSites.Count, back.Count);
        Assert.DoesNotContain(back, s => s.Name == "Almacén Beta");
        Assert.Equal(defaultRacks.Count, (await racks.GetRacksAsync()).Count);
    }

    [Fact]
    public async Task Invitations_CreateReissueResendAccept_Lifecycle()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var invitations = fx.Get<IUserInvitationService>();

        var invalid = await invitations.CreateInvitationAsync(new CreateInvitationRequest("no-es-un-correo", UserRole.Viewer));
        Assert.False(invalid.Succeeded);

        var first = await invitations.CreateInvitationAsync(new CreateInvitationRequest("nueva.persona@example.com", UserRole.Viewer));
        Assert.True(first.Succeeded, first.ErrorMessage);
        var created = first.Value!;
        Assert.Equal(InvitationStatus.Pending, created.Status);
        Assert.InRange((created.ExpiresAtUtc - created.CreatedAtUtc).TotalDays, 6.99, 7.01);
        Assert.True(InvitationLinks.TryParseToken(created.Link, out var linkToken));
        Assert.Equal(created.Token, linkToken);

        // Volver a invitar el mismo correo revoca la pendiente y emite una nueva.
        var second = await invitations.CreateInvitationAsync(new CreateInvitationRequest("nueva.persona@example.com", UserRole.Viewer));
        Assert.True(second.Succeeded, second.ErrorMessage);
        Assert.NotEqual(created.Token, second.Value!.Token);
        Assert.Equal(InvitationErrorCode.Revoked, (await invitations.ValidateTokenAsync(created.Token)).ErrorCode);

        // Reenviar rota el token y suma el contador.
        var resent = await invitations.ResendInvitationAsync(second.Value.Id);
        Assert.True(resent.Succeeded, resent.ErrorMessage);
        Assert.Equal(1, resent.Value!.ResentCount);
        Assert.NotEqual(second.Value.Token, resent.Value.Token);
        Assert.Equal(InvitationErrorCode.InvalidToken, (await invitations.ValidateTokenAsync(second.Value.Token)).ErrorCode);

        // Aceptar con el enlace completo crea el usuario; un segundo intento da AlreadyAccepted.
        var accepted = await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(resent.Value.Link, "Nueva Persona", "clave-segura"));
        Assert.True(accepted.Succeeded, accepted.ErrorMessage);
        Assert.Equal("nueva.persona@example.com", accepted.Value!.User.Email, ignoreCase: true);
        var again = await invitations.AcceptInvitationAsync(new AcceptInvitationRequest(resent.Value.Token, "Nueva Persona", "clave-segura"));
        Assert.Equal(InvitationErrorCode.AlreadyAccepted, again.ErrorCode);

        // Con el usuario ya activo, invitarlo de nuevo es un conflicto.
        var duplicate = await invitations.CreateInvitationAsync(new CreateInvitationRequest("nueva.persona@example.com", UserRole.Viewer));
        Assert.Equal(CommandErrorCode.Conflict, duplicate.ErrorCode);
    }
}
