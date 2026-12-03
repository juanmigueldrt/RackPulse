using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Export;

/// <summary>Formato de exportación de proyectos (ORC-253).</summary>
public enum ProjectExportFormat
{
    /// <summary>CSV (UTF-8 con BOM).</summary>
    Csv,

    /// <summary>JSON con el documento completo.</summary>
    Json,

    /// <summary>Informe PDF (solo un proyecto).</summary>
    Pdf
}

/// <summary>Archivo generado por una exportación: contenido y nombre sugerido.</summary>
/// <param name="Content">Bytes del archivo.</param>
/// <param name="SuggestedFileName">Nombre de archivo sugerido.</param>
/// <param name="Format">Formato.</param>
public sealed record ProjectExportFile(byte[] Content, string SuggestedFileName, ProjectExportFormat Format);

/// <summary>Exporta proyectos de la organización activa (ORC-253).</summary>
public interface IProjectExportService
{
    /// <summary>Exporta un proyecto con sus locales y racks vinculados.</summary>
    /// <param name="projectId">Proyecto.</param>
    /// <param name="format">Formato.</param>
    /// <param name="language">Idioma de textos («es-ES»/«en-US»), o nulo.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>El archivo.</returns>
    /// <exception cref="KeyNotFoundException">El proyecto no existe en la organización activa.</exception>
    Task<ProjectExportFile> ExportProjectAsync(ProjectId projectId, ProjectExportFormat format, string? language = null, CancellationToken ct = default);

    /// <summary>Exporta el listado de proyectos de la organización activa (CSV o JSON).</summary>
    /// <param name="format">Formato (PDF no admitido).</param>
    /// <param name="language">Idioma de textos, o nulo.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>El archivo.</returns>
    Task<ProjectExportFile> ExportListAsync(ProjectExportFormat format, string? language = null, CancellationToken ct = default);
}
