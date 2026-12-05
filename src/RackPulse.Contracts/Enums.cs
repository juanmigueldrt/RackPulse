namespace RackPulse.Contracts;

/// <summary>Tipo de equipo montado en un rack.</summary>
public enum DeviceKind
{
    /// <summary>Switch de red.</summary>
    Switch,

    /// <summary>Panel de parcheo.</summary>
    PatchPanel,

    /// <summary>Router.</summary>
    Router,

    /// <summary>Servidor (se pinta con el chasis genérico).</summary>
    Server,

    /// <summary>Sistema de alimentación ininterrumpida (SAI/UPS).</summary>
    Ups,

    /// <summary>Firewall perimetral.</summary>
    Firewall,

    /// <summary>Accesorio pasivo sin puertos (bandeja, organizador de cables).</summary>
    Accessory
}

/// <summary>Medio físico de un puerto.</summary>
public enum PortMedium
{
    /// <summary>Puerto de cobre RJ-45.</summary>
    Rj45,

    /// <summary>Puerto SFP+ de fibra o cobre.</summary>
    SfpPlus
}

/// <summary>
/// Estado <b>documentado</b> de un puerto (ORC-271): se deriva del cableado registrado, nunca es telemetría en vivo del
/// switch ni de la red. Los identificadores y valores persistidos se conservan; solo cambia su significado.
/// </summary>
public enum PortLinkState
{
    /// <summary>Libre: sin cable documentado.</summary>
    Free,

    /// <summary>Conectado: cadena completa hasta el equipo final y todos sus cables activos.</summary>
    Up,

    /// <summary>
    /// Incompleto: hay cable, pero la cadena documentada no llega al final (falta latiguillo, roseta o equipo final).
    /// Antes se mostraba como «Caído»; el identificador <c>Down</c> se conserva por compatibilidad con datos y JSON antiguos.
    /// </summary>
    Down,

    /// <summary>Deshabilitado manualmente (<c>enabled=false</c>).</summary>
    Disabled,

    /// <summary>Planificado: algún cable de la cadena está en estado <see cref="ConnectionStatus.Planned"/>.</summary>
    Planned,

    /// <summary>Averiado: algún cable de la cadena está marcado <see cref="ConnectionStatus.Faulty"/> (anotado por un técnico, no medido).</summary>
    Faulty
}

/// <summary>Tipo de equipo final conectado a la red.</summary>
public enum EndpointKind
{
    /// <summary>Equipo de sobremesa o portátil.</summary>
    Pc,

    /// <summary>Punto de acceso Wi-Fi.</summary>
    AccessPoint,

    /// <summary>Cámara CCTV / NVR.</summary>
    IpCamera,

    /// <summary>Impresora.</summary>
    Printer,

    /// <summary>Otro tipo de equipo.</summary>
    Other,

    // ORC-236 · Hostelería y oficinas. Se añaden AL FINAL (el valor entero se persiste: no reordenar).

    /// <summary>TPV / caja registradora.</summary>
    PosTerminal,

    /// <summary>Impresora de comandas (cocina/barra).</summary>
    KitchenPrinter,

    /// <summary>Comandero / PDA Wi-Fi.</summary>
    OrderHandheld,

    /// <summary>Datáfono / pinpad.</summary>
    PaymentTerminal,

    /// <summary>Pantalla de cocina (KDS).</summary>
    KitchenDisplay,

    /// <summary>Hilo musical / altavoz IP.</summary>
    IpSpeaker,

    /// <summary>TV / cartelería digital.</summary>
    DigitalSignage,

    /// <summary>Teléfono VoIP de sobremesa.</summary>
    VoipPhone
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

/// <summary>Cara de un rack.</summary>
public enum RackFace
{
    /// <summary>Cara frontal.</summary>
    Front,

    /// <summary>Cara trasera.</summary>
    Back
}

/// <summary>Orden del primer tramo de una L de cable.</summary>
public enum CableBendOrder
{
    /// <summary>Primero horizontal; codo en (B.X, A.Y).</summary>
    HorizontalFirst,

    /// <summary>Primero vertical; codo en (A.X, B.Y).</summary>
    VerticalFirst
}

/// <summary>Tipo de red cableada.</summary>
public enum NetworkKind
{
    /// <summary>Red LAN sin etiquetar.</summary>
    Lan,

    /// <summary>Red VLAN etiquetada (802.1Q).</summary>
    Vlan
}

/// <summary>Seguridad de una red inalámbrica.</summary>
public enum WlanSecurity
{
    /// <summary>Abierta, sin cifrado.</summary>
    Open,

    /// <summary>WPA2 con clave compartida.</summary>
    Wpa2Personal,

    /// <summary>WPA3 con clave compartida (SAE).</summary>
    Wpa3Personal,

    /// <summary>WPA2/WPA3 Enterprise (802.1X).</summary>
    Wpa2Enterprise
}

/// <summary>Banda de emisión de una red inalámbrica.</summary>
public enum WlanBand
{
    /// <summary>2,4 GHz.</summary>
    Ghz24,

    /// <summary>5 GHz.</summary>
    Ghz5,

    /// <summary>6 GHz.</summary>
    Ghz6,

    /// <summary>Varias bandas a la vez.</summary>
    Dual
}

/// <summary>Pestaña de la pantalla Recursos.</summary>
public enum ResourceTab
{
    /// <summary>Locales.</summary>
    Sites,

    /// <summary>Pisos.</summary>
    Floors,

    /// <summary>Habitaciones.</summary>
    Rooms,

    /// <summary>Dispositivos.</summary>
    Devices,

    /// <summary>Puertos.</summary>
    Ports,

    /// <summary>Conexiones.</summary>
    Connections
}

/// <summary>Gravedad de una entrada de actividad.</summary>
public enum ActivitySeverity
{
    /// <summary>Informativa.</summary>
    Info,

    /// <summary>Aviso.</summary>
    Warning,

    /// <summary>Error.</summary>
    Error
}

/// <summary>Categoría de una entrada de actividad.</summary>
public enum ActivityCategory
{
    /// <summary>Racks y equipos.</summary>
    Rack,

    /// <summary>Cableado y latiguillos.</summary>
    Cable,

    /// <summary>Redes LAN, VLAN y WLAN.</summary>
    Network,

    /// <summary>Usuarios y permisos.</summary>
    User,

    /// <summary>Configuración.</summary>
    Settings,

    /// <summary>Pagos y suscripciones.</summary>
    Billing
}

/// <summary>Rol de un usuario.</summary>
public enum UserRole
{
    /// <summary>Propietario de la organización.</summary>
    Owner,

    /// <summary>Administrador.</summary>
    Admin,

    /// <summary>Técnico.</summary>
    Technician,

    /// <summary>Lector.</summary>
    Viewer
}

/// <summary>Permisos combinables de un usuario.</summary>
[Flags]
public enum Permission
{
    /// <summary>Sin permisos.</summary>
    None = 0,

    /// <summary>Ver datos.</summary>
    View = 1,

    /// <summary>Editar racks y equipos.</summary>
    EditRacks = 2,

    /// <summary>Editar cableado.</summary>
    EditCabling = 4,

    /// <summary>Editar redes.</summary>
    EditNetworks = 8,

    /// <summary>Gestionar usuarios.</summary>
    ManageUsers = 16,

    /// <summary>Gestionar pagos.</summary>
    ManageBilling = 32,

    /// <summary>Importar y exportar datos.</summary>
    ImportExport = 64
}

/// <summary>Plan de suscripción.</summary>
public enum SubscriptionPlan
{
    /// <summary>Plan Básico.</summary>
    Basic,

    /// <summary>Plan Profesional.</summary>
    Pro,

    /// <summary>Plan con asistencia 24x7.</summary>
    Support24x7
}

/// <summary>Estado de una suscripción.</summary>
public enum SubscriptionStatus
{
    /// <summary>Activa.</summary>
    Active,

    /// <summary>En periodo de prueba.</summary>
    Trial,

    /// <summary>Con pagos vencidos.</summary>
    PastDue,

    /// <summary>Cancelada.</summary>
    Cancelled
}

/// <summary>Proveedor libre de mapas.</summary>
public enum MapProvider
{
    /// <summary>MapLibre GL con estilo vectorial.</summary>
    MapLibreVector,

    /// <summary>Teselas raster de OpenStreetMap.</summary>
    OsmRaster
}
