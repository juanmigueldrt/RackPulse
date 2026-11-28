namespace RackPulse.Data.Entities;

/// <summary>Tipo de conexión física persistida.</summary>
public enum ConnectionKind
{
    /// <summary>Latiguillo entre dos puertos del rack (equipo-panel o uplink equipo-equipo).</summary>
    PatchCable,

    /// <summary>Cableado estructurado fijo entre la regleta trasera de un panel y una roseta.</summary>
    StructuredCabling,

    /// <summary>Conexión de usuario entre una roseta y un equipo final.</summary>
    UserDrop
}

/// <summary>Estado de una conexión física.</summary>
public enum ConnectionStatus
{
    /// <summary>Instalada y en uso.</summary>
    Active,

    /// <summary>Planificada, todavía no instalada.</summary>
    Planned,

    /// <summary>Instalada con avería o pendiente de revisión.</summary>
    Faulty
}
