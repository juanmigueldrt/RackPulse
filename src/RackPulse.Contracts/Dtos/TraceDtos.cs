namespace RackPulse.Contracts.Dtos;

/// <summary>Salto de la traza física de un puerto (equipo, panel, roseta o equipo final).</summary>
/// <param name="Kind">Tipo de salto.</param>
/// <param name="Title">Título principal del salto.</param>
/// <param name="Subtitle">Subtítulo opcional del salto, o nulo.</param>
/// <param name="Details">Líneas de detalle adicionales del salto.</param>
public sealed record TraceHopDto(
    TraceHopKind Kind,
    string Title,
    string? Subtitle,
    IReadOnlyList<string> Details);

/// <summary>Traza física completa de un puerto, lista para pintarse sin deducciones.</summary>
/// <param name="PortId">Identificador del puerto trazado.</param>
/// <param name="Hops">Saltos de la cadena física, en orden.</param>
/// <param name="Completeness">Grado de completitud de la cadena.</param>
/// <param name="WarningMessage">Mensaje de aviso para la vista si la cadena está incompleta, o nulo.</param>
public sealed record PortTraceDto(
    PortId PortId,
    IReadOnlyList<TraceHopDto> Hops,
    TraceCompleteness Completeness,
    string? WarningMessage);
