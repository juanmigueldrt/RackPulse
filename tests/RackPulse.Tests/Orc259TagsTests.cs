using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Tags;
using RackPulse.Data.Persistence;

namespace RackPulse.Tests;

/// <summary>ORC-259 — etiquetas en equipos, locales y redes con filtro en Ctrl+K y Recursos.</summary>
public sealed class Orc259TagsTests
{
    private static async Task<TagDto> NewTagAsync(ITagService tags, string name, string color = TagColorTokens.Default)
    {
        var result = await tags.SaveTagAsync(null, new TagDraft(name, color));
        Assert.True(result.Succeeded, result.ToString());
        return result.Value!;
    }

    private static async Task<NetworkDto> NewNetworkAsync(SqliteTestFixture fx, string name, int vlan)
        => await fx.Get<INetworkService>().SaveNetworkAsync(new NetworkDto(new NetworkId(Guid.Empty), NetworkKind.Vlan, name, vlan, $"10.{vlan % 250}.0.0/24", null, "RpAccentBrush"));

    // ===================================================== TagQuery

    [Fact]
    public void TagQuery_Parse_ExtractsHashTagAndEtiquetaSyntaxes_AsAndFilters()
    {
        var q = TagQuery.Parse("#a #B texto libre");
        Assert.Equal(new[] { "a", "b" }, q.Tags);
        Assert.Equal("texto libre", q.Text);

        Assert.Equal(new[] { "a" }, TagQuery.Parse("tag:a").Tags);
        Assert.Equal(new[] { "produccion" }, TagQuery.Parse("etiqueta:producción").Tags);
        Assert.Equal(new[] { "produccion" }, TagQuery.Parse("ETIQUETA:PRODUCCIÓN").Tags);
        Assert.Equal(new[] { "x" }, TagQuery.Parse("#x tag:X #X").Tags); // sin repetidos
    }

    [Fact]
    public void TagQuery_Parse_EmptyOrHashOnly_HasNoTags()
    {
        foreach (var input in new[] { null, "", "   ", "#", "tag:", "etiqueta: #" })
        {
            var q = TagQuery.Parse(input);
            Assert.False(q.HasTags, input);
            Assert.Equal(string.Empty, q.Text);
        }

        Assert.Equal("hola", TagQuery.Parse("# hola").Text);
        Assert.True(TagQuery.Parse("#12").HasTags);
        var port = TagQuery.Parse("#12 sw", numericHashIsText: true);
        Assert.False(port.HasTags);
        Assert.Equal("#12 sw", port.Text);
    }

    [Fact]
    public void TagQuery_Matches_RequiresAllTags()
    {
        Assert.True(TagQuery.Matches(Array.Empty<string>(), null));
        Assert.False(TagQuery.Matches(new[] { "a" }, null));
        Assert.True(TagQuery.Matches(new[] { "a", "b" }, new[] { "b", "a", "c" }));
        Assert.False(TagQuery.Matches(new[] { "a", "z" }, new[] { "a", "b" }));
    }

    // ===================================================== Catálogo

    [Fact]
    public async Task SaveTag_IsUniquePerOrganization_IgnoringCaseAndAccents()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var first = await NewTagAsync(tags, "Producción");

        var dup = await tags.SaveTagAsync(null, new TagDraft("PRODUCCION", TagColorTokens.Default));
        Assert.True(dup.Failed);
        Assert.Equal(CommandErrorCode.Conflict, dup.ErrorCode);

        // Renombrarse a sí misma con otra capitalización sí vale.
        var rename = await tags.SaveTagAsync(first.Id, new TagDraft("producción", "RpLinkUpBrush"));
        Assert.True(rename.Succeeded, rename.ToString());

        // Otra organización puede reutilizar el nombre.
        var beta = await fx.NewOrganizationAsync("Beta Tenant");
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.Empty(await tags.GetTagsAsync());
        Assert.True((await tags.SaveTagAsync(null, new TagDraft("Producción", TagColorTokens.Default))).Succeeded);
    }

    [Theory]
    [InlineData("", "RpAccentBrush")]
    [InlineData("con espacio", "RpAccentBrush")]
    [InlineData("a#b", "RpAccentBrush")]
    [InlineData("ok", "#FF0000")]
    [InlineData("ok", "RpNoExisteBrush")]
    public async Task SaveTag_RejectsInvalidNameOrColor(string name, string color)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var result = await fx.Get<ITagService>().SaveTagAsync(null, new TagDraft(name, color));
        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        Assert.False((await fx.Get<ITagService>().SaveTagAsync(null, new TagDraft(new string('x', 49), TagColorTokens.Default))).Succeeded);
    }

    // ===================================================== Cascadas

    private static async Task<(int Device, int Site, int Network)> BridgeCountsAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return (await db.DeviceTags.CountAsync(), await db.SiteTags.CountAsync(), await db.NetworkTags.CountAsync());
    }

    [Fact]
    public async Task DeleteTag_CascadesBridges_AndDeletingEntitiesCascadesTheirRows()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var demo = await NewTagAsync(tags, "demo");
        var other = await NewTagAsync(tags, "otra");
        var devices = await fx.Get<IResourceQueryService>().GetDeviceRowsAsync();
        var sites = await fx.Get<ISiteQueryService>().GetSitesAsync();
        var net = await NewNetworkAsync(fx, "Red tags", 3901);

        Assert.True((await tags.SetDeviceTagsAsync(devices[0].Id, new[] { demo.Id, other.Id })).Succeeded);
        Assert.True((await tags.SetDeviceTagsAsync(devices[1].Id, new[] { demo.Id })).Succeeded);
        Assert.True((await tags.SetSiteTagsAsync(sites[0].Id, new[] { demo.Id, other.Id })).Succeeded);
        Assert.True((await tags.SetNetworkTagsAsync(net.Id, new[] { demo.Id, other.Id })).Succeeded);
        Assert.Equal((3, 2, 2), await BridgeCountsAsync(fx));

        // Borrar la etiqueta «otra» limpia sus filas en los tres puentes.
        Assert.True((await tags.DeleteTagAsync(other.Id)).Succeeded);
        Assert.Equal((2, 1, 1), await BridgeCountsAsync(fx));

        // Borrar dispositivo, sitio y red arrastra sus asignaciones.
        await using (var db = fx.CreateDbContext())
        {
            await db.Devices.Where(d => d.Id == devices[0].Id.Value).ExecuteDeleteAsync();
            await db.Sites.Where(s => s.Id == sites[0].Id.Value).ExecuteDeleteAsync();
        }

        await fx.Get<INetworkService>().DeleteNetworkAsync(net.Id);
        Assert.Equal((1, 0, 0), await BridgeCountsAsync(fx));
        await using var check = fx.CreateDbContext();
        Assert.Equal(1, await check.Tags.CountAsync()); // la etiqueta «demo» sigue en el catálogo
    }

    // ===================================================== Ámbito de organización

    [Fact]
    public async Task SetTags_RejectsEntityOrTagFromAnotherOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var acmeTag = await NewTagAsync(tags, "acme");
        var device = (await fx.Get<IResourceQueryService>().GetDeviceRowsAsync())[0];
        var site = (await fx.Get<ISiteQueryService>().GetSitesAsync())[0];

        var beta = await fx.NewOrganizationAsync("Beta Tenant");
        await fx.SwitchOrganizationAsync(beta.Id);
        var betaTag = await NewTagAsync(tags, "beta");

        // Equipo/local de Acme desde Beta: no existen en el ámbito activo.
        var d = await tags.SetDeviceTagsAsync(device.Id, new[] { betaTag.Id });
        Assert.True(d.Failed);
        Assert.Equal(CommandErrorCode.NotFound, d.ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await tags.SetSiteTagsAsync(site.Id, new[] { betaTag.Id })).ErrorCode);

        // Etiqueta de Acme sobre un local de Beta: rechazada.
        var (betaSite, _) = await fx.NewSiteWithFloorAsync("Sede Beta Tags");
        var crossTag = await tags.SetSiteTagsAsync(betaSite.Id, new[] { acmeTag.Id });
        Assert.True(crossTag.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, crossTag.ErrorCode);
        Assert.True((await tags.SetSiteTagsAsync(betaSite.Id, new[] { betaTag.Id })).Succeeded);
        Assert.Equal("beta", Assert.Single((await tags.GetTagsForAsync(TagTargetKind.Site, betaSite.Id.Value)).Value!).Name);

        await using var db = fx.CreateDbContext();
        Assert.Equal(0, await db.DeviceTags.CountAsync());
    }

    [Fact]
    public async Task NetworkTags_AreIsolatedByTheTagOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var networks = fx.Get<INetworkService>();
        var net = await NewNetworkAsync(fx, "Red global", 3902);
        var acmeTag = await NewTagAsync(tags, "acme");
        Assert.True((await tags.SetNetworkTagsAsync(net.Id, new[] { acmeTag.Id })).Succeeded);
        Assert.Equal("acme", Assert.Single((await networks.GetNetworksAsync()).Single(n => n.Id == net.Id).Tags!).Name);

        var beta = await fx.NewOrganizationAsync("Beta Tenant");
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.Null((await networks.GetNetworksAsync()).Single(n => n.Id == net.Id).Tags); // la red es global; la etiqueta de Acme no se ve
        var betaTag = await NewTagAsync(tags, "beta");
        Assert.Equal(CommandErrorCode.InvalidInput, (await tags.SetNetworkTagsAsync(net.Id, new[] { acmeTag.Id })).ErrorCode);
        Assert.True((await tags.SetNetworkTagsAsync(net.Id, new[] { betaTag.Id })).Succeeded);
        Assert.Equal("beta", Assert.Single((await networks.GetNetworksAsync()).Single(n => n.Id == net.Id).Tags!).Name);

        // Quitar las etiquetas de Beta no toca las de Acme.
        Assert.True((await tags.SetNetworkTagsAsync(net.Id, Array.Empty<TagId>())).Succeeded);
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        Assert.Equal("acme", Assert.Single((await networks.GetNetworksAsync()).Single(n => n.Id == net.Id).Tags!).Name);
    }

    // ===================================================== Permisos

    [Fact]
    public async Task Viewer_IsDeniedOnEveryTagWrite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var tag = await NewTagAsync(tags, "demo");
        var device = (await fx.Get<IResourceQueryService>().GetDeviceRowsAsync())[0];
        var site = (await fx.Get<ISiteQueryService>().GetSitesAsync())[0];
        var net = await NewNetworkAsync(fx, "Red viewer", 3903);

        await fx.SwitchToAsync("Javier Ruiz"); // lector con ámbito de organización
        P1TestHelpers.AssertDenied(await tags.SaveTagAsync(null, new TagDraft("nueva", TagColorTokens.Default)));
        P1TestHelpers.AssertDenied(await tags.SaveTagAsync(tag.Id, new TagDraft("otra", TagColorTokens.Default)));
        P1TestHelpers.AssertDenied(await tags.DeleteTagAsync(tag.Id));
        P1TestHelpers.AssertDenied(await tags.SetDeviceTagsAsync(device.Id, new[] { tag.Id }));
        P1TestHelpers.AssertDenied(await tags.SetSiteTagsAsync(site.Id, new[] { tag.Id }));
        P1TestHelpers.AssertDenied(await tags.SetNetworkTagsAsync(net.Id, new[] { tag.Id }));
        Assert.Equal((0, 0, 0), await BridgeCountsAsync(fx));
        Assert.Single(await tags.GetTagsAsync()); // la lectura sigue permitida
    }

    // ===================================================== Búsqueda global

    private static GlobalSearchGroupDto? Group(IReadOnlyList<GlobalSearchGroupDto> groups, GlobalSearchCategory c) => groups.FirstOrDefault(g => g.Category == c);

    [Fact]
    public async Task GlobalSearch_HashTag_FiltersByAllTags_MixesWithText_ListsNetworks_AndInvalidatesCache()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var search = fx.Get<IGlobalSearchService>();
        var demo = await NewTagAsync(tags, "demo");
        var other = await NewTagAsync(tags, "Otra");
        var devices = await fx.Get<IResourceQueryService>().GetDeviceRowsAsync();
        var sites = await fx.Get<ISiteQueryService>().GetSitesAsync();
        var net = await NewNetworkAsync(fx, "VLAN Etiquetada", 3904);

        // Antes de etiquetar nada, #demo no devuelve nada.
        Assert.Empty(await search.SearchAsync("#demo"));

        Assert.True((await tags.SetDeviceTagsAsync(devices[0].Id, new[] { demo.Id, other.Id })).Succeeded);
        Assert.True((await tags.SetDeviceTagsAsync(devices[1].Id, new[] { demo.Id })).Succeeded);
        Assert.True((await tags.SetSiteTagsAsync(sites[0].Id, new[] { demo.Id })).Succeeded);
        Assert.True((await tags.SetNetworkTagsAsync(net.Id, new[] { demo.Id, other.Id })).Succeeded);

        // Solo #demo: todas las entidades etiquetadas, en dispositivos, sitios y redes; ninguna otra categoría.
        var all = await search.SearchAsync("#demo", maxPerCategory: 50);
        Assert.Equal(new[] { GlobalSearchCategory.Device, GlobalSearchCategory.Site, GlobalSearchCategory.Network }, all.Select(g => g.Category).ToArray());
        Assert.Equal(2, Group(all, GlobalSearchCategory.Device)!.Items.Count);
        Assert.Equal(sites[0].Id.Value, Assert.Single(Group(all, GlobalSearchCategory.Site)!.Items).EntityId);
        var netHit = Assert.Single(Group(all, GlobalSearchCategory.Network)!.Items);
        Assert.Equal(net.Id.Value, netHit.EntityId);
        Assert.Contains("#demo", netHit.Subtitle);

        // AND: #demo #otra deja un equipo y la red; el alias tag: y la mayúscula/acento no cambian el resultado.
        foreach (var q in new[] { "#demo #otra", "tag:demo etiqueta:OTRA", "#DEMO #Otra" })
        {
            var and = await search.SearchAsync(q, 50);
            Assert.Equal(devices[0].Id.Value, Assert.Single(Group(and, GlobalSearchCategory.Device)!.Items).EntityId);
            Assert.Null(Group(and, GlobalSearchCategory.Site));
            Assert.Equal(net.Id.Value, Assert.Single(Group(and, GlobalSearchCategory.Network)!.Items).EntityId);
        }

        // Mezcla con texto: el resto puntúa normal dentro de lo etiquetado.
        var mixed = await search.SearchAsync($"#demo {devices[1].Name}", 50);
        Assert.Equal(devices[1].Id.Value, Group(mixed, GlobalSearchCategory.Device)!.Items[0].EntityId);
        Assert.Null(Group(mixed, GlobalSearchCategory.Network));
        Assert.Empty(await search.SearchAsync("#demo zzzznomatch"));

        // Sin filtro, la red aparece por nombre/VLAN ID en su categoría.
        Assert.Equal(net.Id.Value, Group(await search.SearchAsync("etiquetada"), GlobalSearchCategory.Network)!.Items[0].EntityId);
        Assert.Equal(net.Id.Value, Group(await search.SearchAsync("vlan 3904"), GlobalSearchCategory.Network)!.Items[0].EntityId);

        // Invalidación de caché: quitar etiquetas se refleja en la siguiente búsqueda.
        Assert.True((await tags.SetDeviceTagsAsync(devices[0].Id, Array.Empty<TagId>())).Succeeded);
        var after = await search.SearchAsync("#demo #otra", 50);
        Assert.Null(Group(after, GlobalSearchCategory.Device));
        Assert.Single(Group(await search.SearchAsync("#demo", 50), GlobalSearchCategory.Device)!.Items);
        Assert.True((await tags.DeleteTagAsync(demo.Id)).Succeeded);
        Assert.Empty(await search.SearchAsync("#demo"));
    }

    [Fact]
    public async Task GlobalSearch_NumericHash_StillSearchesPortNumber()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var groups = await fx.Get<IGlobalSearchService>().SearchAsync("#1", 10);
        Assert.NotNull(Group(groups, GlobalSearchCategory.Port));
    }

    // ===================================================== Recursos

    [Fact]
    public async Task ResourceRows_CarryTagsInBatch_AndFilterReducesRows()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var tags = fx.Get<ITagService>();
        var demo = await NewTagAsync(tags, "demo", "RpLinkUpBrush");
        var other = await NewTagAsync(tags, "otra");
        var resources = fx.Get<IResourceQueryService>();
        var devices = await resources.GetDeviceRowsAsync();
        Assert.All(devices, d => Assert.Null(d.Tags));
        Assert.True((await tags.SetDeviceTagsAsync(devices[0].Id, new[] { demo.Id, other.Id })).Succeeded);
        Assert.True((await tags.SetDeviceTagsAsync(devices[1].Id, new[] { demo.Id })).Succeeded);
        var sites = await fx.Get<ISiteQueryService>().GetSitesAsync();
        Assert.True((await tags.SetSiteTagsAsync(sites[0].Id, new[] { other.Id })).Succeeded);

        var rows = await resources.GetDeviceRowsAsync();
        var wanted = TagQuery.Parse("#demo").Tags;
        Assert.Equal(2, rows.Count(r => TagQuery.Matches(wanted, r.Tags?.Select(t => TagQuery.Fold(t.Name)))));
        Assert.Equal(1, rows.Count(r => TagQuery.Matches(TagQuery.Parse("#demo #otra").Tags, r.Tags?.Select(t => TagQuery.Fold(t.Name)))));
        Assert.Equal("RpLinkUpBrush", rows.Single(r => r.Id == devices[1].Id).Tags!.Single().ColorTokenKey);
        Assert.Equal("otra", (await fx.Get<ISiteQueryService>().GetSitesAsync()).Single(s => s.Id == sites[0].Id).Tags!.Single().Name);

        var listed = await tags.GetTagsAsync();
        Assert.Equal(2, listed.Single(t => t.Name == "demo").DeviceCount);
        Assert.Equal(1, listed.Single(t => t.Name == "otra").SiteCount);
    }

    // ===================================================== Migración

    /// <summary>Inserta una fila rellenando con valores neutros el resto de columnas obligatorias sin valor por defecto.</summary>
    private static async Task InsertAsync(System.Data.Common.DbConnection connection, string table, params (string Column, object Value)[] values)
    {
        var given = values.ToDictionary(v => v.Column, v => v.Value);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = $"SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('{table}')";
            await using var r = await info.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var name = r.GetString(0);
                if (given.ContainsKey(name) || r.GetInt32(2) == 0 || !r.IsDBNull(3)) continue;
                given[name] = r.GetString(1).ToUpperInvariant() is "INTEGER" or "REAL" ? 0 : "x";
            }
        }

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"INSERT INTO {table} ({string.Join(", ", given.Keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", given.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var v in given.Values) cmd.Parameters.Add(new SqliteParameter($"$p{n++}", v));
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Migration_UpgradeFromOrc258_KeepsData_AndIsHealthy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"orc259-tags-{Guid.NewGuid():N}.db");
        const string previous = "20261204105014_Orc258SnmpTopology";
        static string G() => Guid.NewGuid().ToString().ToUpperInvariant();
        string rack = G(), dev = G(), p1 = G(), net = G();
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                Assert.EndsWith("_Orc259Tags", (await db.Database.GetPendingMigrationsAsync()).Single());
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await InsertAsync(connection, "Racks", ("Id", rack), ("Name", "R-UP"), ("HeightU", 42));
                await InsertAsync(connection, "Devices", ("Id", dev), ("RackId", rack), ("Name", "SW-UP"), ("Kind", "Switch"), ("PositionU", 1), ("HeightU", 1));
                await InsertAsync(connection, "Ports", ("Id", p1), ("DeviceId", dev), ("Face", "Front"), ("Number", 1), ("Medium", "Rj45"), ("State", "Free"));
                await InsertAsync(connection, "Networks", ("Id", net), ("Kind", "Vlan"), ("Name", "N-UP"), ("VlanTag", 77), ("Cidr", "10.77.0.0/24"), ("ColorTokenKey", "RpAccentBrush"), ("SortOrder", 0));
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                var d = await db.Devices.AsNoTracking().SingleAsync(x => x.Id == Guid.Parse(dev));
                Assert.Equal("SW-UP", d.Name);
                Assert.Equal(1, await db.Ports.CountAsync(p => p.DeviceId == d.Id));
                Assert.Equal("N-UP", (await db.Networks.SingleAsync(n => n.Id == Guid.Parse(net))).Name);
                Assert.Equal(0, await db.Tags.CountAsync());
                Assert.Equal(0, await db.DeviceTags.CountAsync() + await db.SiteTags.CountAsync() + await db.NetworkTags.CountAsync());

                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var integrity = connection.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check";
                Assert.Equal("ok", (string)(await integrity.ExecuteScalarAsync())!);
                await using var fk = connection.CreateCommand();
                fk.CommandText = "PRAGMA foreign_key_check";
                await using var reader = await fk.ExecuteReaderAsync();
                Assert.False(await reader.ReadAsync(), "foreign_key_check debe estar vacío");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ===================================================== .resw

    [Fact]
    public void Resw_TagKeys_ExistWithExactParityInBothLanguages()
    {
        var es = ReadKeys("es-ES");
        var en = ReadKeys("en-US");
        Assert.Equal(es.OrderBy(k => k, StringComparer.Ordinal), en.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Contains(es, k => k.StartsWith("Tags_", StringComparison.Ordinal));
    }

    private static HashSet<string> ReadKeys(string language)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RackPulse.sln"))) dir = dir.Parent;
        var path = Path.Combine(dir!.FullName, "src", "RackPulse.App", "Strings", language, "Resources.resw");
        return XDocument.Load(path).Root!.Elements("data").Select(e => (string)e.Attribute("name")!).ToHashSet(StringComparer.Ordinal);
    }
}
