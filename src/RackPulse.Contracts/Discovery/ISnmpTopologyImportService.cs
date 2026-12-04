using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Discovery;

/// <summary>Identificador de un perfil SNMP.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct SnmpProfileId(Guid Value);

/// <summary>Versión SNMP soportada por los perfiles (SNMPv3 queda fuera de alcance).</summary>
public enum SnmpProfileVersion
{
    /// <summary>SNMPv1.</summary>
    V1 = 1,

    /// <summary>SNMPv2c.</summary>
    V2c = 2,
}

/// <summary>Perfil SNMP en lectura: nunca contiene la community, solo si existe.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Version">Versión.</param>
/// <param name="Port">Puerto UDP.</param>
/// <param name="TimeoutMs">Espera por intento en milisegundos.</param>
/// <param name="Retries">Reintentos.</param>
/// <param name="HasCommunity">Tiene una community guardada.</param>
/// <param name="DeviceCount">Equipos que lo usan.</param>
public sealed record SnmpProfileDto(
    SnmpProfileId Id,
    string Name,
    SnmpProfileVersion Version,
    int Port,
    int TimeoutMs,
    int Retries,
    bool HasCommunity,
    int DeviceCount = 0);

/// <summary>Datos para guardar un perfil SNMP. <see cref="Community"/> es opcional al editar (nulo = conservar la actual).</summary>
/// <param name="Id">Perfil a editar, o nulo para crear.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Version">Versión.</param>
/// <param name="Port">Puerto UDP.</param>
/// <param name="TimeoutMs">Espera por intento.</param>
/// <param name="Retries">Reintentos.</param>
/// <param name="Community">Community nueva (obligatoria al crear); nunca se muestra ni se registra.</param>
public sealed record SnmpProfileDraft(
    SnmpProfileId? Id,
    string Name,
    SnmpProfileVersion Version = SnmpProfileVersion.V2c,
    int Port = 161,
    int TimeoutMs = 2000,
    int Retries = 2,
    string? Community = null)
{
    /// <summary>Representación sin la community.</summary>
    /// <returns>Texto con <c>[REDACTED]</c>.</returns>
    public override string ToString() => $"SnmpProfileDraft {{ Name = {Name}, Version = {Version}, Port = {Port}, Community = [REDACTED] }}";
}

/// <summary>
/// Importación de topología SNMP + LLDP en segundo plano (ORC-258). Solo lectura sobre los equipos; todo contraste entra como
/// propuesta revisable y nada se escribe sobre lo documentado hasta que el usuario acepta. Los eventos se lanzan fuera del
/// hilo de interfaz. SNMPv3 queda fuera de alcance (solo v1/v2c).
/// </summary>
public interface ISnmpTopologyImportService
{
    /// <summary>Hay una importación en curso.</summary>
    bool IsRunning { get; }

    /// <summary>Progreso (equipos consultados), limitado en frecuencia.</summary>
    event EventHandler<DiscoveryProgress>? ProgressChanged;

    /// <summary>Una importación terminó (completada, cancelada o con error).</summary>
    event EventHandler<DiscoveryScanRunDto>? RunCompleted;

    /// <summary>Cambió el conjunto de propuestas.</summary>
    event EventHandler? ProposalsChanged;

    /// <summary>Encola la importación y vuelve al instante.</summary>
    /// <param name="deviceId">Equipo concreto, o nulo para todos los equipos de la organización con IP de gestión y perfil.</param>
    /// <param name="ct">Cancelación del encolado.</param>
    /// <returns>La ejecución, o el fallo (permiso, sin equipos configurados, ya hay una en curso).</returns>
    Task<CommandResult<DiscoveryScanRunDto>> StartImportAsync(DeviceId? deviceId = null, CancellationToken ct = default);

    /// <summary>Cancela la ejecución indicada si sigue en curso.</summary>
    /// <param name="id">Ejecución.</param>
    /// <returns>Tarea completada.</returns>
    Task CancelAsync(DiscoveryScanRunId id);

    /// <summary>Perfiles SNMP (sin community).</summary>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Perfiles de la organización activa.</returns>
    Task<IReadOnlyList<SnmpProfileDto>> GetProfilesAsync(CancellationToken ct = default);

    /// <summary>Crea o edita un perfil.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Perfil guardado.</returns>
    Task<CommandResult<SnmpProfileDto>> SaveProfileAsync(SnmpProfileDraft draft, CancellationToken ct = default);

    /// <summary>Borra un perfil (los equipos que lo usan quedan sin perfil).</summary>
    /// <param name="id">Perfil.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteProfileAsync(SnmpProfileId id, CancellationToken ct = default);

    /// <summary>Equipos de la organización con IP de gestión y perfil SNMP.</summary>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Número.</returns>
    Task<int> CountConfiguredDevicesAsync(CancellationToken ct = default);

    /// <summary>Acepta una propuesta SNMP aplicable (<c>NewLink</c> crea el cable; <c>VlanMismatch</c> actualiza la VLAN del puerto).</summary>
    /// <param name="id">Propuesta.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> AcceptAsync(DiscoveryProposalId id, CancellationToken ct = default);
}
