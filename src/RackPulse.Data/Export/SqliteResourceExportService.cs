using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;

namespace RackPulse.Data.Export;

/// <summary>
/// Exportación filtrada de Recursos (P3 · ORC-227). Ola P3-0: stub que devuelve un fallo legible; el worker de ORC-227
/// (P3-B) lo implementa en ESTE archivo: filas de <see cref="IResourceQueryService"/> filtradas como
/// <c>ResourcesViewModel</c>, CSV con <c>CsvDocumentBuilder</c>, PDF con QuestPDF (<c>PdfReportTheme</c>), permiso
/// <c>ImportExport</c> con PermissionGate y Actividad con ActivityRecorder.
/// </summary>
public sealed class SqliteResourceExportService : IResourceExportService
{
    private readonly IResourceQueryService _resources;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="resources">Consultas de Recursos.</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    public SqliteResourceExportService(IResourceQueryService resources, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public Task<ResourceExportResult> ExportAsync(ResourceExportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(ResourceExportResult.Fail(request.Format, "Exportación filtrada de Recursos: pendiente (ORC-227)."));
    }

    // Reservado para la implementación de ORC-227.
    internal (IResourceQueryService Resources, PermissionGate Gate) Dependencies => (_resources, _gate);
}
