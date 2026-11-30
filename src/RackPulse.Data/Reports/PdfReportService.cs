using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;
using RackPulse.Core.Traceability;
using RackPulse.Data.Localization;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Reports;

/// <summary>
/// Generador real de informes PDF (P1 · ORC-209) con QuestPDF (licencia Community) y QRCoder sobre los datos SQLite.
/// Soporta los alcances <see cref="PdfReportScopeKind.Site"/>, <see cref="PdfReportScopeKind.Floor"/>,
/// <see cref="PdfReportScopeKind.Room"/> y <see cref="PdfReportScopeKind.Rack"/>.
/// </summary>
/// <remarks>
/// Toda la lectura y el render corren en el pool de hilos (nunca en el hilo de UI). Los errores de negocio (recurso
/// inexistente, ruta inválida, E/S) se devuelven en <see cref="PdfReportResult.ErrorMessage"/>; solo la cancelación se
/// propaga como <see cref="OperationCanceledException"/>.
/// </remarks>
public sealed partial class PdfReportService : IPdfReportService
{
    private readonly IDbContextFactory<RackPulseDbContext> _dbFactory;
    private readonly ITraceabilityGraphService? _traceability;
    private readonly ICurrentUserService? _currentUser;
    private readonly IActiveOrganizationContext? _activeOrg;
    private readonly IUserLanguagePreferenceService? _languages;
    private readonly QrCodePngHelper _qr = new();

    static PdfReportService()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

        // Los datos los escribe el usuario: un glifo sin fuente (emoji, símbolos raros) no debe abortar el informe.
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
    }

    /// <summary>Crea el servicio.</summary>
    /// <param name="dbFactory">Fábrica de contextos SQLite.</param>
    /// <param name="traceability">Motor de trazabilidad (opcional: sin él las trazas se deducen de las conexiones).</param>
    /// <param name="currentUser">Sesión actual (opcional: autor por defecto del informe).</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    /// <param name="languages">Idioma por perfil (P3 · ORC-222) para peticiones sin <see cref="PdfReportRequest.Culture"/>; nulo = idioma de la sesión o «es-ES».</param>
    public PdfReportService(
        IDbContextFactory<RackPulseDbContext> dbFactory,
        ITraceabilityGraphService? traceability = null,
        ICurrentUserService? currentUser = null,
        IActiveOrganizationContext? activeOrg = null,
        IUserLanguagePreferenceService? languages = null)
    {
        _activeOrg = activeOrg;
        _languages = languages;
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _traceability = traceability;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<PdfReportResult> GenerateReportAsync(PdfReportRequest request, CancellationToken ct = default)
    {
        if (request is null) return PdfReportResult.Fail("La petición de informe es obligatoria.");
        if (request.ResourceId == Guid.Empty) return PdfReportResult.Fail("No se ha indicado el recurso del informe.");
        if (!Enum.IsDefined(request.ScopeKind)) return PdfReportResult.Fail($"Alcance de informe no soportado: {request.ScopeKind}.");

        string outputPath;
        try
        {
            if (string.IsNullOrWhiteSpace(request.OutputFilePath)) return PdfReportResult.Fail("No se ha indicado la ruta del archivo PDF.");
            outputPath = Path.GetFullPath(request.OutputFilePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return PdfReportResult.Fail($"La ruta del archivo PDF no es válida: {ex.Message}");
        }

        var generatedBy = !string.IsNullOrWhiteSpace(request.GeneratedBy)
            ? request.GeneratedBy!.Trim()
            : _currentUser?.CurrentUser?.Name is { Length: > 0 } name ? name : Environment.UserName;
        var now = DateTimeOffset.UtcNow;

        try
        {
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            // P3 · ORC-222: idioma explícito → idioma del perfil activo → «es-ES». ORC-236: se resuelve antes de cargar para
            // que el cargador etiquete los tipos de equipo final en el idioma del informe.
            var language = await ReportLanguage.ResolveAsync(request.Culture, _currentUser, _languages, ct).ConfigureAwait(false);
            var loader = new PdfReportDataLoader(_traceability, scope);
            var localized = request with { Culture = language };
            var load = await _dbFactory
                .ReadAsync((db, token) => loader.LoadAsync(db, localized, generatedBy, now, token), ct)
                .ConfigureAwait(false);
            if (load.Model is not { } model) return PdfReportResult.Fail(load.Error ?? "No se pudo recopilar la información del informe.");
            return await Task.Run(() => Render(model, outputPath, language, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return PdfReportResult.Fail($"Sin permiso para escribir el PDF en «{outputPath}»: {ex.Message}");
        }
        catch (IOException ex)
        {
            return PdfReportResult.Fail($"No se pudo escribir el PDF (¿está abierto en otro programa?): {ex.Message}");
        }
        catch (Exception ex)
        {
            return PdfReportResult.Fail($"Error al generar el informe PDF: {ex.Message}");
        }
    }

    private PdfReportResult Render(PdfReportModel model, string outputPath, string language, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[] bytes;
        using (PdfReportTheme.UseLanguage(language))
        {
            var document = new PdfReportDocumentComposer(model, _qr).Build();
            bytes = document.GeneratePdf();
        }

        ct.ThrowIfCancellationRequested();

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllBytes(outputPath, bytes);

        var info = new FileInfo(outputPath);
        return new PdfReportResult(true, outputPath, CountPages(bytes), info.Exists ? info.Length : bytes.LongLength);
    }

    /// <summary>
    /// Número real de páginas del PDF generado: cuenta los objetos <c>/Type /Page</c> (los diccionarios de objeto de
    /// Skia/QuestPDF no van comprimidos; los flujos de contenido sí, así que no hay falsos positivos).
    /// </summary>
    /// <param name="pdf">Bytes del PDF.</param>
    /// <returns>Páginas.</returns>
    internal static int CountPages(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var pages = PageObjectRegex().Count(text);
        if (pages > 0) return pages;

        // Alternativa: el mayor /Count (el del árbol de páginas raíz).
        var max = 0;
        foreach (Match m in PageCountRegex().Matches(text))
        {
            if (int.TryParse(m.Groups[1].Value, out var n) && n > max) max = n;
        }

        return max;
    }

    [GeneratedRegex(@"/Type\s*/Page(?![a-zA-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex PageObjectRegex();

    [GeneratedRegex(@"/Count\s+(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PageCountRegex();
}
