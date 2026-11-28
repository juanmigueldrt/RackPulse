using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Registro de actividad (auditoría).</summary>
public interface IActivityLogService
{
    /// <summary>Consulta el registro, del más reciente al más antiguo.</summary>
    /// <param name="filter">Filtro.</param>
    /// <param name="page">Página (desde 1).</param>
    /// <param name="pageSize">Tamaño de página.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La página de resultados.</returns>
    Task<PagedResult<ActivityEntryDto>> QueryAsync(ActivityFilterDto filter, int page = 1, int pageSize = 50, CancellationToken ct = default);

    /// <summary>Añade una entrada al registro.</summary>
    /// <param name="severity">Gravedad.</param>
    /// <param name="category">Categoría.</param>
    /// <param name="userName">Usuario.</param>
    /// <param name="message">Detalle.</param>
    /// <param name="target">Recurso afectado, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La entrada creada.</returns>
    Task<ActivityEntryDto> AppendAsync(ActivitySeverity severity, ActivityCategory category, string userName, string message, string? target = null, CancellationToken ct = default);
}
