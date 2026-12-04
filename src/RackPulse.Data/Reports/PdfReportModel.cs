using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Reports;

namespace RackPulse.Data.Reports;

/// <summary>Instantánea inmutable de todo lo que entra en un informe PDF (P1 · ORC-209).</summary>
/// <remarks>
/// La recopila <see cref="PdfReportDataLoader"/> desde SQLite en una sola unidad de trabajo y la consume
/// <see cref="PdfReportDocumentComposer"/> sin volver a la base de datos: el render de QuestPDF es puramente en memoria.
/// </remarks>
internal sealed class PdfReportModel
{
    /// <summary>Alcance solicitado.</summary>
    public required PdfReportScopeKind Scope { get; init; }

    /// <summary>Identificador del recurso principal.</summary>
    public required Guid ResourceId { get; init; }

    /// <summary>Nombre del recurso principal.</summary>
    public required string ResourceName { get; init; }

    /// <summary>Ruta jerárquica legible («Sede » Planta » Sala » Rack»).</summary>
    public required string HierarchyPath { get; init; }

    /// <summary>Quién genera el informe.</summary>
    public required string GeneratedBy { get; init; }

    /// <summary>Instante de generación (UTC).</summary>
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    /// <summary>Local que contiene el alcance, o nulo (rack sin colocar).</summary>
    public ReportSite? Site { get; init; }

    /// <summary>Plantas incluidas.</summary>
    public required IReadOnlyList<ReportFloor> Floors { get; init; }

    /// <summary>Habitaciones incluidas.</summary>
    public required IReadOnlyList<ReportRoom> Rooms { get; init; }

    /// <summary>Mobiliario de las plantas incluidas (vacío si no hay o la petición lo excluye; ORC-268).</summary>
    public IReadOnlyList<ReportFurniture> Furniture { get; init; } = Array.Empty<ReportFurniture>();

    /// <summary>Racks incluidos (con sus equipos).</summary>
    public required IReadOnlyList<ReportRack> Racks { get; init; }

    /// <summary>Trazas físicas extremo a extremo de los puertos del alcance.</summary>
    public required IReadOnlyList<ReportTrace> Traces { get; init; }

    /// <summary>Redes cableadas (LAN/VLAN) asociadas al alcance.</summary>
    public required IReadOnlyList<ReportVlan> Vlans { get; init; }

    /// <summary>Redes inalámbricas asociadas al alcance.</summary>
    public required IReadOnlyList<ReportWlan> Wlans { get; init; }

    /// <summary>Opciones de la petición.</summary>
    public required PdfReportRequest Request { get; init; }

    /// <summary>Total de equipos.</summary>
    public int DeviceCount => Racks.Sum(r => r.Devices.Count);

    /// <summary>Puertos en uso (cualquier estado distinto de libre).</summary>
    public int UsedPorts => Racks.Sum(r => r.Devices.Sum(d => d.UsedPorts));

    /// <summary>Puertos libres.</summary>
    public int FreePorts => Racks.Sum(r => r.Devices.Sum(d => d.FreePorts));
}

/// <summary>Local.</summary>
internal sealed record ReportSite(Guid Id, string Name, string Address, string City, string Status, string? Category = null);

/// <summary>Planta.</summary>
internal sealed record ReportFloor(Guid Id, Guid SiteId, string Name, int Level);

/// <summary>Mobiliario (ORC-268).</summary>
internal sealed record ReportFurniture(Guid Id, Guid FloorId, Guid? RoomId, FurnitureKind Kind, string Label, double WidthM, double DepthM);

/// <summary>Habitación.</summary>
internal sealed record ReportRoom(Guid Id, Guid FloorId, string Name, string Category, bool IsDefault);

/// <summary>Rack con su ubicación jerárquica y sus equipos ordenados de arriba abajo.</summary>
internal sealed record ReportRack(
    Guid Id,
    string Name,
    string Location,
    int HeightU,
    Guid? FloorId,
    Guid? RoomId,
    string Path,
    IReadOnlyList<ReportDevice> Devices);

/// <summary>Equipo montado con el resumen de sus puertos.</summary>
internal sealed record ReportDevice(
    Guid Id,
    string Name,
    DeviceKind Kind,
    string Manufacturer,
    string Model,
    string? SerialNumber,
    DateOnly? PurchaseDate,
    DateOnly? CommissionDate,
    int PositionU,
    int HeightU,
    int? PoeBudgetWatts,
    int FrontPorts,
    int BackPorts,
    int FrontActivePorts,
    int BackActivePorts,
    int UsedPorts,
    int FreePorts,
    int PoePorts,
    int PoeActivePorts)
{
    /// <summary>U superior ocupada.</summary>
    public int TopU => PositionU + Math.Max(1, HeightU) - 1;
}

/// <summary>Traza física de un puerto: origen → intermedios → destino.</summary>
internal sealed record ReportTrace(
    string OriginRack,
    string OriginDevice,
    string OriginPort,
    string Route,
    string Destination,
    string Medium,
    double? LengthM,
    string Vlan,
    PortLinkState State,
    TraceCompleteness? Completeness,
    bool Faulty);

/// <summary>Red cableada asociada.</summary>
internal sealed record ReportVlan(
    Guid Id,
    NetworkKind Kind,
    int? VlanTag,
    string Name,
    string Cidr,
    string? Gateway,
    string? Description,
    int PortCount,
    int DeviceCount,
    int AssignmentCount);

/// <summary>Red inalámbrica asociada.</summary>
internal sealed record ReportWlan(
    Guid Id,
    string Ssid,
    WlanBand Band,
    WlanSecurity Security,
    string NetworkName,
    int? VlanTag,
    bool Hidden,
    int WirelessAssignments);
