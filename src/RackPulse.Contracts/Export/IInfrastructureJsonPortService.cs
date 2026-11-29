namespace RackPulse.Contracts.Export;

/// <summary>
/// Exportación e importación JSON versionada de la infraestructura (formato <see cref="InfrastructureExportPackage.FormatName"/>).
/// La importación siempre se valida (formato, referencias, unicidad y topología) antes de escribir; si
/// <see cref="InfrastructureImportSummaryDto.CanImport"/> es falso no se toca la base de datos.
/// </summary>
public interface IInfrastructureJsonPortService
{
    /// <summary>Exporta toda la infraestructura a JSON.</summary>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Documento JSON indentado.</returns>
    Task<string> ExportAllToJsonAsync(CancellationToken ct = default);

    /// <summary>Exporta un rack de forma autocontenida (planta, equipos, puertos, conexiones y lo que cuelga de ellas).</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Documento JSON indentado.</returns>
    /// <exception cref="KeyNotFoundException">Si el rack no existe.</exception>
    Task<string> ExportRackToJsonAsync(Guid rackId, CancellationToken ct = default);

    /// <summary>Calcula, sin escribir, el resumen y la validación de importar <paramref name="json"/>.</summary>
    /// <param name="json">Documento JSON.</param>
    /// <param name="mode">Modo de importación.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resumen.</returns>
    Task<InfrastructureImportSummaryDto> PreviewImportFromJsonAsync(string json, InfrastructureImportMode mode = InfrastructureImportMode.MergeAndOverwrite, CancellationToken ct = default);

    /// <summary>Revalida y aplica la importación en una transacción atómica.</summary>
    /// <param name="json">Documento JSON.</param>
    /// <param name="mode">Modo de importación.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<InfrastructureImportApplyResult> ApplyImportFromJsonAsync(string json, InfrastructureImportMode mode = InfrastructureImportMode.MergeAndOverwrite, CancellationToken ct = default);
}
