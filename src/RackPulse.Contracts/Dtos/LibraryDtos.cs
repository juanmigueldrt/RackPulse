namespace RackPulse.Contracts.Dtos;

/// <summary>Puerto de una plantilla de dispositivo.</summary>
/// <param name="Number">Número del puerto.</param>
/// <param name="Medium">Medio físico.</param>
/// <param name="Face">Cara del equipo donde está.</param>
/// <param name="Row">Fila en la rejilla.</param>
/// <param name="Column">Columna en la rejilla.</param>
/// <param name="PoE">Indica si da PoE.</param>
/// <param name="Label">Etiqueta opcional.</param>
public sealed record TemplatePortDto(
    int Number,
    PortMedium Medium,
    RackFace Face,
    int Row,
    int Column,
    bool PoE,
    string? Label = null);

/// <summary>Plantilla de la librería de dispositivos.</summary>
/// <param name="Id">Identificador de la plantilla.</param>
/// <param name="Vendor">Fabricante.</param>
/// <param name="Model">Modelo.</param>
/// <param name="Kind">Tipo de equipo.</param>
/// <param name="HeightU">Altura en U.</param>
/// <param name="DepthMm">Fondo en mm.</param>
/// <param name="PowerWatts">Consumo típico en vatios.</param>
/// <param name="Notes">Notas, o nulo.</param>
/// <param name="Ports">Puertos frontales y traseros.</param>
public sealed record DeviceTemplateDto(
    DeviceTemplateId Id,
    string Vendor,
    string Model,
    DeviceKind Kind,
    int HeightU,
    int DepthMm,
    int PowerWatts,
    string? Notes,
    IReadOnlyList<TemplatePortDto> Ports);
