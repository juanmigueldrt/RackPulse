using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Users;
using RackPulse.Core.Naming;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Tests;

/// <summary>Ola P3-0: migración P3SchemaUpdate, ajustes de datos y contratos puros de ORC-222 a ORC-229.</summary>
public sealed class P3FoundationTests
{
    private const string P1Migration = "20261129194855_P1SchemaUpdate";
    private const string P3Migration = "20261130072120_P3SchemaUpdate";

    // =====================================================================================================
    // Migración P1SchemaUpdate → P3SchemaUpdate sobre un archivo SQLite real con datos
    // =====================================================================================================

    [Fact]
    public async Task Migration_P3SchemaUpdate_UpgradesPopulatedP1Database_BackfillsAcmeAndKeepsIntegrity()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"p3-upgrade-{Guid.NewGuid():N}.db");
        const string site = "11111111-1111-1111-1111-111111111111";
        const string site2 = "11111111-1111-1111-1111-222222222222";
        const string floor = "22222222-2222-2222-2222-222222222222";
        const string room = "33333333-3333-3333-3333-333333333333";
        const string rack = "55555555-5555-5555-5555-555555555555";
        const string looseRack = "55555555-5555-5555-5555-666666666666";
        const string device = "66666666-6666-6666-6666-666666666666";
        const string user = "77777777-7777-7777-7777-777777777777";
        const string project = "88888888-8888-8888-8888-888888888888";
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);

            // 1) Base «P1»: InitialCreate + P1SchemaUpdate y datos con el esquema de entonces.
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(P1Migration);
                // ORC-236: tras P3SchemaUpdate pueden venir migraciones posteriores (UxSiteCategory…); P3 es la primera pendiente.
                Assert.Equal(P3Migration, (await db.Database.GetPendingMigrationsAsync()).First());
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $$"""
                    INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{{site}}', 'Sede', 'Calle 1', 'Madrid', 'Operativo', 40.4, -3.7, 'nota', 0);
                    INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{{site2}}', 'Almacén', 'Calle 2', 'Bilbao', 'Operativo', 43.2, -2.9, NULL, 1);
                    INSERT INTO Floors (Id, SiteId, Name, Level, PlanWidthPx, PlanHeightPx, PxPerMeter) VALUES ('{{floor}}', '{{site}}', 'P0', 0, 800, 600, 20);
                    INSERT INTO Rooms (Id, FloorId, Name, Category, OutlineJson, SortOrder, IsDefault, ShapeKind) VALUES ('{{room}}', '{{floor}}', 'CPD', 'Técnica', '[{"x":0,"y":0},{"x":200,"y":0},{"x":200,"y":200},{"x":0,"y":200}]', 0, 0, 'Rectangle');
                    INSERT INTO Racks (Id, Name, Location, HeightU, FloorId, PlanX, PlanY, RotationDeg, FootprintWidthPx, FootprintDepthPx, RoomId) VALUES ('{{rack}}', 'RACK-CPD', 'P0', 42, '{{floor}}', 100, 100, 0, 44, 56, '{{room}}');
                    INSERT INTO Racks (Id, Name, Location, HeightU, FloorId, PlanX, PlanY, RotationDeg, FootprintWidthPx, FootprintDepthPx, RoomId) VALUES ('{{looseRack}}', 'RACK-ALM', 'Almacén', 12, NULL, NULL, NULL, 0, 44, 56, NULL);
                    INSERT INTO Devices (Id, RackId, Name, Kind, Model, PositionU, HeightU, TemplateId, PoeBudgetWatts, Notes, Manufacturer) VALUES ('{{device}}', '{{rack}}', 'SW-CPD-01', 'Switch', 'Switch 24', 1, 1, NULL, NULL, NULL, 'Ubiquiti');
                    INSERT INTO Users (Id, Name, Email, Role, Permissions, Active, LastSeen, Scope, SortOrder, ScopeLevel) VALUES ('{{user}}', 'Admin', 'admin@example.com', 'Admin', 95, 1, NULL, 'Acceso total', 0, 'Global');
                    INSERT INTO Projects (Id, Code, Name, Customer, Created, Status, Summary) VALUES ('{{project}}', 'PRJ-1', 'Proyecto', 'Cliente', '2026-01-01', 'Activo', NULL);
                    INSERT INTO ProjectSites (ProjectId, SiteId, SortOrder) VALUES ('{{project}}', '{{site}}', 0);
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // 2) Arranque P3: solo falta P3SchemaUpdate; MigrateAndSeed aplica además P3DataUpgrade.
            await using (var db = new RackPulseDbContext(options))
            {
                Assert.False(await RackPulseDatabaseInitializer.MigrateAndSeedAsync(db));
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(P3Migration, applied);
                Assert.Equal(db.Database.GetMigrations().Count(), applied.Count);
            }

            // 3) Datos: organización semilla, backfill y columnas nuevas nulas.
            await using (var db = new RackPulseDbContext(options))
            {
                var org = Assert.Single(await db.Organizations.ToListAsync());
                Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, org.Id);
                Assert.Equal("Acme Industrial S.L.", org.Name);
                Assert.Equal(OrganizationDefaults.DefaultSlug, org.Slug);
                Assert.True(org.IsDefault);

                var sites = await db.Sites.ToListAsync();
                Assert.Equal(2, sites.Count);
                Assert.All(sites, s => Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, s.OrganizationId));
                Assert.All(sites, s => Assert.Null(s.ResponsiblePerson));
                Assert.Equal("nota", sites.Single(s => s.Name == "Sede").Notes); // la reconstrucción de Sites conserva todo
                Assert.Equal(1, await db.Floors.CountAsync()); // la cascada Sites → Floors no se disparó al reconstruir
                Assert.Equal(1, await db.ProjectSites.CountAsync());

                Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Projects.SingleAsync()).OrganizationId);
                var racks = await db.Racks.ToListAsync();
                Assert.Null(racks.Single(r => r.Name == "RACK-CPD").OrganizationId); // colocado: manda el sitio
                Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, racks.Single(r => r.Name == "RACK-ALM").OrganizationId);
                Assert.Null((await db.Devices.SingleAsync()).ResponsiblePerson);
                Assert.Null((await db.Users.SingleAsync()).PreferredLanguage);
                Assert.Empty(await db.UserInvitations.ToListAsync());

                var rules = await db.NamingSchemeRules.Where(r => r.OrganizationId == null).ToListAsync();
                Assert.Equal(NamingSchemeDefaults.Rules.Count, rules.Count);
                Assert.Equal("SW", rules.Single(r => r.Category == NamingCategory.ForDevice(DeviceKind.Switch)).Prefix);
            }

            // 4) Reabrir es idempotente.
            await using (var db = new RackPulseDbContext(options))
            {
                await RackPulseDatabaseInitializer.MigrateAndSeedAsync(db);
                Assert.Equal(0, (await P3DataUpgrade.ApplyAsync(db)).Total);
                Assert.Equal(NamingSchemeDefaults.Rules.Count, await db.NamingSchemeRules.CountAsync());
                Assert.Equal(1, await db.Organizations.CountAsync());
            }

            // 5) Integridad física + esquema P3 presente.
            await using (var raw = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                await raw.OpenAsync();
                Assert.Equal(new[] { "ok" }, await QueryColumnAsync(raw, "PRAGMA integrity_check"));
                Assert.Empty(await QueryColumnAsync(raw, "PRAGMA foreign_key_check"));
                await AssertP3SchemaAsync(raw);
                // La FK nueva existe y apunta a Organizations.
                Assert.Contains("Organizations", await QueryColumnAsync(raw, "SELECT \"table\" FROM pragma_foreign_key_list('Sites')"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Migration_FreshDatabase_SeedsAcme_AllSitesBelongToIt_AndForeignKeysHold()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using var db = fx.CreateDbContext();
        await P3DataUpgrade.ApplyAsync(db);

        Assert.Equal(OrganizationDefaults.DefaultName, (await db.Organizations.SingleAsync(o => o.IsDefault)).Name);
        Assert.NotEmpty(await db.Sites.ToListAsync());
        Assert.True(await db.Sites.AllAsync(s => s.OrganizationId == OrganizationDefaults.DefaultOrganizationGuid));

        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check";
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.False(await reader.ReadAsync());
    }

    [Fact]
    public async Task DataUpgrade_RepairsSitesPointingToMissingOrganization_AndDeduplicatesGlobalRules()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        await using (var db = fx.CreateDbContext())
        {
            await P3DataUpgrade.ApplyAsync(db);
            var other = new OrganizationEntity { Id = Guid.NewGuid(), Name = "Otra", Slug = "otra", CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow };
            db.Organizations.Add(other);
            db.Sites.Add(new SiteEntity { Id = Guid.NewGuid(), Name = "S", Address = "A", City = "C", Status = "Operativo", OrganizationId = other.Id });
            db.NamingSchemeRules.Add(new NamingSchemeRuleEntity { Id = Guid.NewGuid(), Category = NamingCategory.Rack, DisplayName = "Rack", Prefix = "RK", UpdatedAtUtc = DateTimeOffset.UtcNow.AddDays(1) });
            await db.SaveChangesAsync();
            // Borrado «a pelo» de la organización (FK desactivada) para simular una base inconsistente.
            await db.Database.OpenConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM Organizations WHERE Name = 'Otra';");
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
            await db.Database.CloseConnectionAsync();
        }

        await using (var db = fx.CreateDbContext())
        {
            var report = await P3DataUpgrade.ApplyAsync(db);
            Assert.Equal(1, report.SitesBackfilled);
            Assert.Equal(1, report.NamingRulesDeduplicated);
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Sites.SingleAsync()).OrganizationId);
            Assert.Equal("RK", (await db.NamingSchemeRules.SingleAsync(r => r.Category == NamingCategory.Rack)).Prefix); // se queda la más reciente
        }
    }

    // =====================================================================================================
    // Servicios base de la Ola P3-0
    // =====================================================================================================

    [Fact]
    public async Task Organizations_DefaultAndActiveContext_SwitchPersistsInAppSettings()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();
        var def = await orgs.GetDefaultOrganizationAsync();
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, def.Id);
        Assert.Equal("AI", def.Initials);
        Assert.True(def.SiteCount > 0);

        Guid otherId;
        await using (var db = fx.CreateDbContext())
        {
            otherId = Guid.NewGuid();
            db.Organizations.Add(new OrganizationEntity { Id = otherId, Name = "Beta Logistics", Slug = "beta-logistics", CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var context = fx.Get<IActiveOrganizationContext>();
        var events = new List<ActiveOrganizationChangedEventArgs>();
        context.Changed += (_, e) => events.Add(e);
        Assert.Equal(def.Id, (await context.InitializeAsync()).Id);
        var switched = await context.SwitchAsync(new OrganizationId(otherId));
        Assert.True(switched.Succeeded, switched.ErrorMessage);
        Assert.Equal(otherId, context.CurrentId.Value);
        Assert.Equal(2, events.Count);
        Assert.Equal(def.Id, events[1].Previous!.Id);
        Assert.Equal(otherId, (await orgs.GetPersistedActiveOrganizationIdAsync()).Value);
        Assert.False((await context.SwitchAsync(new OrganizationId(Guid.NewGuid()))).Succeeded);

        // ORC-229: el alta ya es real (ya no es un stub NotImplemented).
        var created = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Gamma Labs"));
        Assert.True(created.Succeeded, created.ErrorMessage);
        Assert.NotEqual(Contracts.Commands.CommandErrorCode.NotImplemented, created.ErrorCode);
    }

    [Fact]
    public async Task NamingScheme_DefaultConfig_GeneratesLegacyDeviceNames()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using (var db = fx.CreateDbContext()) await P3DataUpgrade.ApplyAsync(db);
        var naming = fx.Get<INamingSchemeService>();

        var config = await naming.GetConfigAsync();
        Assert.Equal(NamingSchemeDefaults.Rules.Count, config.Rules.Count);

        await using var read = fx.CreateDbContext();
        var rack = await read.Racks.AsNoTracking().OrderBy(r => r.Name).FirstAsync(r => r.Devices.Any());
        var used = await read.Devices.Where(d => d.RackId == rack.Id).Select(d => d.Name).ToListAsync();
        foreach (var kind in Enum.GetValues<DeviceKind>())
        {
            var result = await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(kind), new RackId(rack.Id)));
            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal(LegacyName(NamingSchemeDefaults.DevicePrefixFor(kind), rack.Name, used), result.Value);
        }

        Assert.False((await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(DeviceKind.Switch)))).Succeeded);
    }

    [Fact]
    public async Task LanguagePreference_RoundTripsAndNormalizes()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        Guid userId;
        await using (var db = fx.CreateDbContext()) userId = (await db.Users.FirstAsync()).Id;
        var prefs = fx.Get<IUserLanguagePreferenceService>();
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(new UserId(userId)));
        Assert.True((await prefs.SetPreferredLanguageAsync(new UserId(userId), "en")).Succeeded);
        Assert.Equal(SupportedLanguages.English, await prefs.GetPreferredLanguageAsync(new UserId(userId)));
        await using (var db = fx.CreateDbContext()) Assert.Equal("en-US", (await db.Users.SingleAsync(u => u.Id == userId)).PreferredLanguage);
        Assert.False((await prefs.SetPreferredLanguageAsync(new UserId(Guid.NewGuid()), "es-ES")).Succeeded);
    }

    [Fact]
    public async Task P3Services_AreRegistered_AndBehaveForReal()
    {
        // P3-B Integración: ya no quedan servicios NotImplemented en RackPulse.Data.
        await using var fx = await SqliteTestFixture.CreateAsync();
        Assert.NotEmpty(await fx.Get<IOrganizationService>().GetOrganizationsAsync());
        Assert.Empty(await fx.Get<IUserInvitationService>().GetInvitationsAsync());

        var move = await fx.Get<IHierarchyMoveService>().MoveRoomToFloorAsync(new RoomId(Guid.NewGuid()), new FloorId(Guid.NewGuid()));
        Assert.True(move.Failed);
        Assert.Equal(Contracts.Commands.CommandErrorCode.NotFound, move.ErrorCode);
        Assert.NotEqual(Contracts.Commands.CommandErrorCode.NotImplemented, move.ErrorCode);

        var naming = await fx.Get<INamingSchemeService>().GetConfigAsync();
        Assert.NotEmpty(naming.Rules);

        var export = await fx.Get<IResourceExportService>().ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices), ResourceExportFormat.Csv));
        Assert.True(export.Success, export.ErrorMessage);
        Assert.Equal(ResourceExportFormat.Csv, export.Format);
        Assert.True(export.Content is { Length: > 0 } || export.OutputFilePath is not null);
    }

    // =====================================================================================================
    // Contratos puros
    // =====================================================================================================

    [Theory]
    [InlineData(DeviceKind.Switch, "RACK-CPD", "SW-CPD-01")]
    [InlineData(DeviceKind.Router, "RACK-CPD", "RT-CPD-01")]
    [InlineData(DeviceKind.PatchPanel, "RACK-P1-A", "PP-P1-A-01")]
    [InlineData(DeviceKind.Server, "MAIN", "SRV-MAIN-01")]
    [InlineData(DeviceKind.Ups, "RACK-X", "UPS-X-01")]
    [InlineData(DeviceKind.Firewall, "RACK-X", "FW-X-01")]
    [InlineData(DeviceKind.Accessory, "RACK-X", "ACC-X-01")]
    public void NameFormatter_DefaultRules_MatchLegacyPrefixes(DeviceKind kind, string rackName, string expected)
    {
        var rule = NamingSchemeDefaults.RuleFor(NamingCategory.ForDevice(kind));
        var ctx = new NamingContext(Rack: DeviceNameFormatter.RackCode(rackName));
        Assert.Equal(expected, DeviceNameFormatter.NextAvailable(rule, ctx, Array.Empty<string>()));
    }

    [Fact]
    public void NameFormatter_SkipsUsedNames_HonoursPaddingPatternAndEmptyTokens()
    {
        var sw = NamingSchemeDefaults.RuleFor(NamingCategory.ForDevice(DeviceKind.Switch));
        Assert.Equal("SW-CPD-03", DeviceNameFormatter.NextAvailable(sw, new NamingContext("CPD"), new[] { "sw-cpd-01", "SW-CPD-02" }));
        Assert.Equal("SW-01", DeviceNameFormatter.Format(sw, NamingContext.Empty, 1)); // sin rack no queda «SW--01»
        Assert.Equal("PC-001", DeviceNameFormatter.Format(NamingSchemeDefaults.RuleFor(NamingCategory.ForEndpoint(EndpointKind.Pc)), null, 1));
        Assert.Equal("R-114", DeviceNameFormatter.Format(NamingSchemeDefaults.RuleFor(NamingCategory.Outlet), null, 114));
        var custom = new NamingSchemeRuleDto(default, null, "Device.Switch", "Switch", "SWX", "_", 3, 10, "{site}{sep}{prefix}{sep}{n}");
        Assert.Equal("MAD_SWX_010", DeviceNameFormatter.NextAvailable(custom, new NamingContext(Site: "MAD"), Array.Empty<string>()));
        Assert.Null(DeviceNameFormatter.Validate(custom));
        Assert.NotNull(DeviceNameFormatter.Validate(custom with { Pattern = "{prefix}" }));
        Assert.NotNull(DeviceNameFormatter.Validate(custom with { ZeroPadding = 9 }));
    }

    [Fact]
    public void ResponsiblePerson_InheritsFromFloorOnlyWhenOwnIsBlank()
    {
        var own = ResponsiblePersonResolver.Resolve("  Ana  ", "Luis");
        Assert.Equal(("Ana", "Ana", false), (own.Own, own.Effective, own.IsInherited));
        var inherited = ResponsiblePersonResolver.Resolve("   ", "Luis");
        Assert.Equal((null, "Luis", true), (inherited.Own, inherited.Effective, inherited.IsInherited));
        Assert.Same(ResponsiblePersonInfo.None, ResponsiblePersonResolver.Resolve(null, " "));
        Assert.Equal("Keep", ResponsiblePersonResolver.ApplyEdit("Keep", null));
        Assert.Null(ResponsiblePersonResolver.ApplyEdit("Keep", ""));
        Assert.Equal(ResponsiblePersonResolver.MaxLength, ResponsiblePersonResolver.Normalize(new string('x', 300))!.Length);

        var room = new Contracts.Dtos.RoomDto(new RoomId(Guid.NewGuid()), new FloorId(Guid.NewGuid()), "CPD", "Técnica",
            Array.Empty<Contracts.Dtos.PlanPoint>(), ResponsiblePerson: null, EffectiveResponsiblePerson: "Luis");
        Assert.True(room.IsResponsibleInherited);
    }

    [Fact]
    public void Invitations_LinksTokensAndStatus()
    {
        var token = InvitationRules.GenerateToken();
        Assert.Equal(43, token.Length);
        Assert.DoesNotContain('+', token);
        Assert.NotEqual(token, InvitationRules.GenerateToken());

        var link = InvitationLinks.Build(token);
        Assert.StartsWith("rackpulse://invite?token=", link);
        Assert.True(InvitationLinks.TryParseToken("  RACKPULSE://Invite/?token=" + token + "&x=1 ", out var parsed));
        Assert.Equal(token, parsed);
        Assert.False(InvitationLinks.TryParseToken("rackpulse://site/" + Guid.NewGuid(), out _));
        Assert.False(InvitationLinks.TryParseToken("rackpulse://invite?token=", out _));

        var sent = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        var expires = InvitationRules.ExpiresAt(sent);
        Assert.Equal(sent.AddDays(7), expires);
        Assert.Equal(InvitationStatus.Pending, InvitationRules.StatusOf(expires, null, null, sent.AddDays(6)));
        Assert.Equal(InvitationStatus.Expired, InvitationRules.StatusOf(expires, null, null, sent.AddDays(7)));
        Assert.Equal(InvitationStatus.Accepted, InvitationRules.StatusOf(expires, sent, null, sent.AddDays(30)));
        Assert.Equal(InvitationStatus.Revoked, InvitationRules.StatusOf(expires, sent, sent, sent));
    }

    [Theory]
    [InlineData(null, "es-ES")]
    [InlineData("", "es-ES")]
    [InlineData("EN-us", "en-US")]
    [InlineData("en_GB", "en-US")]
    [InlineData("es-MX", "es-ES")]
    [InlineData("fr-FR", "es-ES")]
    public void Languages_Normalize(string? input, string expected) => Assert.Equal(expected, SupportedLanguages.Normalize(input));

    [Fact]
    public void CommandPalette_ParsesPrefixAndRanksMatches()
    {
        Assert.Equal(new CommandPaletteParsedQuery("tema", true), CommandPaletteQuery.Parse("  > tema "));
        Assert.Equal(new CommandPaletteParsedQuery("rack 1", false), CommandPaletteQuery.Parse("rack 1"));

        var actions = new[]
        {
            new CommandPaletteActionDto("nav.racks", "Ir a Racks", CommandPaletteSection.Navigation),
            new CommandPaletteActionDto("theme.toggle", "Cambiar tema", CommandPaletteSection.Appearance, Keywords: new[] { "oscuro", "claro" }),
            new CommandPaletteActionDto("export.pdf", "Exportar PDF", CommandPaletteSection.Export, Subtitle: "Informe del local"),
        };
        Assert.Equal("theme.toggle", Assert.Single(CommandPaletteQuery.Filter(actions, "OSCURO")).Id);
        Assert.Equal("nav.racks", CommandPaletteQuery.Filter(actions, "ra")[0].Id);
        Assert.Equal(3, CommandPaletteQuery.Filter(actions, "").Count);
        Assert.Equal("export.pdf", Assert.Single(CommandPaletteQuery.Filter(actions, "informe")).Id);
    }

    [Theory]
    [InlineData("Acme Industrial S.L.", "acme-industrial-s-l", "AI")]
    [InlineData("  Éxito  Logística  ", "exito-logistica", "ÉL")]
    [InlineData("!!!", "org", "!")]
    public void Organizations_SlugAndInitials(string name, string slug, string initials)
    {
        Assert.Equal(slug, OrganizationDefaults.Slugify(name));
        Assert.Equal(initials, OrganizationDefaults.InitialsOf(name));
    }

    [Fact]
    public void ResourceActions_DependOnTab_AndPermissions()
    {
        Assert.Contains(ResourceRowAction.Move, ResourceRowActions.For(ResourceTab.Rooms));
        Assert.DoesNotContain(ResourceRowAction.Delete, ResourceRowActions.For(ResourceTab.Connections));
        Assert.Equal(Permission.EditRacks, ResourceRowActions.RequiredPermission(ResourceRowAction.Delete));
        Assert.Null(ResourceRowActions.RequiredPermission(ResourceRowAction.Open));
    }

    // =====================================================================================================

    private static string LegacyName(string prefix, string rackName, IReadOnlyCollection<string> used)
    {
        // Copia literal del algoritmo previo (SqliteInfrastructureCommandService.CreateDeviceAsync).
        var names = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rackCode = rackName.Replace("RACK-", string.Empty, StringComparison.Ordinal);
        var n = 1;
        string name;
        do
        {
            name = $"{prefix}-{rackCode}-{n++:00}";
        }
        while (names.Contains(name));
        return name;
    }

    private static async Task AssertP3SchemaAsync(SqliteConnection raw)
    {
        var expectedColumns = new Dictionary<string, string[]>
        {
            ["Sites"] = new[] { "OrganizationId", "ResponsiblePerson" },
            ["Floors"] = new[] { "ResponsiblePerson" },
            ["Rooms"] = new[] { "ResponsiblePerson" },
            ["Devices"] = new[] { "ResponsiblePerson" },
            ["Racks"] = new[] { "OrganizationId" },
            ["Projects"] = new[] { "OrganizationId" },
            ["Users"] = new[] { "PreferredLanguage" },
            ["AppSettings"] = new[] { "ActiveOrganizationId" },
            ["Organizations"] = new[] { "Id", "Name", "Slug", "Description", "IsDefault", "CreatedAtUtc", "UpdatedAtUtc" },
            ["UserInvitations"] = new[] { "Id", "Email", "Role", "OrganizationId", "Token", "InvitedByUserId", "InvitedByEmail", "CreatedAtUtc", "ExpiresAtUtc", "AcceptedAtUtc", "RevokedAtUtc", "ResentCount", "LastSentAtUtc" },
            ["NamingSchemeRules"] = new[] { "Id", "OrganizationId", "Category", "Prefix", "Separator", "ZeroPadding", "StartIndex", "Pattern" },
        };
        foreach (var (table, columns) in expectedColumns)
        {
            var actual = await QueryColumnAsync(raw, $"SELECT name FROM pragma_table_info('{table}')");
            Assert.All(columns, c => Assert.Contains(c, actual));
        }
        var indexes = await QueryColumnAsync(raw, "SELECT name FROM sqlite_master WHERE type = 'index'");
        foreach (var ix in new[] { "IX_Sites_OrganizationId", "IX_Sites_Name", "IX_Racks_OrganizationId", "IX_Projects_OrganizationId", "IX_UserInvitations_Token", "IX_Organizations_Default", "IX_NamingSchemeRules_OrganizationId_Category" })
            Assert.Contains(ix, indexes);
    }

    private static async Task<List<string>> QueryColumnAsync(SqliteConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync()) values.Add(Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        return values;
    }
}
