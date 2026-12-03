using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Export;

// ORC-255 — Exportación JSON estructurada (listados o una sola entidad) e importación JSON de plantillas de biblioteca.
// Todo lo que depende de la organización se filtra por la organización activa (OrganizationScope).

/// <summary>Entidad exportable a JSON.</summary>
public enum JsonExportKind
{
    /// <summary>Plantillas de la librería de dispositivos (catálogo común).</summary>
    Templates,

    /// <summary>Racks con sus equipos montados.</summary>
    Racks,

    /// <summary>Locales con sus plantas.</summary>
    Sites,

    /// <summary>Plantas (planos) con salas, racks y rosetas colocados.</summary>
    Floors,

    /// <summary>Rosetas.</summary>
    Outlets,

    /// <summary>Equipos finales.</summary>
    Endpoints,

    /// <summary>Redes LAN / VLAN.</summary>
    Networks,

    /// <summary>Redes inalámbricas.</summary>
    Wlans,

    /// <summary>Organizaciones.</summary>
    Organizations,

    /// <summary>Usuarios (sin contraseñas ni hashes).</summary>
    Users,

    /// <summary>Proyectos.</summary>
    Projects,

    /// <summary>Registro de actividad.</summary>
    ActivityLog
}

/// <summary>Archivo JSON listo para guardar.</summary>
/// <param name="Content">Bytes UTF-8 (sin BOM).</param>
/// <param name="SuggestedFileName">Nombre sugerido.</param>
/// <param name="ItemCount">Elementos serializados.</param>
public sealed record JsonExportFile(byte[] Content, string SuggestedFileName, int ItemCount);

/// <summary>Exportación e importación JSON.</summary>
public interface IJsonExportService
{
    /// <summary>Exporta el listado completo de una entidad (filtrado por la organización activa).</summary>
    /// <param name="kind">Entidad.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El archivo JSON.</returns>
    Task<JsonExportFile> ExportListAsync(JsonExportKind kind, CancellationToken ct = default);

    /// <summary>Exporta una sola entidad. Devuelve nulo si no existe o no pertenece a la organización activa.</summary>
    /// <param name="kind">Entidad.</param>
    /// <param name="id">Identificador.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El archivo JSON, o nulo.</returns>
    Task<JsonExportFile?> ExportEntityAsync(JsonExportKind kind, Guid id, CancellationToken ct = default);

    /// <summary>
    /// Importa plantillas desde un JSON producido por <see cref="ExportListAsync"/>/<see cref="ExportEntityAsync"/> con
    /// <see cref="JsonExportKind.Templates"/>. Valida todo antes de escribir; actualiza por (fabricante, modelo). Requiere
    /// <see cref="Permission.ImportExport"/> y <see cref="Permission.EditRacks"/>.
    /// </summary>
    /// <param name="json">Bytes JSON.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Número de plantillas importadas.</returns>
    Task<CommandResult<int>> ImportTemplatesAsync(byte[] json, CancellationToken ct = default);
}
