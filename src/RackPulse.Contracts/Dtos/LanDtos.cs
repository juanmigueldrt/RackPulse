namespace RackPulse.Contracts.Dtos;

/// <summary>Red cableada LAN o VLAN.</summary>
/// <param name="Id">Identificador de la red.</param>
/// <param name="Kind">Tipo de red.</param>
/// <param name="Name">Nombre de la red.</param>
/// <param name="VlanTag">Etiqueta VLAN 802.1Q, o nulo para LAN.</param>
/// <param name="Cidr">Subred en notación CIDR.</param>
/// <param name="Gateway">Puerta de enlace, o nulo.</param>
/// <param name="ColorTokenKey">Clave del token de color del tema (Rp*Brush).</param>
/// <param name="AssignedPorts">Número de puertos y rosetas asignados.</param>
/// <param name="Description">Descripción o notas, o nulo.</param>
/// <param name="Tags">Etiquetas de la organización activa (ORC-259), o nulo si la consulta no las informa.</param>
public sealed record NetworkDto(
    NetworkId Id,
    NetworkKind Kind,
    string Name,
    int? VlanTag,
    string Cidr,
    string? Gateway,
    string ColorTokenKey,
    int AssignedPorts = 0,
    string? Description = null,
    IReadOnlyList<Tags.TagRefDto>? Tags = null);

/// <summary>Red inalámbrica (SSID) vinculada a una red cableada.</summary>
/// <param name="Id">Identificador de la WLAN.</param>
/// <param name="Ssid">Nombre SSID.</param>
/// <param name="Security">Seguridad.</param>
/// <param name="Band">Banda.</param>
/// <param name="NetworkId">Red LAN/VLAN vinculada.</param>
/// <param name="NetworkName">Nombre resuelto de la red vinculada.</param>
/// <param name="Hidden">Indica si el SSID está oculto.</param>
/// <param name="AccessPointCount">Número de puntos de acceso que la emiten.</param>
public sealed record WlanDto(
    WlanId Id,
    string Ssid,
    WlanSecurity Security,
    WlanBand Band,
    NetworkId NetworkId,
    string NetworkName,
    bool Hidden,
    int AccessPointCount = 0);

/// <summary>Asignación de un puerto cableado o inalámbrico a una red.</summary>
/// <param name="PortId">Puerto del rack, o nulo.</param>
/// <param name="OutletId">Roseta, o nulo.</param>
/// <param name="Label">Etiqueta legible de la asignación.</param>
/// <param name="NetworkId">Red asignada.</param>
/// <param name="PlanPosition">Posición en el plano, o nulo.</param>
/// <param name="IsWireless">Indica si es una asignación inalámbrica de un AP.</param>
public sealed record PortAssignmentDto(
    PortId? PortId,
    OutletId? OutletId,
    string Label,
    NetworkId NetworkId,
    PlanPoint? PlanPosition = null,
    bool IsWireless = false);
