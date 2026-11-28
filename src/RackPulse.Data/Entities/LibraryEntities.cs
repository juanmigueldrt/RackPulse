using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Plantilla de la librería de dispositivos.</summary>
public class DeviceTemplateEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="DeviceTemplateId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Fabricante.</summary>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Modelo (único por fabricante).</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Tipo.</summary>
    public DeviceKind Kind { get; set; }

    /// <summary>Altura en U.</summary>
    public int HeightU { get; set; }

    /// <summary>Fondo en mm.</summary>
    public int DepthMm { get; set; }

    /// <summary>Consumo típico (W).</summary>
    public int PowerWatts { get; set; }

    /// <summary>Notas, o nulo.</summary>
    public string? Notes { get; set; }

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }

    /// <summary>Puertos Front/Back.</summary>
    public List<TemplatePortEntity> Ports { get; set; } = new();
}

/// <summary>Puerto de una plantilla (clave compuesta plantilla + cara + número).</summary>
public class TemplatePortEntity
{
    /// <summary>Plantilla.</summary>
    public Guid TemplateId { get; set; }

    /// <summary>Cara.</summary>
    public RackFace Face { get; set; }

    /// <summary>Número.</summary>
    public int Number { get; set; }

    /// <summary>Medio.</summary>
    public PortMedium Medium { get; set; }

    /// <summary>Fila.</summary>
    public int Row { get; set; }

    /// <summary>Columna.</summary>
    public int Column { get; set; }

    /// <summary>Da PoE.</summary>
    public bool PoE { get; set; }

    /// <summary>Etiqueta, o nulo.</summary>
    public string? Label { get; set; }

    /// <summary>Orden original dentro de la plantilla.</summary>
    public int SortOrder { get; set; }

    /// <summary>Plantilla.</summary>
    public DeviceTemplateEntity? Template { get; set; }
}
