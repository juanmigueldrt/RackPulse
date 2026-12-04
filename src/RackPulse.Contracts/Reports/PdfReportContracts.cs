namespace RackPulse.Contracts.Reports;

// Exportación PDF (P1 · ORC-209). Implementación prevista en RackPulse.Data con QuestPDF (licencia Community) + QRCoder,
// paquetes ya referenciados en RackPulse.Data.csproj.

/// <summary>Alcance de un informe PDF.</summary>
public enum PdfReportScopeKind
{
    /// <summary>Un local con todas sus plantas.</summary>
    Site,

    /// <summary>Una planta.</summary>
    Floor,

    /// <summary>Una habitación.</summary>
    Room,

    /// <summary>Un rack.</summary>
    Rack
}

/// <summary>Petición de informe PDF.</summary>
/// <param name="ScopeKind">Alcance.</param>
/// <param name="ResourceId">Identificador del local, planta, habitación o rack.</param>
/// <param name="OutputFilePath">Ruta del PDF a escribir (se sobrescribe).</param>
/// <param name="IncludeFrontBackViews">Incluir alzados frontal y trasero de los racks.</param>
/// <param name="IncludePhysicalTraces">Incluir las trazas físicas puerto → panel → roseta → equipo final.</param>
/// <param name="IncludeVlanWlanSummary">Incluir el resumen de VLAN/WLAN.</param>
/// <param name="IncludeQrCodes">Incluir códigos QR de racks/equipos.</param>
/// <param name="GeneratedBy">Nombre de quien genera el informe, o nulo para el usuario actual.</param>
/// <param name="Culture">Idioma de textos y formatos (P3 · ORC-222, «es-ES»/«en-US»), o nulo para el del perfil activo / «es-ES».</param>
/// <param name="IncludeFurniture">Incluir la tabla de mobiliario por planta cuando hay muebles (ORC-268; false = respeta la capa oculta del editor).</param>
public sealed record PdfReportRequest(
    PdfReportScopeKind ScopeKind,
    Guid ResourceId,
    string OutputFilePath,
    bool IncludeFrontBackViews = true,
    bool IncludePhysicalTraces = true,
    bool IncludeVlanWlanSummary = true,
    bool IncludeQrCodes = true,
    string? GeneratedBy = null,
    string? Culture = null,
    bool IncludeFurniture = true);

/// <summary>Resultado de la generación de un informe PDF.</summary>
/// <param name="Success">Indica si se generó.</param>
/// <param name="OutputFilePath">Ruta del PDF generado, o nulo.</param>
/// <param name="PageCount">Número de páginas.</param>
/// <param name="FileSizeBytes">Tamaño del archivo en bytes.</param>
/// <param name="ErrorMessage">Mensaje de error legible, o nulo.</param>
public sealed record PdfReportResult(
    bool Success,
    string? OutputFilePath,
    int PageCount,
    long FileSizeBytes,
    string? ErrorMessage = null)
{
    /// <summary>Resultado fallido.</summary>
    /// <param name="message">Mensaje.</param>
    /// <returns>El resultado.</returns>
    public static PdfReportResult Fail(string message) => new(false, null, 0, 0, message);
}

/// <summary>Generador de informes PDF de la infraestructura.</summary>
public interface IPdfReportService
{
    /// <summary>Genera el informe. No lanza por errores de negocio: los devuelve en <see cref="PdfReportResult.ErrorMessage"/>.</summary>
    /// <param name="request">Petición.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<PdfReportResult> GenerateReportAsync(PdfReportRequest request, CancellationToken ct = default);
}
