using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;

namespace RackPulse.Tests;

/// <summary>Ola P3-A (integración): aislamiento por organización activa (ORC-229).</summary>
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
}
