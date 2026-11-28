using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Importación y exportación en JSON del estado en memoria (sin base de datos).</summary>
public interface IDataExchangeService
{
    /// <summary>Escribe el estado en memoria como JSON.</summary>
    /// <param name="destination">Flujo de destino.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resumen de lo exportado.</returns>
    Task<ExportSummaryDto> ExportAsync(Stream destination, CancellationToken ct = default);

    /// <summary>Sustituye el estado en memoria por el JSON leído.</summary>
    /// <param name="source">Flujo de origen.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resumen de lo importado.</returns>
    Task<ExportSummaryDto> ImportAsync(Stream source, CancellationToken ct = default);
}
