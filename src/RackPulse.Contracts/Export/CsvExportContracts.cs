namespace RackPulse.Contracts.Export;

// P2 · ORC-213 — Exportación CSV de listados. Contrato puro: la implementación SQLite (P2-A) arma las filas con las
// consultas existentes (IResourceQueryService, INetworkService, IUserDirectoryService, IActivityLogService) y delega el
// formato en RackPulse.Core.Export.CsvDocumentBuilder (RFC 4180, BOM UTF-8, protección contra inyección de fórmulas).

/// <summary>Listado exportable a CSV.</summary>
public enum CsvExportEntityKind
{
    /// <summary>Recursos (equipos de la pestaña Recursos).</summary>
    Resources,

    /// <summary>Racks.</summary>
    Racks,

    /// <summary>Redes LAN / VLAN.</summary>
    Vlans,

    /// <summary>Redes inalámbricas.</summary>
    Wlans,

    /// <summary>Usuarios.</summary>
    Users,

    /// <summary>Registro de actividad.</summary>
    ActivityLog,

    /// <summary>Equipos finales (endpoints).</summary>
    Endpoints,

    /// <summary>Rosetas.</summary>
    Outlets,

    /// <summary>Proyectos.</summary>
    Projects,

    /// <summary>Plantillas de la librería de dispositivos.</summary>
    Templates,

    /// <summary>Organizaciones.</summary>
    Organizations,

    /// <summary>Locales (sitios).</summary>
    Sites
}

/// <summary>Opciones de una exportación CSV.</summary>
/// <param name="MaxRows">Máximo de filas de datos (sin cabecera); el resto se descarta y el resultado queda <c>Truncated</c>.</param>
/// <param name="IncludeUtf8Bom">Anteponer BOM UTF-8 (Excel en Windows reconoce así los acentos).</param>
/// <param name="Delimiter">Separador de campos (<c>;</c> es el que espera Excel con configuración regional es-ES).</param>
/// <param name="Culture">Idioma de textos y formatos (P3 · ORC-222, «es-ES»/«en-US»), o nulo para el del perfil activo / «es-ES».</param>
/// <param name="EntityIds">Si no es nulo, solo se exportan las filas cuya clave primaria (<c>Guid</c>) esté en este conjunto (ORC-270).</param>
public sealed record CsvExportOptions(int MaxRows = CsvExportOptions.DefaultMaxRows, bool IncludeUtf8Bom = true, char Delimiter = ';', string? Culture = null, IReadOnlySet<Guid>? EntityIds = null)
{
    /// <summary>Límite por defecto de filas exportadas.</summary>
    public const int DefaultMaxRows = 10_000;

    /// <summary>Opciones por defecto (10 000 filas, BOM, <c>;</c>).</summary>
    public static CsvExportOptions Default { get; } = new();
}

/// <summary>Resultado de una exportación CSV, listo para guardar en disco.</summary>
/// <param name="Content">Bytes del archivo (UTF-8, con BOM si se pidió).</param>
/// <param name="SuggestedFileName">Nombre de archivo sugerido (<c>rackpulse-racks-20261130-1015.csv</c>).</param>
/// <param name="RowCount">Filas de datos escritas (sin cabecera).</param>
/// <param name="Truncated">Había más filas que <see cref="CsvExportOptions.MaxRows"/>.</param>
public sealed record CsvExportResult(byte[] Content, string SuggestedFileName, int RowCount, bool Truncated);

/// <summary>
/// Exportación CSV de los listados principales (ORC-213). Solo lectura sobre los datos: no pide permisos de edición; la
/// implementación puede anotar la exportación en Actividad de forma best-effort (si falla, la exportación no se interrumpe).
/// </summary>
public interface ICsvExportService
{
    /// <summary>Exporta un listado completo a CSV.</summary>
    /// <param name="kind">Listado.</param>
    /// <param name="options">Opciones, o nulo para <see cref="CsvExportOptions.Default"/>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El archivo CSV.</returns>
    Task<CsvExportResult> ExportAsync(CsvExportEntityKind kind, CsvExportOptions? options = null, CancellationToken ct = default);
}
