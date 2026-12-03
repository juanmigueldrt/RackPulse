using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using RackPulse.Core.Export;
using RackPulse.Data.Localization;

namespace RackPulse.Data.Services;

/// <summary><see cref="IProjectExportService"/> (ORC-253): CSV, JSON y PDF de proyectos de la organización activa.</summary>
public sealed class SqliteProjectExportService : IProjectExportService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IProjectService _projects;
    private readonly ISiteQueryService _sites;
    private readonly IRackQueryService _racks;

    /// <summary>Crea el servicio.</summary>
    /// <param name="projects">Proyectos (ya filtrados por organización).</param>
    /// <param name="sites">Locales.</param>
    /// <param name="racks">Racks.</param>
    public SqliteProjectExportService(IProjectService projects, ISiteQueryService sites, IRackQueryService racks)
    {
        _projects = projects ?? throw new ArgumentNullException(nameof(projects));
        _sites = sites ?? throw new ArgumentNullException(nameof(sites));
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
    }

    private static string T(string key, string? lang) => ReportTextProvider.Default.Get(key, lang);

    /// <inheritdoc />
    public async Task<ProjectExportFile> ExportProjectAsync(ProjectId projectId, ProjectExportFormat format, string? language = null, CancellationToken ct = default)
    {
        var project = await _projects.GetProjectAsync(projectId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("No existe el proyecto en la organización activa.");
        var siteIds = project.SiteIds.ToHashSet();
        var rackIds = project.RackIds.ToHashSet();
        var sites = (await _sites.GetSitesAsync(ct).ConfigureAwait(false)).Where(s => siteIds.Contains(s.Id)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var racks = (await _racks.GetRacksAsync(ct).ConfigureAwait(false)).Where(r => rackIds.Contains(r.Id)).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var stem = "proyecto-" + project.Code;
        return format switch
        {
            ProjectExportFormat.Json => new ProjectExportFile(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                project = new { id = project.Id.Value, project.Code, project.Name, project.Customer, project.Status, created = project.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), project.Summary },
                sites = sites.Select(s => new { id = s.Id.Value, s.Name, s.Address, s.City, s.Status, s.FloorCount, s.RackCount, s.OutletCount }),
                racks = racks.Select(r => new { id = r.Id.Value, r.Name, r.Location, r.HeightU, r.DeviceCount, r.UsedPorts, r.TotalPorts }),
            }, Json)), $"rackpulse-{Safe(stem)}.json", format),
            ProjectExportFormat.Csv => ToExport(CsvDocumentBuilder.Build(stem,
                new[] { T("Project_Section", language), T("Project_Name", language), T("Project_Detail", language), T("Project_Status", language) },
                BuildCsvRows(project, sites, racks, language)), format),
            ProjectExportFormat.Pdf => new ProjectExportFile(RenderPdf(project, sites, racks, language), $"rackpulse-{Safe(stem)}.pdf", format),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <inheritdoc />
    public async Task<ProjectExportFile> ExportListAsync(ProjectExportFormat format, string? language = null, CancellationToken ct = default)
    {
        var list = await _projects.GetProjectsAsync(ct).ConfigureAwait(false);
        return format switch
        {
            ProjectExportFormat.Json => new ProjectExportFile(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                list.Select(p => new { id = p.Id.Value, p.Code, p.Name, p.Customer, p.Status, created = p.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), p.Summary, siteIds = p.SiteIds.Select(s => s.Value), rackIds = p.RackIds.Select(r => r.Value) }), Json)),
                $"rackpulse-proyectos-{DateTime.Now:yyyyMMdd-HHmm}.json", format),
            ProjectExportFormat.Csv => ToExport(CsvDocumentBuilder.Build("proyectos",
                new[] { T("Project_Code", language), T("Project_Name", language), T("Project_Customer", language), T("Project_Status", language), T("Project_Created", language), T("Project_Sites", language), T("Project_Racks", language), T("Project_Summary", language) },
                list.Select(p => (IReadOnlyList<string?>)new string?[] { p.Code, p.Name, p.Customer, p.Status, p.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), p.SiteIds.Count.ToString(CultureInfo.InvariantCulture), p.RackIds.Count.ToString(CultureInfo.InvariantCulture), p.Summary })), format),
            _ => throw new NotSupportedException("El listado solo se exporta en CSV o JSON."),
        };
    }

    private static ProjectExportFile ToExport(CsvExportResult csv, ProjectExportFormat format) => new(csv.Content, csv.SuggestedFileName, format);

    private static string Safe(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());

    private static IEnumerable<IReadOnlyList<string?>> BuildCsvRows(ProjectDto p, List<SiteDto> sites, List<RackSummaryDto> racks, string? lang)
    {
        yield return new string?[] { T("Project_Section_Project", lang), p.Name, $"{p.Code} · {p.Customer} · {p.Created:yyyy-MM-dd}", p.Status };
        foreach (var s in sites)
            yield return new string?[] { T("Project_Section_Site", lang), s.Name, $"{s.Address} {s.City}".Trim() + $" · {s.FloorCount}/{s.RackCount}/{s.OutletCount}", s.Status };
        foreach (var r in racks)
            yield return new string?[] { T("Project_Section_Rack", lang), r.Name, $"{r.Location} · {r.HeightU}U · {r.DeviceCount} · {r.UsedPorts}/{r.TotalPorts}", null };
    }

    private static byte[] RenderPdf(ProjectDto p, List<SiteDto> sites, List<RackSummaryDto> racks, string? lang)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
        var muted = Colors.Grey.Darken1;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Margin(36);
            page.DefaultTextStyle(x => x.FontSize(10));
            page.Header().Column(c =>
            {
                c.Item().Text(p.Name).FontSize(20).SemiBold();
                c.Item().Text($"{p.Code} · {p.Customer} · {p.Status} · {p.Created:yyyy-MM-dd}").FontColor(muted);
            });
            page.Content().PaddingVertical(12).Column(c =>
            {
                c.Spacing(8);
                if (!string.IsNullOrWhiteSpace(p.Summary)) c.Item().Text(p.Summary);
                c.Item().Text(T("Project_Sites", lang) + $" ({sites.Count})").FontSize(13).SemiBold();
                foreach (var s in sites)
                    c.Item().Text($"{s.Name} — {s.Address} {s.City}".TrimEnd() + $" · {s.FloorCount} / {s.RackCount} / {s.OutletCount}");
                c.Item().Text(T("Project_Racks", lang) + $" ({racks.Count})").FontSize(13).SemiBold();
                foreach (var r in racks)
                    c.Item().Text($"{r.Name} — {r.Location} · {r.HeightU}U · {r.DeviceCount} · {r.UsedPorts}/{r.TotalPorts}");
            });
            page.Footer().AlignCenter().Text(t => { t.Span("RackPulse · ").FontColor(muted); t.CurrentPageNumber(); });
        })).GeneratePdf();
    }
}
