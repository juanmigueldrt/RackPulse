using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Data.Naming;
using RackPulse.Data.Persistence;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-224: esquema de nombres configurable (reglas, organización, generación y uso real).</summary>
public sealed class P3NamingSchemeTests
{
    // ORC-236: tras los 14 prefijos históricos (mismo orden) se añaden los 8 de hostelería y oficina.
    private static readonly string[] LegacyPrefixes =
    {
        "SW", "RT", "PP", "SRV", "UPS", "FW", "ACC", "PC", "AP", "CAM", "PRN", "EQ", "RACK", "R",
        "TPV", "IMC", "PDA", "DAT", "KDS", "ALT", "TV", "TEL",
    };

    /// <summary>Base demo + <see cref="P3DataUpgrade"/> (lo que hace el arranque de la app): siembra las 14 reglas globales.</summary>
    private static async Task<SqliteTestFixture> UpgradedFixtureAsync()
    {
        var fx = await SqliteTestFixture.CreateAsync();
        await using var db = fx.CreateDbContext();
        await P3DataUpgrade.ApplyAsync(db);
        return fx;
    }

    // =====================================================================================================
    // Reglas por defecto
    // =====================================================================================================

    [Fact]
    public async Task DefaultRules_ReproduceLegacyPrefixesInOrder()
    {
        await using var fx = await UpgradedFixtureAsync();
        var config = await fx.Get<INamingSchemeService>().GetConfigAsync();

        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, config.OrganizationId); // sin organización explícita: la activa
        Assert.Equal(LegacyPrefixes, config.Rules.Select(r => r.Prefix));
        Assert.Equal(LegacyPrefixes, NamingSchemeDefaults.Rules.Select(r => r.Prefix));
        Assert.All(config.Rules, r => Assert.Equal("-", r.Separator));
        Assert.All(config.Rules, r => Assert.Equal(1, r.StartIndex));
        Assert.All(config.Rules, r => Assert.Null(r.Pattern));
        Assert.Equal(new[] { "PC", "R" }, config.Rules.Where(r => r.ZeroPadding == 3).Select(r => r.Prefix));
        Assert.Equal(NamingSchemeDefaults.DevicePattern, config.RuleFor(NamingCategory.ForDevice(DeviceKind.Switch)).EffectivePattern);
        Assert.Equal(NamingSchemeDefaults.SimplePattern, config.RuleFor(NamingCategory.Rack).EffectivePattern);
        Assert.Equal("ACC", NamingSchemeDefaults.DevicePrefixFor((DeviceKind)999));

        // La configuración persistida coincide con NamingSchemeDefaults (14 reglas globales sembradas).
        await using var db = fx.CreateDbContext();
        Assert.Equal(LegacyPrefixes.Length, await db.NamingSchemeRules.CountAsync(r => r.OrganizationId == null));
    }

    [Theory]
    [InlineData(DeviceKind.Switch, "SW-CPD-01")]
    [InlineData(DeviceKind.Router, "RT-CPD-01")]
    [InlineData(DeviceKind.PatchPanel, "PP-CPD-01")]
    [InlineData(DeviceKind.Server, "SRV-CPD-01")]
    [InlineData(DeviceKind.Ups, "UPS-CPD-01")]
    [InlineData(DeviceKind.Firewall, "FW-CPD-01")]
    [InlineData(DeviceKind.Accessory, "ACC-CPD-01")]
    public async Task CreateDevice_WithoutName_UsesDefaultScheme(DeviceKind kind, string expected)
    {
        await using var fx = await UpgradedFixtureAsync();
        var racks = fx.Get<IRackCommandService>();
        var rack = (await racks.CreateRackAsync(new CreateRackCommand("RACK-CPD", "CPD", 42))).Value!;

        Assert.Equal(expected, (await fx.Get<INamingSchemeService>().GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(kind), rack.Id))).Value);
        var device = await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, kind, 1));
        Assert.True(device.Succeeded, device.ToString());
        Assert.Equal(expected, device.Value!.Name);
    }

    [Fact]
    public async Task Generate_NonDeviceCategories_FollowDefaultsAndSkipUsedNames()
    {
        await using var fx = await UpgradedFixtureAsync();
        var naming = fx.Get<INamingSchemeService>();
        await using var db = fx.CreateDbContext();
        var rackNames = await db.Racks.Select(r => r.Name).ToListAsync();
        var outletCodes = await db.Outlets.Select(o => o.Code).ToListAsync();
        var endpointNames = await db.Endpoints.Select(e => e.Name).ToListAsync();

        var rack = (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.Rack))).Value!;
        Assert.Matches("^RACK-\\d{2,}$", rack);
        Assert.DoesNotContain(rack, rackNames, StringComparer.OrdinalIgnoreCase);

        var outlet = (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.Outlet))).Value!;
        Assert.Matches("^R-\\d{3,}$", outlet);
        Assert.DoesNotContain(outlet, outletCodes, StringComparer.OrdinalIgnoreCase);

        foreach (var (kind, prefix, pad) in new[] { (EndpointKind.Pc, "PC", 3), (EndpointKind.AccessPoint, "AP", 2), (EndpointKind.IpCamera, "CAM", 2), (EndpointKind.Printer, "PRN", 2), (EndpointKind.Other, "EQ", 2) })
        {
            var name = (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForEndpoint(kind)))).Value!;
            Assert.Matches($"^{prefix}-\\d{{{pad},}}$", name);
            Assert.DoesNotContain(name, endpointNames, StringComparer.OrdinalIgnoreCase);
        }

        // Errores de entrada.
        AssertFails(await naming.GenerateNameAsync(new GenerateDeviceNameRequest(" ")), CommandErrorCode.InvalidInput);
        AssertFails(await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(DeviceKind.Switch))), CommandErrorCode.InvalidInput);
        AssertFails(await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(DeviceKind.Switch), new RackId(Guid.NewGuid()))), CommandErrorCode.NotFound);
    }

    // =====================================================================================================
    // Guardar / validar / restablecer
    // =====================================================================================================

    [Fact]
    public async Task SaveRule_PersistsNormalizedRule_RecordsActivityOnlyOnChange_AndAffectsGeneration()
    {
        await using var fx = await UpgradedFixtureAsync();
        var naming = fx.Get<INamingSchemeService>();
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-CPD", "CPD", 42))).Value!;
        var sw = (await naming.GetConfigAsync()).RuleFor(NamingCategory.ForDevice(DeviceKind.Switch));

        var saved = await naming.SaveRuleAsync(sw with { Prefix = "  SWX ", Separator = " _ ", ZeroPadding = 3, StartIndex = 5, DisplayName = "  Switch LAN " });
        Assert.True(saved.Succeeded, saved.ToString());
        Assert.Equal(("SWX", "_", 3, 5, "Switch LAN"), (saved.Value!.Prefix, saved.Value.Separator, saved.Value.ZeroPadding, saved.Value.StartIndex, saved.Value.DisplayName));
        Assert.Equal("SWX_CPD_005", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(DeviceKind.Switch), rack.Id))).Value);
        Assert.Equal("SWX_CPD_005", (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 1))).Value!.Name);

        await using (var db = fx.CreateDbContext())
        {
            var row = await db.NamingSchemeRules.AsNoTracking().SingleAsync(r => r.OrganizationId == null && r.Category == sw.Category);
            Assert.Equal("SWX", row.Prefix);
            Assert.Equal(LegacyPrefixes.Length, await db.NamingSchemeRules.CountAsync());
        }
        var messages = await fx.ActivityMessagesAsync();
        Assert.Contains("Regla de nombres «Switch LAN» guardada (global; ej. SWX_CPD_005)", messages);

        // Mismo contenido → sin nueva Actividad.
        var before = await fx.ActivityCountAsync();
        Assert.True((await naming.SaveRuleAsync(saved.Value)).Succeeded);
        Assert.Equal(before, await fx.ActivityCountAsync());

        // Patrón personalizado.
        var custom = await naming.SaveRuleAsync(saved.Value with { Pattern = "{prefix}{sep}{n}{sep}{rack}", ZeroPadding = 2, StartIndex = 1 });
        Assert.True(custom.Succeeded, custom.ToString());
        Assert.Equal("SWX_01_CPD", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForDevice(DeviceKind.Switch), rack.Id))).Value);
    }

    public static TheoryData<string, NamingSchemeRuleDto> InvalidRules()
    {
        var sw = NamingSchemeDefaults.RuleFor(NamingCategory.ForDevice(DeviceKind.Switch));
        return new TheoryData<string, NamingSchemeRuleDto>
        {
            { "prefijo vacío", sw with { Prefix = "  " } },
            { "prefijo con espacio", sw with { Prefix = "S W" } },
            { "prefijo largo", sw with { Prefix = new string('P', 17) } },
            { "separador largo", sw with { Separator = "-----" } },
            { "separador con espacio", sw with { Separator = "a b" } },
            { "ceros negativos", sw with { ZeroPadding = -1 } },
            { "ceros excesivos", sw with { ZeroPadding = 9 } },
            { "inicio negativo", sw with { StartIndex = -1 } },
            { "patrón sin contador", sw with { Pattern = "{prefix}{sep}{rack}" } },
            { "token desconocido", sw with { Pattern = "{prefix}{sep}{foo}{n}" } },
            { "llave sin cerrar", sw with { Pattern = "{prefix}{n}{rack" } },
            { "carácter de control", sw with { Pattern = "{prefix}\u0001{n}" } },
            { "categoría vacía", sw with { Category = " " } },
        };
    }

    [Theory]
    [MemberData(nameof(InvalidRules))]
    public async Task SaveRule_InvalidRule_IsRejected_AndNothingIsStored(string reason, NamingSchemeRuleDto rule)
    {
        await using var fx = await UpgradedFixtureAsync();
        var naming = fx.Get<INamingSchemeService>();
        var before = await fx.ActivityCountAsync();
        var result = await naming.SaveRuleAsync(rule);
        Assert.True(result.Failed, reason);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        Assert.Equal(before, await fx.ActivityCountAsync());
        Assert.Equal(LegacyPrefixes, (await naming.GetConfigAsync()).Rules.Select(r => r.Prefix));
        Assert.NotNull(SqliteNamingSchemeService.ValidateRule(SqliteNamingSchemeService.Normalize(rule)));
    }

    [Fact]
    public async Task SaveConfig_And_ResetToDefaults_Global()
    {
        await using var fx = await UpgradedFixtureAsync();
        var naming = Assert.IsType<SqliteNamingSchemeService>(fx.Get<INamingSchemeService>());
        var config = await naming.GetConfigAsync();

        var edited = config with  // OrganizationId = null → reglas globales
        {
            OrganizationId = null,
            Rules = config.Rules.Select(r => r.Prefix switch
            {
                "SW" => r with { Prefix = "LAN" },
                "RT" => r with { Prefix = "GW", Separator = "." },
                _ => r,
            }).ToList(),
        };
        var saved = await naming.SaveConfigAsync(edited);
        Assert.True(saved.Succeeded, saved.ToString());
        Assert.Equal("LAN", saved.Value!.RuleFor(NamingCategory.ForDevice(DeviceKind.Switch)).Prefix);
        Assert.Equal(".", saved.Value.RuleFor(NamingCategory.ForDevice(DeviceKind.Router)).Separator);
        Assert.Contains("Esquema de nombres guardado: 2 regla(s) (global)", await fx.ActivityMessagesAsync());

        // Repetidas / inválidas → InvalidInput sin cambios.
        var dup = edited with { Rules = edited.Rules.Concat(new[] { edited.Rules[0] }).ToList() };
        AssertFails(await naming.SaveConfigAsync(dup), CommandErrorCode.InvalidInput);
        var bad = edited with { Rules = edited.Rules.Select(r => r.Prefix == "PP" ? r with { ZeroPadding = 7 } : r).ToList() };
        var badResult = await naming.SaveConfigAsync(bad);
        AssertFails(badResult, CommandErrorCode.InvalidInput);
        Assert.StartsWith("Patch panel:", badResult.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(2, (await naming.GetConfigAsync()).RuleFor(NamingCategory.ForDevice(DeviceKind.PatchPanel)).ZeroPadding);

        // Restablecer global → prefijos legacy y 14 filas.
        Assert.True((await naming.ResetToDefaultsAsync()).Succeeded);
        Assert.Equal(LegacyPrefixes, (await naming.GetConfigAsync()).Rules.Select(r => r.Prefix));
        await using (var db = fx.CreateDbContext())
            Assert.Equal(LegacyPrefixes.Length, await db.NamingSchemeRules.CountAsync(r => r.OrganizationId == null));
        Assert.Contains("Esquema de nombres global restablecido a los valores por defecto", await fx.ActivityMessagesAsync());
    }

    // =====================================================================================================
    // Sobrescritura por organización
    // =====================================================================================================

    [Fact]
    public async Task OrganizationRules_OverrideGlobal_FallBackToGlobal_AndResetPerOrganization()
    {
        await using var fx = await UpgradedFixtureAsync();
        var naming = fx.Get<INamingSchemeService>();
        var beta = await fx.NewOrganizationAsync("Beta Nombres");
        var swCat = NamingCategory.ForDevice(DeviceKind.Switch);
        var rtCat = NamingCategory.ForDevice(DeviceKind.Router);

        // Global: router «GW»; Beta: switch «BSW».
        var globalRt = (await naming.GetConfigAsync()).RuleFor(rtCat);
        Assert.True((await naming.SaveRuleAsync(globalRt with { Prefix = "GW" })).Succeeded);
        var betaSw = await naming.SaveRuleAsync(NamingSchemeDefaults.RuleFor(swCat) with { OrganizationId = beta.Id, Prefix = "BSW" });
        Assert.True(betaSw.Succeeded, betaSw.ToString());
        Assert.Contains(await fx.ActivityMessagesAsync(), m => m.StartsWith("Regla de nombres «Switch» guardada (organización;", StringComparison.Ordinal));
        AssertFails(await naming.SaveRuleAsync(NamingSchemeDefaults.RuleFor(swCat) with { OrganizationId = new OrganizationId(Guid.NewGuid()), Prefix = "X" }), CommandErrorCode.NotFound);

        var betaConfig = await naming.GetConfigAsync(beta.Id);
        Assert.Equal(beta.Id, betaConfig.OrganizationId);
        Assert.Equal("BSW", betaConfig.RuleFor(swCat).Prefix);
        Assert.Equal("GW", betaConfig.RuleFor(rtCat).Prefix); // hereda la global
        Assert.Equal(LegacyPrefixes.Length, betaConfig.Rules.Count);
        Assert.Equal("SW", (await naming.GetConfigAsync(OrganizationDefaults.DefaultOrganizationId)).RuleFor(swCat).Prefix);
        Assert.Equal("SW", (await naming.GetConfigAsync()).RuleFor(swCat).Prefix);

        // La organización activa decide la regla (sin pasarla explícitamente), también al crear equipos.
        await fx.SwitchOrganizationAsync(beta.Id);
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Beta Nombres");
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-BN", "P0", 24, floor.Id, new PlanPoint(100, 100)))).Value!;
        Assert.Equal("BSW", (await naming.GetConfigAsync()).RuleFor(swCat).Prefix);
        Assert.Equal("BSW-BN-01", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(swCat, rack.Id))).Value);
        Assert.Equal("BSW-BN-01", (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 1))).Value!.Name);
        Assert.Equal("GW-BN-01", (await fx.Get<IRackCommandService>().CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Router, 2))).Value!.Name);
        Assert.Equal("SW-BN-01", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(swCat, rack.Id, OrganizationId: OrganizationDefaults.DefaultOrganizationId))).Value);

        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        Assert.Equal("SW-BN-01", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(swCat, rack.Id))).Value);

        // Restablecer Beta: borra sus reglas propias y vuelve a heredar las globales (que no cambian).
        Assert.True((await naming.ResetToDefaultsAsync(beta.Id)).Succeeded);
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(0, await db.NamingSchemeRules.CountAsync(r => r.OrganizationId == beta.Id.Value));
            Assert.Equal("GW", (await db.NamingSchemeRules.SingleAsync(r => r.OrganizationId == null && r.Category == rtCat)).Prefix);
        }
        Assert.Equal("SW", (await naming.GetConfigAsync(beta.Id)).RuleFor(swCat).Prefix);
        Assert.Contains(await fx.ActivityMessagesAsync(), m => m.StartsWith("Esquema de nombres de la organización restablecido (1 regla(s)", StringComparison.Ordinal));
    }

    // =====================================================================================================
    // Generación sin colisiones y uso real
    // =====================================================================================================

    [Fact]
    public async Task Generation_IncrementsPastExistingCodes_InRackLayoutAndInfrastructureServices()
    {
        await using var fx = await UpgradedFixtureAsync();
        var racks = fx.Get<IRackCommandService>();
        var naming = fx.Get<INamingSchemeService>();
        var rack = (await racks.CreateRackAsync(new CreateRackCommand("RACK-CPD", "CPD", 42))).Value!;
        var swCat = NamingCategory.ForDevice(DeviceKind.Switch);

        Assert.True((await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 1, Name: "SW-CPD-01"))).Succeeded);
        Assert.True((await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 2, Name: "sw-cpd-02"))).Succeeded); // sin distinguir mayúsculas
        Assert.True((await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 4, Name: "SW-CPD-04"))).Succeeded);
        Assert.Equal("SW-CPD-03", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(swCat, rack.Id))).Value);

        var auto1 = await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 3));
        Assert.Equal("SW-CPD-03", auto1.Value!.Name);
        var auto2 = await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 5));
        Assert.Equal("SW-CPD-05", auto2.Value!.Name);

        // Montaje desde plantilla (SqliteRackLayoutEditService) con el mismo esquema.
        Guid templateId;
        await using (var db = fx.CreateDbContext())
            templateId = await db.DeviceTemplates.AsNoTracking().Where(t => t.Kind == DeviceKind.Switch && t.HeightU == 1).Select(t => t.Id).FirstAsync();
        var fromTemplate = await fx.Get<IRackLayoutEditService>().AddDeviceFromTemplateAsync(rack.Id, new DeviceTemplateId(templateId), 10, RackFace.Front);
        Assert.Equal("SW-CPD-06", fromTemplate.Name);

        // Los nombres de otro rack no cuentan (ámbito = rack).
        var other = (await racks.CreateRackAsync(new CreateRackCommand("RACK-OTRO", "x", 12))).Value!;
        Assert.Equal("SW-OTRO-01", (await racks.CreateDeviceAsync(new CreateDeviceCommand(other.Id, DeviceKind.Switch, 1))).Value!.Name);

        // Con un esquema configurado, la plantilla también lo respeta y sigue sin colisiones.
        var sw = (await naming.GetConfigAsync()).RuleFor(swCat);
        Assert.True((await naming.SaveRuleAsync(sw with { Pattern = "{site}{sep}{floor}{sep}{prefix}{sep}{n}" })).Succeeded);
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Norte");
        var placed = (await racks.CreateRackAsync(new CreateRackCommand("RACK-NORTE", "P0", 24, floor.Id, new PlanPoint(100, 100)))).Value!;
        Assert.Equal("SEDENORTE-P0-SW-01", (await racks.CreateDeviceAsync(new CreateDeviceCommand(placed.Id, DeviceKind.Switch, 1))).Value!.Name);
        Assert.Equal("SEDENORTE-P0-SW-02", (await fx.Get<IRackLayoutEditService>().AddDeviceFromTemplateAsync(placed.Id, new DeviceTemplateId(templateId), 5, RackFace.Front)).Name);

        await using (var db = fx.CreateDbContext())
        {
            var names = await db.Devices.Where(d => d.RackId == rack.Id.Value).Select(d => d.Name.ToUpper()).ToListAsync();
            Assert.Equal(names.Count, names.Distinct().Count());
        }
    }

    // =====================================================================================================
    // Permisos y Actividad
    // =====================================================================================================

    [Fact]
    public async Task PermissionGate_ReadOnlyUserCannotChangeScheme_AdminChangeIsAttributed()
    {
        await using var fx = await UpgradedFixtureAsync();
        var naming = Assert.IsType<SqliteNamingSchemeService>(fx.Get<INamingSchemeService>());
        var config = await naming.GetConfigAsync();
        var sw = config.RuleFor(NamingCategory.ForDevice(DeviceKind.Switch));

        await fx.SwitchToAsync("Sara Benítez");
        var before = await fx.ActivityCountAsync();
        AssertDenied(await naming.SaveRuleAsync(sw with { Prefix = "HACK" }));
        AssertDenied(await naming.SaveConfigAsync(config with { Rules = new[] { sw with { Prefix = "HACK" } } }));
        AssertDenied(await naming.ResetToDefaultsAsync());
        Assert.Equal(before, await fx.ActivityCountAsync());
        Assert.Equal("SW", (await naming.GetConfigAsync()).RuleFor(sw.Category).Prefix); // leer sí puede

        await fx.SwitchToAsync("Laura Gómez");
        Assert.True((await naming.SaveRuleAsync(sw with { Prefix = "CORE" })).Succeeded);
        await using var db = fx.CreateDbContext();
        var entry = await db.ActivityEntries.AsNoTracking().Where(e => e.Target == SqliteNamingSchemeService.ActivityTarget).OrderByDescending(e => e.At).FirstAsync();
        Assert.Equal("Laura Gómez", entry.UserName);
        Assert.Equal(ActivityCategory.Settings, entry.Category);
        Assert.Contains("ej. CORE-CPD-01", entry.Message, StringComparison.Ordinal);
    }
}
