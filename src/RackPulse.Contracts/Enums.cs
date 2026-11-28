namespace RackPulse.Contracts;

/// <summary>Tipo de equipo montado en un rack.</summary>
public enum DeviceKind
{
    /// <summary>Switch de red.</summary>
    Switch,

    /// <summary>Panel de parcheo.</summary>
    PatchPanel,

    /// <summary>Router.</summary>
    Router
}

/// <summary>Medio físico de un puerto.</summary>
public enum PortMedium
{
    /// <summary>Puerto de cobre RJ-45.</summary>
    Rj45,

    /// <summary>Puerto SFP+ de fibra o cobre.</summary>
    SfpPlus
}

/// <summary>Estado de enlace de un puerto.</summary>
public enum PortLinkState
{
    /// <summary>Puerto libre, sin cable conectado.</summary>
    Free,

    /// <summary>Enlace activo.</summary>
    Up,

    /// <summary>Cable conectado sin enlace activo.</summary>
    Down,

    /// <summary>Puerto deshabilitado.</summary>
    Disabled
}

/// <summary>Tipo de equipo final conectado a la red.</summary>
public enum EndpointKind
{
    /// <summary>Equipo de sobremesa o portátil.</summary>
    Pc,

    /// <summary>Punto de acceso Wi-Fi.</summary>
    AccessPoint,

    /// <summary>Cámara IP.</summary>
    IpCamera,

    /// <summary>Impresora.</summary>
    Printer,

    /// <summary>Otro tipo de equipo.</summary>
    Other
}

/// <summary>Tipo de salto en la traza física de un puerto.</summary>
public enum TraceHopKind
{
    /// <summary>Equipo del rack.</summary>
    RackDevice,

    /// <summary>Panel de parcheo.</summary>
    PatchPanel,

    /// <summary>Roseta de pared.</summary>
    WallOutlet,

    /// <summary>Equipo final.</summary>
    Endpoint
}

/// <summary>Grado de completitud de la traza física de un puerto.</summary>
public enum TraceCompleteness
{
    /// <summary>La cadena física está completa de extremo a extremo.</summary>
    Complete,

    /// <summary>Falta el latiguillo entre el panel y la roseta.</summary>
    MissingPatchCord,

    /// <summary>La roseta no tiene registrada su ubicación de pared.</summary>
    NoWallOutlet,

    /// <summary>No hay equipo final conectado a la roseta.</summary>
    NoEndpoint,

    /// <summary>El puerto está libre; no hay cadena física.</summary>
    Free
}
