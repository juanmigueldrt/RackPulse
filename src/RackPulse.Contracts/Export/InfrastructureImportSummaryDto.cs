using RackPulse.Contracts.Validation;

namespace RackPulse.Contracts.Export;

/// <summary>Fila de la tabla de cambios de una importación (una por tipo de entidad).</summary>
/// <param name="Entity">Nombre legible en español («Racks», «Puertos»…).</param>
/// <param name="ToCreate">Filas nuevas.</param>
/// <param name="ToOverwrite">Filas existentes (mismo ID) que se sobrescriben.</param>
/// <param name="ToDelete">Filas que desaparecen (solo en <see cref="InfrastructureImportMode.ReplaceAll"/>).</param>
public sealed record InfrastructureEntityChangeDto(string Entity, int ToCreate, int ToOverwrite, int ToDelete);

/// <summary>
/// Resumen previo de una importación JSON: qué se crea, qué se sobrescribe, qué se borra, errores de formato y resultado
/// de la validación topológica calculada sobre el estado proyectado, antes de tocar SQLite.
/// </summary>
public sealed record InfrastructureImportSummaryDto
{
    /// <summary>Formato de origen detectado (<c>rackpulse.infrastructure</c> o el backup heredado <c>rackpulse-sqlite</c>).</summary>
    public string SourceFormat { get; init; } = InfrastructureExportPackage.FormatName;

    /// <summary>Versión de esquema leída del archivo (0 si no se pudo leer).</summary>
    public int SchemaVersion { get; init; }

    /// <summary>Alcance del paquete.</summary>
    public InfrastructureExportScope Scope { get; init; }

    /// <summary>Modo de importación evaluado.</summary>
    public InfrastructureImportMode Mode { get; init; }

    /// <summary>Instante de exportación del paquete, si se pudo leer.</summary>
    public DateTimeOffset? ExportedAtUtc { get; init; }

    /// <summary>Rack de origen (paquetes <see cref="InfrastructureExportScope.SingleRack"/>).</summary>
    public Guid? SourceRackId { get; init; }

    /// <summary>Nombre del rack de origen, si viene en el paquete.</summary>
    public string? SourceRackName { get; init; }

    /// <summary>Se puede aplicar: sin errores de formato ni errores topológicos bloqueantes.</summary>
    public bool CanImport => Validation.IsValid && FormatErrors.Count == 0;

    /// <summary>Racks nuevos.</summary>
    public int RacksToCreate { get; init; }
    /// <summary>Racks sobrescritos.</summary>
    public int RacksToOverwrite { get; init; }
    /// <summary>Equipos nuevos.</summary>
    public int DevicesToCreate { get; init; }
    /// <summary>Equipos sobrescritos.</summary>
    public int DevicesToOverwrite { get; init; }
    /// <summary>Puertos nuevos.</summary>
    public int PortsToCreate { get; init; }
    /// <summary>Puertos sobrescritos.</summary>
    public int PortsToOverwrite { get; init; }
    /// <summary>Rosetas nuevas.</summary>
    public int OutletsToCreate { get; init; }
    /// <summary>Rosetas sobrescritas.</summary>
    public int OutletsToOverwrite { get; init; }
    /// <summary>Equipos finales nuevos.</summary>
    public int EndpointsToCreate { get; init; }
    /// <summary>Equipos finales sobrescritos.</summary>
    public int EndpointsToOverwrite { get; init; }
    /// <summary>Conexiones nuevas.</summary>
    public int ConnectionsToCreate { get; init; }
    /// <summary>Conexiones sobrescritas.</summary>
    public int ConnectionsToOverwrite { get; init; }

    /// <summary>Total de filas que se borrarán (solo en <see cref="InfrastructureImportMode.ReplaceAll"/>).</summary>
    public int TotalToDelete => Changes.Sum(c => c.ToDelete);

    /// <summary>Tabla completa de cambios por tipo de entidad (incluye locales, plantas, plantillas, redes, cables de plano…).</summary>
    public IReadOnlyList<InfrastructureEntityChangeDto> Changes { get; init; } = Array.Empty<InfrastructureEntityChangeDto>();

    /// <summary>Errores de formato: JSON malformado, versión no soportada, IDs duplicados, referencias rotas, conflictos de unicidad.</summary>
    public IReadOnlyList<string> FormatErrors { get; init; } = Array.Empty<string>();

    /// <summary>Validación topológica del estado resultante (errores bloqueantes y avisos PoE/IP/MAC).</summary>
    public TopologyValidationResult Validation { get; init; } = TopologyValidationResult.Valid;
}

/// <summary>Resultado de aplicar una importación.</summary>
/// <param name="Succeeded">Se confirmó la transacción.</param>
/// <param name="Summary">Resumen evaluado dentro de la misma transacción.</param>
/// <param name="ErrorMessage">Motivo del rechazo o del fallo, o nulo.</param>
public sealed record InfrastructureImportApplyResult(bool Succeeded, InfrastructureImportSummaryDto Summary, string? ErrorMessage);
