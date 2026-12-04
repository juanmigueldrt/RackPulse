namespace RackPulse.Data.Entities;

/// <summary>Perfil SNMP v1/v2c (ORC-258). La community se guarda solo cifrada (DPAPI CurrentUser) y nunca se expone.</summary>
public class SnmpProfileEntity
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Organización propietaria.</summary>
    public Guid OrganizationId { get; set; }

    /// <summary>Nombre, único por organización.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Versión: 1 (v1) o 2 (v2c).</summary>
    public int Version { get; set; } = 2;

    /// <summary>Puerto UDP.</summary>
    public int Port { get; set; } = 161;

    /// <summary>Espera por intento en milisegundos.</summary>
    public int TimeoutMs { get; set; } = 2000;

    /// <summary>Reintentos.</summary>
    public int Retries { get; set; } = 2;

    /// <summary>Community protegida (Base64 del blob DPAPI). Nunca texto plano.</summary>
    public string CommunityProtected { get; set; } = string.Empty;

    /// <inheritdoc />
    public override string ToString() => $"SnmpProfile {Name} v{Version} community=[REDACTED]";
}
