using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;

namespace RackPulse.Contracts.Resources;

// P3 · ORC-227 — Acciones por fila y exportación filtrada (CSV/PDF) en la página Recursos.
// No cambia ICsvExportService (ORC-213 exporta el listado completo de CsvExportEntityKind.Resources); el servicio nuevo
// IResourceExportService exporta EXACTAMENTE lo que ve el usuario: pestaña activa + texto de búsqueda + filtro
// jerárquico, en el orden de la tabla. CSV con RackPulse.Core.Export.CsvDocumentBuilder (BOM, ';', anti-inyección) y PDF
// con QuestPDF (mismo tema PdfReportTheme). Exportar exige Permission.ImportExport y registra Actividad.
// Las acciones CRUD de fila reutilizan los diálogos existentes (SiteEditDialog, FloorEditDialog, RoomEditDialog,
// DeviceEditDialog, PortEditDialog) y comandos existentes (ISiteCommandService / IRackCommandService) — sin servicio nuevo.

/// <summary>Acción disponible sobre una fila de Recursos.</summary>
public enum ResourceRowAction
{
    /// <summary>Abrir el detalle (plano, rack o equipo).</summary>
    Open,

    /// <summary>Editar en su diálogo.</summary>
    Edit,

    /// <summary>Borrar (con confirmación; sala DEFAULT nunca).</summary>
    Delete,

    /// <summary>Ver en el plano de su planta.</summary>
    ShowOnPlan,

    /// <summary>Abrir el rack que lo contiene.</summary>
    OpenRack,

    /// <summary>Mover a otro padre (ORC-223, <c>IHierarchyMoveService</c>).</summary>
    Move,

    /// <summary>Copiar el enlace <c>rackpulse://</c>.</summary>
    CopyLink,

    /// <summary>Exportar el informe PDF del elemento (<see cref="IPdfReportService"/>).</summary>
    ExportPdf,

    /// <summary>Exportar el elemento a JSON (ORC-255).</summary>
    ExportJson
}

/// <summary>Reglas puras de qué acciones aplican a cada pestaña.</summary>
public static class ResourceRowActions
{
    /// <summary>Acciones aplicables a una pestaña (sin filtrar por permisos: eso lo hace la UI con <c>PermissionUiHelper</c>).</summary>
    /// <param name="tab">Pestaña.</param>
    /// <returns>Acciones en orden de menú.</returns>
    public static IReadOnlyList<ResourceRowAction> For(ResourceTab tab) => tab switch
    {
        ResourceTab.Sites => new[] { ResourceRowAction.Open, ResourceRowAction.Edit, ResourceRowAction.Move, ResourceRowAction.CopyLink, ResourceRowAction.ExportPdf, ResourceRowAction.ExportJson, ResourceRowAction.Delete },
        ResourceTab.Floors => new[] { ResourceRowAction.Open, ResourceRowAction.Edit, ResourceRowAction.Move, ResourceRowAction.CopyLink, ResourceRowAction.ExportPdf, ResourceRowAction.ExportJson, ResourceRowAction.Delete },
        ResourceTab.Rooms => new[] { ResourceRowAction.ShowOnPlan, ResourceRowAction.Edit, ResourceRowAction.Move, ResourceRowAction.CopyLink, ResourceRowAction.ExportPdf, ResourceRowAction.Delete },
        ResourceTab.Devices => new[] { ResourceRowAction.OpenRack, ResourceRowAction.Edit, ResourceRowAction.Move, ResourceRowAction.CopyLink, ResourceRowAction.Delete },
        ResourceTab.Ports => new[] { ResourceRowAction.OpenRack, ResourceRowAction.Edit, ResourceRowAction.CopyLink },
        ResourceTab.Connections => new[] { ResourceRowAction.OpenRack },
        _ => Array.Empty<ResourceRowAction>(),
    };

    /// <summary>Permiso requerido por una acción (nulo = solo ver).</summary>
    /// <param name="action">Acción.</param>
    /// <returns>Permiso, o nulo.</returns>
    public static Permission? RequiredPermission(ResourceRowAction action) => action switch
    {
        ResourceRowAction.Edit or ResourceRowAction.Delete or ResourceRowAction.Move => Permission.EditRacks,
        ResourceRowAction.ExportPdf or ResourceRowAction.ExportJson => Permission.ImportExport,
        _ => null,
    };
}

/// <summary>Formato de exportación de Recursos.</summary>
public enum ResourceExportFormat
{
    /// <summary>CSV (RFC 4180, BOM UTF-8, ';').</summary>
    Csv,

    /// <summary>PDF tabular (QuestPDF).</summary>
    Pdf
}

/// <summary>Filtro visible de Recursos.</summary>
/// <param name="Tab">Pestaña.</param>
/// <param name="SearchText">Texto de búsqueda (mismo criterio que <c>ResourcesViewModel</c>), o nulo.</param>
/// <param name="SiteId">Sitio, o nulo.</param>
/// <param name="FloorId">Planta, o nula.</param>
/// <param name="RoomId">Sala, o nula.</param>
/// <param name="OrganizationId">Organización (ORC-229), o nula para la activa.</param>
public sealed record ResourceFilterDto(
    ResourceTab Tab,
    string? SearchText = null,
    SiteId? SiteId = null,
    FloorId? FloorId = null,
    RoomId? RoomId = null,
    OrganizationId? OrganizationId = null);

/// <summary>Petición de exportación filtrada.</summary>
/// <param name="Filter">Filtro.</param>
/// <param name="Format">Formato.</param>
/// <param name="OutputFilePath">Ruta destino (PDF; para CSV se devuelven los bytes), o nulo.</param>
/// <param name="VisibleIds">
/// Ids de las filas visibles en el orden de la tabla (si la UI ya filtró en memoria), o nulo para que el servicio aplique
/// <see cref="Filter"/>.
/// </param>
/// <param name="Culture">Cultura de cabeceras/fechas (ORC-222, «es-ES»/«en-US»), o nula para la del perfil activo.</param>
/// <param name="Csv">Opciones CSV, o nulas para <see cref="CsvExportOptions.Default"/>.</param>
public sealed record ResourceExportRequest(
    ResourceFilterDto Filter,
    ResourceExportFormat Format,
    string? OutputFilePath = null,
    IReadOnlyList<Guid>? VisibleIds = null,
    string? Culture = null,
    CsvExportOptions? Csv = null);

/// <summary>Resultado de la exportación filtrada.</summary>
/// <param name="Success">Éxito.</param>
/// <param name="Format">Formato.</param>
/// <param name="Content">Bytes (CSV), o nulo (PDF escrito en disco).</param>
/// <param name="OutputFilePath">Ruta escrita (PDF), o nula.</param>
/// <param name="SuggestedFileName">Nombre sugerido («recursos-dispositivos-20261130.csv»).</param>
/// <param name="RowCount">Filas exportadas.</param>
/// <param name="Truncated">Se truncó por <see cref="CsvExportOptions.MaxRows"/>.</param>
/// <param name="ErrorMessage">Error legible, o nulo.</param>
public sealed record ResourceExportResult(
    bool Success,
    ResourceExportFormat Format,
    byte[]? Content,
    string? OutputFilePath,
    string SuggestedFileName,
    int RowCount,
    bool Truncated,
    string? ErrorMessage = null)
{
    /// <summary>Fallo.</summary>
    /// <param name="format">Formato.</param>
    /// <param name="message">Mensaje.</param>
    /// <returns>Resultado.</returns>
    public static ResourceExportResult Fail(ResourceExportFormat format, string message) => new(false, format, null, null, string.Empty, 0, false, message);
}

/// <summary>Exportación filtrada de Recursos.</summary>
public interface IResourceExportService
{
    /// <summary>Exporta la vista filtrada.</summary>
    /// <param name="request">Petición.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<ResourceExportResult> ExportAsync(ResourceExportRequest request, CancellationToken ct = default);
}
