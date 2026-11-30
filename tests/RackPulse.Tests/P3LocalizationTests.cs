using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.CommandPalette;
using RackPulse.Data.Localization;

namespace RackPulse.Tests;

/// <summary>
/// P3 · ORC-222 — Internacionalización: idioma por perfil (<c>Users.PreferredLanguage</c>), paridad de los <c>.resw</c>
/// es-ES/en-US (y sus <c>x:Uid</c>), textos de informes (<see cref="IReportTextProvider"/>), PDF y CSV localizados.
/// </summary>
public sealed class P3LocalizationTests
{
    private const string HqSiteName = P1TestHelpers.HqSiteName;

    // ------------------------------------------------------------------ idioma por perfil

    [Fact]
    public async Task PreferredLanguage_PersistsNormalizesAndFallsBackToSpanish()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var prefs = fx.Get<IUserLanguagePreferenceService>();
        var users = await fx.Get<IUserDirectoryService>().GetUsersAsync();
        var user = users.First();

        // Sin valor guardado → «es-ES».
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(user.Id));
        Assert.Null(user.PreferredLanguage);

        Assert.True((await prefs.SetPreferredLanguageAsync(user.Id, "en-US")).Succeeded);
        Assert.Equal(SupportedLanguages.English, await prefs.GetPreferredLanguageAsync(user.Id));
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal("en-US", await db.Users.Where(u => u.Id == user.Id.Value).Select(u => u.PreferredLanguage).SingleAsync());
        }

        // El DTO del directorio lo expone.
        var reloaded = (await fx.Get<IUserDirectoryService>().GetUsersAsync()).Single(u => u.Id == user.Id);
        Assert.Equal(SupportedLanguages.English, reloaded.PreferredLanguage);

        // Normalización: idioma neutro / variante regional → soportado; desconocido → por defecto.
        Assert.True((await prefs.SetPreferredLanguageAsync(user.Id, "es_mx")).Succeeded);
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(user.Id));
        Assert.True((await prefs.SetPreferredLanguageAsync(user.Id, "EN")).Succeeded);
        Assert.Equal(SupportedLanguages.English, await prefs.GetPreferredLanguageAsync(user.Id));
        Assert.True((await prefs.SetPreferredLanguageAsync(user.Id, "fr-FR")).Succeeded);
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(user.Id));

        // Nulo = volver al por defecto (columna nula).
        Assert.True((await prefs.SetPreferredLanguageAsync(user.Id, null)).Succeeded);
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(user.Id));
        await using (var db = fx.CreateDbContext())
        {
            Assert.Null(await db.Users.Where(u => u.Id == user.Id.Value).Select(u => u.PreferredLanguage).SingleAsync());
        }

        // Usuario inexistente: lectura con respaldo y escritura con error legible.
        var ghost = new UserId(Guid.NewGuid());
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(ghost));
        Assert.False((await prefs.SetPreferredLanguageAsync(ghost, "en-US")).Succeeded);

        Assert.Equal("es-ES", SupportedLanguages.Normalize(null));
        Assert.Equal("en-US", SupportedLanguages.Normalize("en-GB"));
        Assert.Equal("es-ES", SupportedLanguages.Normalize("de-DE"));
    }

    [Fact]
    public async Task PreferredLanguage_ChangeIsRecordedInActivity_AndUserEditKeepsOrUpdatesIt()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var directory = fx.Get<IUserDirectoryService>();
        var prefs = fx.Get<IUserLanguagePreferenceService>();
        var user = (await directory.GetUsersAsync()).First();

        Assert.True((await prefs.SetPreferredLanguageAsync(user.Id, SupportedLanguages.English)).Succeeded);
        await using (var db = fx.CreateDbContext())
        {
            Assert.Contains(await db.ActivityEntries.Select(a => a.Message).ToListAsync(), m => m.Contains("en-US", StringComparison.Ordinal));
        }

        // Editar el usuario sin idioma (nulo) conserva el guardado; con idioma lo actualiza (normalizado).
        var current = (await directory.GetUsersAsync()).Single(u => u.Id == user.Id);
        await directory.UpdateUserAsync(current with { PreferredLanguage = null });
        Assert.Equal(SupportedLanguages.English, await prefs.GetPreferredLanguageAsync(user.Id));
        await directory.UpdateUserAsync(current with { PreferredLanguage = "es" });
        Assert.Equal(SupportedLanguages.Spanish, await prefs.GetPreferredLanguageAsync(user.Id));
    }

    // ------------------------------------------------------------------ .resw + x:Uid

    [Fact]
    public void Resw_SpanishAndEnglish_HaveExactKeyParity_AndNoEmptyValues()
    {
        var es = ReadResw("es-ES");
        var en = ReadResw("en-US");

        Assert.NotEmpty(es);
        Assert.Empty(es.Keys.Except(en.Keys));
        Assert.Empty(en.Keys.Except(es.Keys));
        Assert.DoesNotContain(es, kv => string.IsNullOrWhiteSpace(kv.Value));
        Assert.DoesNotContain(en, kv => string.IsNullOrWhiteSpace(kv.Value));

        // Inglés real: la mayoría de textos difieren del español.
        var different = es.Count(kv => !string.Equals(kv.Value, en[kv.Key], StringComparison.Ordinal));
        Assert.True(different > es.Count * 0.8, $"Solo {different} de {es.Count} textos difieren entre es-ES y en-US.");
        Assert.Equal("Locales", es["Nav_Sites.Content"]);
        Assert.Equal("Sites", en["Nav_Sites.Content"]);
        Assert.Equal("Settings", en["Nav_Settings.Content"]);
        Assert.Contains("Ctrl+K", en["Shell_Search.PlaceholderText"], StringComparison.Ordinal);
    }

    [Fact]
    public void XUid_EveryUidInXaml_HasValidPropertyResources()
    {
        var resources = ReadResw("es-ES");
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "Text", "Content", "Header", "PlaceholderText", "Title", "Message",
            "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip",
            "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
            "[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText",
        };

        // Toda clave con forma «Uid.Propiedad» usa una propiedad válida para x:Uid en WinUI 3.
        foreach (var key in resources.Keys.Where(k => k.Contains('.', StringComparison.Ordinal)))
        {
            var property = key[(key.IndexOf('.', StringComparison.Ordinal) + 1)..];
            Assert.True(allowed.Contains(property), $"Propiedad x:Uid no soportada en «{key}».");
        }

        var appDir = Path.Combine(RepoRoot(), "src", "RackPulse.App");
        var uidRegex = new Regex("x:Uid=\"([^\"]+)\"", RegexOptions.CultureInvariant);
        var uids = Directory.EnumerateFiles(appDir, "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => uidRegex.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Distinct()
            .ToList();

        Assert.True(uids.Count >= 150, $"Se esperaban x:Uid en las vistas principales (hay {uids.Count}).");
        foreach (var uid in uids)
        {
            Assert.True(resources.Keys.Any(k => k.StartsWith(uid + ".", StringComparison.Ordinal)), $"x:Uid «{uid}» sin recursos en el .resw.");
        }

        foreach (var required in new[] { "Nav_Sites", "Nav_Racks", "Shell_Search", "Settings_LanguageCombo", "Users_UsersAndPermissions", "RackDetail_AddDevice" })
        {
            Assert.Contains(required, uids);
        }
    }

    // ------------------------------------------------------------------ textos de informes

    [Fact]
    public void ReportTextProvider_ReturnsDistinctValidTextsPerLanguage_WithFallbacks()
    {
        IReportTextProvider provider = ReportTextProvider.Default;
        Assert.NotEmpty(ReportTextProvider.Keys);
        foreach (var key in ReportTextProvider.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(provider.Get(key, "es-ES")), key);
            Assert.False(string.IsNullOrWhiteSpace(provider.Get(key, "en-US")), key);
        }

        Assert.Equal("Informe de infraestructura", provider.Get("Pdf_ReportTitle", "es-ES"));
        Assert.Equal("Infrastructure report", provider.Get("Pdf_ReportTitle", "en-US"));
        Assert.Equal("Nombre", provider.Get("Csv_Name", null));
        Assert.Equal("Name", provider.Get("Csv_Name", "en"));
        Assert.Equal("Fecha de compra", provider.Get("Csv_PurchaseDate", "xx-YY"));
        Assert.Equal("Clave_Inexistente", provider.Get("Clave_Inexistente", "en-US"));

        var different = ReportTextProvider.Keys.Count(k => provider.Get(k, "es-ES") != provider.Get(k, "en-US"));
        Assert.True(different > ReportTextProvider.Keys.Count * 0.8);
    }

    [Fact]
    public void CommandPaletteStrings_FollowTheActiveLanguage()
    {
        var previous = CommandPaletteStrings.Language;
        try
        {
            CommandPaletteStrings.Language = "en-US";
            Assert.Equal("Actions", CommandPaletteStrings.ActionsHeader);
            Assert.Equal("Navigation", CommandPaletteStrings.SectionLabel(Contracts.CommandPalette.CommandPaletteSection.Navigation));
            CommandPaletteStrings.Language = "es-ES";
            Assert.Equal("Acciones", CommandPaletteStrings.ActionsHeader);
            Assert.Equal("Ir a {0}", CommandPaletteStrings.GoToFormat);
        }
        finally
        {
            CommandPaletteStrings.Language = previous;
        }
    }

    // ------------------------------------------------------------------ PDF

    [Theory]
    [InlineData("es-ES")]
    [InlineData("en-US")]
    public async Task PdfReport_GeneratesValidPdf_InEachLanguage(string culture)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var site = await fx.SiteAsync(HqSiteName);
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests", $"i18n-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, $"informe-{culture}.pdf");
            var result = await fx.Get<IPdfReportService>().GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Site, site.Value, path, Culture: culture));
            Assert.True(result.Success, result.ErrorMessage);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.True(bytes.Length > 0);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
            Assert.True(result.PageCount > 1);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* temporal */ }
        }
    }

    // ------------------------------------------------------------------ CSV

    [Fact]
    public async Task CsvExport_HeadersFollowCulture_DefaultSpanish_AndActiveProfileLanguage()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var csv = fx.Get<ICsvExportService>();
        var session = fx.Get<ICurrentUserService>();
        var me = await session.EnsureDefaultSessionAsync(); // el CSV exige sesión; el admin no tiene idioma guardado

        var defaultHeader = HeaderOf((await csv.ExportAsync(CsvExportEntityKind.Racks)).Content);
        var es = HeaderOf((await csv.ExportAsync(CsvExportEntityKind.Racks, new CsvExportOptions(Culture: "es-ES"))).Content);
        var en = HeaderOf((await csv.ExportAsync(CsvExportEntityKind.Racks, new CsvExportOptions(Culture: "en-US"))).Content);

        Assert.Equal(es, defaultHeader);
        Assert.StartsWith("Nombre;Local;Planta;Sala;Ubicación", es, StringComparison.Ordinal);
        Assert.StartsWith("Name;Site;Floor;Room;Location", en, StringComparison.Ordinal);
        Assert.NotEqual(es, en);

        var usersEn = Encoding.UTF8.GetString((await csv.ExportAsync(CsvExportEntityKind.Users, new CsvExportOptions(Culture: "en-US"))).Content);
        Assert.Contains("Last access (UTC)", usersEn, StringComparison.Ordinal);
        Assert.Contains("Administrator", usersEn, StringComparison.Ordinal);

        // Sin cultura explícita: idioma del perfil de la sesión activa.
        Assert.NotNull(me);
        Assert.True((await fx.Get<IUserLanguagePreferenceService>().SetPreferredLanguageAsync(me!.Id, "en-US")).Succeeded);
        Assert.Equal(en, HeaderOf((await csv.ExportAsync(CsvExportEntityKind.Racks)).Content));
    }

    [Fact]
    public async Task ResourceExport_HeadersFollowCulture_DefaultSpanish_AndActiveProfileLanguage()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var exports = fx.Get<IResourceExportService>();
        var filter = new ResourceFilterDto(ResourceTab.Devices);

        var byDefault = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv));
        var es = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv, Culture: "es-ES"));
        var en = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv, Culture: "en-US"));
        Assert.True(byDefault.Success && es.Success && en.Success, byDefault.ErrorMessage ?? es.ErrorMessage ?? en.ErrorMessage);

        Assert.Equal(HeaderOf(es.Content!), HeaderOf(byDefault.Content!));
        Assert.Contains("Fabricante", HeaderOf(es.Content!), StringComparison.Ordinal);
        Assert.Contains("Manufacturer", HeaderOf(en.Content!), StringComparison.Ordinal);
        Assert.NotEqual(HeaderOf(es.Content!), HeaderOf(en.Content!));

        var session = fx.Get<ICurrentUserService>();
        var me = await session.EnsureDefaultSessionAsync();
        Assert.True((await fx.Get<IUserLanguagePreferenceService>().SetPreferredLanguageAsync(me!.Id, "en-US")).Succeeded);
        var fromProfile = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv));
        Assert.True(fromProfile.Success, fromProfile.ErrorMessage);
        Assert.Equal(HeaderOf(en.Content!), HeaderOf(fromProfile.Content!));
    }

    // ------------------------------------------------------------------ utilidades

    private static string HeaderOf(byte[] content)
    {
        var text = Encoding.UTF8.GetString(content).TrimStart('﻿');
        var end = text.IndexOfAny(['\r', '\n']);
        return end < 0 ? text : text[..end];
    }

    private static Dictionary<string, string> ReadResw(string language)
    {
        var path = Path.Combine(RepoRoot(), "src", "RackPulse.App", "Strings", language, "Resources.resw");
        Assert.True(File.Exists(path), $"No existe {path}.");
        var doc = XDocument.Load(path);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            var name = (string)data.Attribute("name")!;
            Assert.False(map.ContainsKey(name), $"Clave duplicada «{name}» en {language}.");
            map[name] = (string?)data.Element("value") ?? string.Empty;
        }

        return map;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RackPulse.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("No se encontró RackPulse.sln.");
    }
}
