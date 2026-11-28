using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Red cableada LAN o VLAN.</summary>
public class NetworkEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="NetworkId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Tipo.</summary>
    public NetworkKind Kind { get; set; }

    /// <summary>Nombre.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Etiqueta 802.1Q (única), o nulo para LAN.</summary>
    public int? VlanTag { get; set; }

    /// <summary>Subred CIDR.</summary>
    public string Cidr { get; set; } = string.Empty;

    /// <summary>Puerta de enlace, o nulo.</summary>
    public string? Gateway { get; set; }

    /// <summary>Token de color del tema.</summary>
    public string ColorTokenKey { get; set; } = string.Empty;

    /// <summary>Descripción, o nulo.</summary>
    public string? Description { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }
}

/// <summary>Red inalámbrica (SSID) vinculada a una red cableada.</summary>
public class WlanEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="WlanId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>SSID (único).</summary>
    public string Ssid { get; set; } = string.Empty;

    /// <summary>Seguridad.</summary>
    public WlanSecurity Security { get; set; }

    /// <summary>Banda.</summary>
    public WlanBand Band { get; set; }

    /// <summary>Red vinculada.</summary>
    public Guid NetworkId { get; set; }

    /// <summary>SSID oculto.</summary>
    public bool Hidden { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }

    /// <summary>Red vinculada.</summary>
    public NetworkEntity? Network { get; set; }
}

/// <summary>Asignación de un puerto de rack, roseta o radio de AP a una red, en el plano de una planta.</summary>
public class PortAssignmentEntity
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Planta en cuyo plano se muestra.</summary>
    public Guid FloorId { get; set; }

    /// <summary>Puerto del rack, o nulo.</summary>
    public Guid? PortId { get; set; }

    /// <summary>Roseta, o nulo.</summary>
    public Guid? OutletId { get; set; }

    /// <summary>Etiqueta legible.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Red asignada.</summary>
    public Guid NetworkId { get; set; }

    /// <summary>Posición X en el plano, o nulo.</summary>
    public double? PlanX { get; set; }

    /// <summary>Posición Y en el plano, o nulo.</summary>
    public double? PlanY { get; set; }

    /// <summary>Asignación inalámbrica (radio de un AP).</summary>
    public bool IsWireless { get; set; }

    /// <summary>Orden de presentación dentro de la planta.</summary>
    public int SortOrder { get; set; }

    /// <summary>Planta.</summary>
    public FloorEntity? Floor { get; set; }

    /// <summary>Puerto.</summary>
    public PortEntity? Port { get; set; }

    /// <summary>Roseta.</summary>
    public OutletEntity? Outlet { get; set; }

    /// <summary>Red.</summary>
    public NetworkEntity? Network { get; set; }
}
