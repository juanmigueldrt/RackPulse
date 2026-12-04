using RackPulse.Contracts.Discovery;

namespace RackPulse.Data.Entities;

/// <summary>Ejecución de descubrimiento (ORC-257).</summary>
public class DiscoveryScanRunEntity
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Organización activa al lanzarla.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Origen.</summary>
    public DiscoverySource Source { get; set; }

    /// <summary>Red explorada, o nulo (la red se borró).</summary>
    public Guid? NetworkId { get; set; }

    /// <summary>CIDR o IP explorados.</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>Inicio.</summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>Fin, o nulo.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Estado.</summary>
    public DiscoveryRunStatus Status { get; set; }

    /// <summary>Hosts a sondear.</summary>
    public int HostsPlanned { get; set; }

    /// <summary>Hosts que respondieron.</summary>
    public int HostsResponded { get; set; }

    /// <summary>Error, o nulo.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Usuario que la lanzó.</summary>
    public string StartedBy { get; set; } = string.Empty;
}

/// <summary>Propuesta revisable de descubrimiento (ORC-257).</summary>
public class DiscoveryProposalEntity
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Ejecución que la creó o refrescó.</summary>
    public Guid ScanRunId { get; set; }

    /// <summary>Organización (denormalizada).</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Tipo.</summary>
    public DiscoveryProposalKind Kind { get; set; }

    /// <summary>Estado.</summary>
    public DiscoveryProposalStatus Status { get; set; }

    /// <summary>Clave de deduplicación.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Red, o nulo.</summary>
    public Guid? NetworkId { get; set; }

    /// <summary>IP observada.</summary>
    public string? Ip { get; set; }

    /// <summary>MAC observada normalizada.</summary>
    public string? Mac { get; set; }

    /// <summary>Fabricante.</summary>
    public string? Vendor { get; set; }

    /// <summary>Endpoint documentado afectado, o nulo.</summary>
    public Guid? TargetEndpointId { get; set; }

    /// <summary>Datos extra en JSON versionado.</summary>
    public string? PayloadJson { get; set; }

    /// <summary>Motivo o detalle.</summary>
    public string? Detail { get; set; }

    /// <summary>Primera vez vista.</summary>
    public DateTimeOffset FirstSeenAt { get; set; }

    /// <summary>Última vez vista.</summary>
    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Cuándo se resolvió.</summary>
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>Quién la resolvió.</summary>
    public string? ResolvedBy { get; set; }

    /// <summary>Ejecución.</summary>
    public DiscoveryScanRunEntity? ScanRun { get; set; }
}
