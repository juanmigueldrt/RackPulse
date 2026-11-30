using RackPulse.Contracts.Export;

namespace RackPulse.Contracts.Reports;

// P2 · ORC-214 — Lista de materiales (BOM) por rack. Solo lectura.

/// <summary>Grupo de equipos idénticos de un rack (mismo fabricante, modelo y tipo).</summary>
/// <param name="Manufacturer">Fabricante (vacío si no consta).</param>
/// <param name="Model">Modelo.</param>
/// <param name="Kind">Categoría del equipo.</param>
/// <param name="Quantity">Unidades montadas.</param>
/// <param name="UnitsPerDevice">Altura de cada unidad (U).</param>
/// <param name="TotalUnits">U totales del grupo (<c>Quantity × UnitsPerDevice</c>).</param>
/// <param name="TemplateId">Plantilla de origen común a todo el grupo, o nulo.</param>
/// <param name="DeviceNames">Nombres de los equipos del grupo (orden por posición).</param>
public sealed record RackBomDeviceGroupDto(
    string Manufacturer,
    string Model,
    DeviceKind Kind,
    int Quantity,
    int UnitsPerDevice,
    int TotalUnits,
    DeviceTemplateId? TemplateId,
    IReadOnlyList<string> DeviceNames);

/// <summary>Desglose de puertos o cables por medio físico.</summary>
/// <param name="Medium">Medio (RJ-45, SFP+…).</param>
/// <param name="TotalPorts">Puertos de ese medio en el rack.</param>
/// <param name="UsedPorts">Puertos de ese medio con conexión física.</param>
/// <param name="PatchCables">Latiguillos que tocan puertos de ese medio.</param>
/// <param name="StructuredCables">Tiradas de cableado estructurado que salen de puertos de ese medio.</param>
public sealed record RackBomMediumBreakdownDto(PortMedium Medium, int TotalPorts, int UsedPorts, int PatchCables, int StructuredCables);

/// <summary>Resumen de cableado de un rack.</summary>
/// <param name="PatchCableCount">Latiguillos (puerto ↔ puerto) con al menos un extremo en el rack.</param>
/// <param name="StructuredCablingCount">Tiradas de cableado estructurado (panel → roseta) que salen del rack.</param>
/// <param name="UsedPorts">Puertos del rack con conexión física.</param>
/// <param name="TotalPorts">Puertos totales del rack.</param>
/// <param name="ByMedium">Desglose por medio físico.</param>
/// <param name="ByCategory">Cables por categoría («Cat6», «Cat6A», «SFP+», «Sin categoría»…).</param>
public sealed record RackBomConnectionSummaryDto(
    int PatchCableCount,
    int StructuredCablingCount,
    int UsedPorts,
    int TotalPorts,
    IReadOnlyList<RackBomMediumBreakdownDto> ByMedium,
    IReadOnlyDictionary<string, int> ByCategory);

/// <summary>Lista de materiales de un rack.</summary>
/// <param name="RackId">Rack.</param>
/// <param name="RackName">Nombre del rack.</param>
/// <param name="LocationPath">Ruta legible «Sitio › Planta › Sala», o la ubicación libre del rack si no está colocado.</param>
/// <param name="RackHeightU">Altura del rack (U).</param>
/// <param name="UsedUnits">U ocupadas por equipos.</param>
/// <param name="DeviceGroups">Equipos agrupados.</param>
/// <param name="Connections">Resumen de cableado.</param>
/// <param name="GeneratedAt">Momento de generación.</param>
public sealed record RackBomDto(
    RackId RackId,
    string RackName,
    string LocationPath,
    int RackHeightU,
    int UsedUnits,
    IReadOnlyList<RackBomDeviceGroupDto> DeviceGroups,
    RackBomConnectionSummaryDto Connections,
    DateTimeOffset GeneratedAt);

/// <summary>Lista de materiales por rack (ORC-214).</summary>
public interface IRackBomService
{
    /// <summary>Calcula la BOM de un rack.</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La BOM, o nulo si el rack no existe o el usuario no puede verlo.</returns>
    Task<RackBomDto?> BuildRackBomAsync(RackId rackId, CancellationToken ct = default);

    /// <summary>Exporta la BOM de un rack a CSV (mismo formato que <see cref="ICsvExportService"/>).</summary>
    /// <param name="rackId">Rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El CSV, o nulo si el rack no existe o el usuario no puede verlo.</returns>
    Task<CsvExportResult?> ExportRackBomCsvAsync(RackId rackId, CancellationToken ct = default);
}
