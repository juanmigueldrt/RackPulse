namespace RackPulse.Contracts.Dtos;

/// <summary>Entrada del registro de actividad (auditoría).</summary>
/// <param name="Id">Identificador de la entrada.</param>
/// <param name="At">Fecha y hora.</param>
/// <param name="Severity">Gravedad.</param>
/// <param name="Category">Categoría.</param>
/// <param name="UserId">Usuario que hizo el cambio, o nulo.</param>
/// <param name="UserName">Nombre del usuario.</param>
/// <param name="Message">Detalle del cambio.</param>
/// <param name="Target">Recurso afectado, o nulo.</param>
public sealed record ActivityEntryDto(
    ActivityEntryId Id,
    DateTimeOffset At,
    ActivitySeverity Severity,
    ActivityCategory Category,
    UserId? UserId,
    string UserName,
    string Message,
    string? Target);

/// <summary>Filtro de consulta del registro de actividad. Los criterios nulos no filtran.</summary>
/// <param name="From">Fecha mínima incluida.</param>
/// <param name="To">Fecha máxima incluida.</param>
/// <param name="Severities">Gravedades aceptadas.</param>
/// <param name="Categories">Categorías aceptadas.</param>
/// <param name="UserId">Usuario.</param>
/// <param name="Text">Texto a buscar en mensaje, recurso y usuario.</param>
public sealed record ActivityFilterDto(
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    IReadOnlySet<ActivitySeverity>? Severities = null,
    IReadOnlySet<ActivityCategory>? Categories = null,
    UserId? UserId = null,
    string? Text = null);

/// <summary>Página de resultados.</summary>
/// <typeparam name="T">Tipo de los elementos de la página.</typeparam>
/// <param name="Items">Elementos de la página.</param>
/// <param name="Total">Total de elementos que cumplen el filtro.</param>
/// <param name="Page">Página (desde 1).</param>
/// <param name="PageSize">Tamaño de página.</param>
public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Total,
    int Page,
    int PageSize);
