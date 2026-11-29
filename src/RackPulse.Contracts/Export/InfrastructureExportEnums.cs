namespace RackPulse.Contracts.Export;

/// <summary>Alcance de un paquete JSON de infraestructura.</summary>
public enum InfrastructureExportScope
{
    /// <summary>Toda la infraestructura (backup completo).</summary>
    FullInfrastructure,

    /// <summary>Un único rack, autocontenido (con su planta, sus conexiones y lo que cuelga de ellas).</summary>
    SingleRack
}

/// <summary>Modo de importación de un paquete JSON de infraestructura.</summary>
public enum InfrastructureImportMode
{
    /// <summary>Crea las entidades nuevas y sobrescribe las existentes por ID; no borra nada.</summary>
    MergeAndOverwrite,

    /// <summary>Reemplaza toda la infraestructura por el contenido del paquete (solo paquetes <see cref="InfrastructureExportScope.FullInfrastructure"/>).</summary>
    ReplaceAll
}

/// <summary>Tipo de conexión física en el formato de intercambio (mismos nombres que en la base de datos).</summary>
public enum InfrastructureConnectionKind
{
    /// <summary>Latiguillo entre dos puertos del rack.</summary>
    PatchCable,

    /// <summary>Cableado estructurado: regleta trasera del panel → roseta.</summary>
    StructuredCabling,

    /// <summary>Roseta → equipo final.</summary>
    UserDrop
}

/// <summary>Estado de una conexión física en el formato de intercambio.</summary>
public enum InfrastructureConnectionStatus
{
    /// <summary>Instalada y en uso.</summary>
    Active,

    /// <summary>Planificada.</summary>
    Planned,

    /// <summary>Con avería o pendiente de revisión.</summary>
    Faulty
}
