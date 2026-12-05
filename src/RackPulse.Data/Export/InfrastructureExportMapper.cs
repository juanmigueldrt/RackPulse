using RackPulse.Contracts.Export;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Export;

/// <summary>Conversión 1:1 entidad ↔ DTO de intercambio (mismos IDs y columnas; sin navegaciones).</summary>
internal static class InfrastructureExportMapper
{
    // ===== Entidad → DTO =====

    public static SiteExportDto ToDto(SiteEntity e) => new()
    {
        Id = e.Id, Name = e.Name, Address = e.Address, City = e.City, Status = e.Status,
        Latitude = e.Latitude, Longitude = e.Longitude, Notes = e.Notes, SortOrder = e.SortOrder,
        Category = e.Category, // ORC-236
        HasLocation = e.HasLocation, // ORC-251
    };

    public static FloorExportDto ToDto(FloorEntity e) => new()
    {
        Id = e.Id, SiteId = e.SiteId, Name = e.Name, Level = e.Level,
        PlanWidthPx = e.PlanWidthPx, PlanHeightPx = e.PlanHeightPx, PxPerMeter = e.PxPerMeter,
        FloorPlanImagePath = e.FloorPlanImagePath, FloorPlanSourceFileName = e.FloorPlanSourceFileName,
        FloorPlanMediaType = e.FloorPlanMediaType, FloorPlanWidthPx = e.FloorPlanWidthPx, FloorPlanHeightPx = e.FloorPlanHeightPx,
        Code = e.Code, Notes = e.Notes, PlanOpacity = e.PlanOpacity, PlanContrast = e.PlanContrast, // ORC-252
    };

    public static RoomExportDto ToDto(RoomEntity e) => new()
    {
        Id = e.Id, FloorId = e.FloorId, Name = e.Name, Category = e.Category,
        Outline = e.Outline.Select(v => new PlanPointExportDto(v.X, v.Y)).ToArray(), SortOrder = e.SortOrder,
        ShapeKind = e.ShapeKind, IsDefault = e.IsDefault, Code = e.Code, Notes = e.Notes,
    };

    public static FurnitureExportDto ToDto(FurnitureEntity e) => new()
    {
        Id = e.Id, FloorId = e.FloorId, RoomId = e.RoomId, Kind = e.Kind, Label = e.Label, X = e.X, Y = e.Y,
        WidthPx = e.WidthPx, DepthPx = e.DepthPx, RotationDeg = e.RotationDeg, FlipX = e.FlipX, FlipY = e.FlipY,
        ZOrder = e.ZOrder, IsLocked = e.IsLocked,
    };

    public static FurnitureEntity ToEntity(FurnitureExportDto d)
    {
        var now = DateTimeOffset.UtcNow;
        return new FurnitureEntity
        {
            Id = d.Id, FloorId = d.FloorId, RoomId = d.RoomId, Kind = d.Kind, Label = d.Label ?? string.Empty, X = d.X, Y = d.Y,
            WidthPx = d.WidthPx, DepthPx = d.DepthPx, RotationDeg = d.RotationDeg, FlipX = d.FlipX, FlipY = d.FlipY,
            ZOrder = d.ZOrder, IsLocked = d.IsLocked, CreatedAtUtc = now, UpdatedAtUtc = now,
        };
    }

    public static FloorPlanWallExportDto ToDto(FloorPlanWallEntity e) => new()
    {
        Id = e.Id, FloorId = e.FloorId, X1 = e.X1, Y1 = e.Y1, X2 = e.X2, Y2 = e.Y2, SweepDeg = e.SweepDeg,
        ThicknessCm = e.ThicknessCm, HeightM = e.HeightM, Kind = e.Kind, SortOrder = e.SortOrder, Label = e.Label,
    };

    public static FloorPlanWallEntity ToEntity(FloorPlanWallExportDto d)
    {
        var now = DateTimeOffset.UtcNow;
        return new FloorPlanWallEntity
        {
            Id = d.Id, FloorId = d.FloorId, X1 = d.X1, Y1 = d.Y1, X2 = d.X2, Y2 = d.Y2, SweepDeg = d.SweepDeg,
            ThicknessCm = d.ThicknessCm, HeightM = d.HeightM, Kind = d.Kind, SortOrder = d.SortOrder, Label = d.Label ?? string.Empty,
            CreatedAtUtc = now, UpdatedAtUtc = now,
        };
    }

    public static DeviceTemplateExportDto ToDto(DeviceTemplateEntity e) => new()
    {
        Id = e.Id, Vendor = e.Vendor, Model = e.Model, Kind = e.Kind, HeightU = e.HeightU,
        DepthMm = e.DepthMm, PowerWatts = e.PowerWatts, Notes = e.Notes, SortOrder = e.SortOrder,
    };

    public static TemplatePortExportDto ToDto(TemplatePortEntity e) => new()
    {
        TemplateId = e.TemplateId, Face = e.Face, Number = e.Number, Medium = e.Medium, Row = e.Row,
        Column = e.Column, PoE = e.PoE, Label = e.Label, SortOrder = e.SortOrder,
    };

    public static NetworkExportDto ToDto(NetworkEntity e) => new()
    {
        Id = e.Id, Kind = e.Kind, Name = e.Name, VlanTag = e.VlanTag, Cidr = e.Cidr, Gateway = e.Gateway,
        ColorTokenKey = e.ColorTokenKey, Description = e.Description, SortOrder = e.SortOrder,
    };

    public static WlanExportDto ToDto(WlanEntity e) => new()
    {
        Id = e.Id, Ssid = e.Ssid, Security = e.Security, Band = e.Band, NetworkId = e.NetworkId,
        Hidden = e.Hidden, SortOrder = e.SortOrder,
    };

    public static RackExportDto ToDto(RackEntity e) => new()
    {
        Id = e.Id, Name = e.Name, Location = e.Location, HeightU = e.HeightU, FloorId = e.FloorId,
        PlanX = e.PlanX, PlanY = e.PlanY, RotationDeg = e.RotationDeg,
        FootprintWidthPx = e.FootprintWidthPx, FootprintDepthPx = e.FootprintDepthPx, RoomId = e.RoomId,
    };

    public static DeviceExportDto ToDto(DeviceEntity e) => new()
    {
        Id = e.Id, RackId = e.RackId, Name = e.Name, Kind = e.Kind, Model = e.Model, PositionU = e.PositionU,
        HeightU = e.HeightU, TemplateId = e.TemplateId, PoeBudgetWatts = e.PoeBudgetWatts, Notes = e.Notes,
        Manufacturer = e.Manufacturer, SerialNumber = e.SerialNumber, PurchaseDate = e.PurchaseDate, CommissionDate = e.CommissionDate,
    };

    public static PortExportDto ToDto(PortEntity e) => new()
    {
        Id = e.Id, DeviceId = e.DeviceId, Face = e.Face, Number = e.Number, Label = e.Label, Medium = e.Medium,
        State = e.State, SpeedLabel = e.SpeedLabel, VlanLabel = e.VlanLabel, PoE = e.PoE, Row = e.Row, Column = e.Column,
    };

    public static OutletExportDto ToDto(OutletEntity e) => new()
    {
        Id = e.Id, Code = e.Code, Location = e.Location, Label = e.Label, Workstation = e.Workstation,
        FloorId = e.FloorId, RoomId = e.RoomId, PlanX = e.PlanX, PlanY = e.PlanY, PinAngleDeg = e.PinAngleDeg,
    };

    public static EndpointExportDto ToDto(EndpointEntity e) => new()
    {
        Id = e.Id, Name = e.Name, Kind = e.Kind, Ip = e.Ip, Mac = e.Mac, AssignedTo = e.AssignedTo,
        PoeDrawWatts = e.PoeDrawWatts, Status = e.Status,
    };

    public static ConnectionExportDto ToDto(ConnectionEntity e) => new()
    {
        Id = e.Id, Kind = Map(e.Kind), FromPortId = e.FromPortId, ToPortId = e.ToPortId, FromOutletId = e.FromOutletId,
        ToOutletId = e.ToOutletId, ToEndpointId = e.ToEndpointId, Face = e.Face, Category = e.Category,
        LengthM = e.LengthM, Color = e.Color, Label = e.Label, Status = Map(e.Status),
    };

    public static CableRunExportDto ToDto(CableRunEntity e) => new()
    {
        Id = e.Id, FloorId = e.FloorId, FromPortId = e.FromPortId, ToOutletId = e.ToOutletId,
        Vertices = e.Vertices.Select(v => new PlanPointExportDto(v.X, v.Y)).ToArray(), FirstBend = e.FirstBend,
        Label = e.Label, Category = e.Category, ColorTokenKey = e.ColorTokenKey, SortOrder = e.SortOrder,
    };

    public static PortAssignmentExportDto ToDto(PortAssignmentEntity e) => new()
    {
        Id = e.Id, FloorId = e.FloorId, PortId = e.PortId, OutletId = e.OutletId, Label = e.Label,
        NetworkId = e.NetworkId, PlanX = e.PlanX, PlanY = e.PlanY, IsWireless = e.IsWireless, SortOrder = e.SortOrder,
    };

    // ===== DTO → Entidad (sin navegaciones: EF inserta/actualiza cada fila desde su propia lista) =====

    public static SiteEntity ToEntity(SiteExportDto d) => new()
    {
        Id = d.Id, Name = d.Name ?? string.Empty, Address = d.Address ?? string.Empty, City = d.City ?? string.Empty,
        Status = d.Status ?? string.Empty, Latitude = d.Latitude, Longitude = d.Longitude, Notes = d.Notes, SortOrder = d.SortOrder,
        // ORC-236: paquetes antiguos sin «category» → nula; valores conocidos se normalizan a la clave canónica.
        Category = RackPulse.Contracts.Catalogs.SiteCategoryCatalog.Normalize(d.Category),
        HasLocation = d.HasLocation ?? true, // ORC-251: paquetes antiguos sin el campo
    };

    public static FloorEntity ToEntity(FloorExportDto d) => new()
    {
        Id = d.Id, SiteId = d.SiteId, Name = d.Name ?? string.Empty, Level = d.Level,
        PlanWidthPx = d.PlanWidthPx, PlanHeightPx = d.PlanHeightPx, PxPerMeter = d.PxPerMeter,
        FloorPlanImagePath = d.FloorPlanImagePath, FloorPlanSourceFileName = d.FloorPlanSourceFileName,
        FloorPlanMediaType = d.FloorPlanMediaType, FloorPlanWidthPx = d.FloorPlanWidthPx, FloorPlanHeightPx = d.FloorPlanHeightPx,
        Code = d.Code, Notes = d.Notes, PlanOpacity = d.PlanOpacity, PlanContrast = d.PlanContrast, // ORC-252: nulos en paquetes antiguos
    };

    public static RoomEntity ToEntity(RoomExportDto d)
    {
        var outline = (d.Outline ?? Array.Empty<PlanPointExportDto>()).Select(v => new PlanVertex(v.X, v.Y)).ToList();
        return new RoomEntity
        {
            Id = d.Id, FloorId = d.FloorId, Name = d.Name ?? string.Empty, Category = d.Category ?? string.Empty,
            Outline = outline, SortOrder = d.SortOrder, IsDefault = d.IsDefault, Code = d.Code ?? string.Empty, Notes = d.Notes ?? string.Empty,
            ShapeKind = d.ShapeKind ?? RackPulse.Core.Geometry.RoomGeometryHelper.ShapeOf(outline.Select(v => new RackPulse.Contracts.Dtos.PlanPoint(v.X, v.Y)).ToArray()),
        };
    }

    public static DeviceTemplateEntity ToEntity(DeviceTemplateExportDto d) => new()
    {
        Id = d.Id, Vendor = d.Vendor ?? string.Empty, Model = d.Model ?? string.Empty, Kind = d.Kind, HeightU = d.HeightU,
        DepthMm = d.DepthMm, PowerWatts = d.PowerWatts, Notes = d.Notes, SortOrder = d.SortOrder,
    };

    public static TemplatePortEntity ToEntity(TemplatePortExportDto d) => new()
    {
        TemplateId = d.TemplateId, Face = d.Face, Number = d.Number, Medium = d.Medium, Row = d.Row,
        Column = d.Column, PoE = d.PoE, Label = d.Label, SortOrder = d.SortOrder,
    };

    public static NetworkEntity ToEntity(NetworkExportDto d) => new()
    {
        Id = d.Id, Kind = d.Kind, Name = d.Name ?? string.Empty, VlanTag = d.VlanTag, Cidr = d.Cidr ?? string.Empty,
        Gateway = d.Gateway, ColorTokenKey = d.ColorTokenKey ?? string.Empty, Description = d.Description, SortOrder = d.SortOrder,
    };

    public static WlanEntity ToEntity(WlanExportDto d) => new()
    {
        Id = d.Id, Ssid = d.Ssid ?? string.Empty, Security = d.Security, Band = d.Band, NetworkId = d.NetworkId,
        Hidden = d.Hidden, SortOrder = d.SortOrder,
    };

    public static RackEntity ToEntity(RackExportDto d) => new()
    {
        Id = d.Id, Name = d.Name ?? string.Empty, Location = d.Location ?? string.Empty, HeightU = d.HeightU, FloorId = d.FloorId,
        PlanX = d.PlanX, PlanY = d.PlanY, RotationDeg = d.RotationDeg,
        FootprintWidthPx = d.FootprintWidthPx, FootprintDepthPx = d.FootprintDepthPx, RoomId = d.RoomId,
    };

    public static DeviceEntity ToEntity(DeviceExportDto d) => new()
    {
        Id = d.Id, RackId = d.RackId, Name = d.Name ?? string.Empty, Kind = d.Kind, Model = d.Model ?? string.Empty,
        PositionU = d.PositionU, HeightU = d.HeightU, TemplateId = d.TemplateId, PoeBudgetWatts = d.PoeBudgetWatts, Notes = d.Notes,
        Manufacturer = d.Manufacturer ?? string.Empty, SerialNumber = d.SerialNumber, PurchaseDate = d.PurchaseDate, CommissionDate = d.CommissionDate,
    };

    public static PortEntity ToEntity(PortExportDto d) => new()
    {
        Id = d.Id, DeviceId = d.DeviceId, Face = d.Face, Number = d.Number, Label = d.Label, Medium = d.Medium,
        State = d.State, SpeedLabel = d.SpeedLabel, VlanLabel = d.VlanLabel, PoE = d.PoE, Row = d.Row, Column = d.Column,
    };

    public static OutletEntity ToEntity(OutletExportDto d) => new()
    {
        Id = d.Id, Code = d.Code ?? string.Empty, Location = d.Location ?? string.Empty, Label = d.Label,
        Workstation = d.Workstation, FloorId = d.FloorId, RoomId = d.RoomId, PlanX = d.PlanX, PlanY = d.PlanY,
        PinAngleDeg = d.PinAngleDeg is { } pinAngle && double.IsFinite(pinAngle) ? pinAngle : null,
    };

    public static EndpointEntity ToEntity(EndpointExportDto d) => new()
    {
        Id = d.Id, Name = d.Name ?? string.Empty, Kind = d.Kind, Ip = d.Ip, Mac = d.Mac, AssignedTo = d.AssignedTo,
        PoeDrawWatts = d.PoeDrawWatts, Status = d.Status,
    };

    public static ConnectionEntity ToEntity(ConnectionExportDto d) => new()
    {
        Id = d.Id, Kind = Map(d.Kind), FromPortId = d.FromPortId, ToPortId = d.ToPortId, FromOutletId = d.FromOutletId,
        ToOutletId = d.ToOutletId, ToEndpointId = d.ToEndpointId, Face = d.Face, Category = d.Category,
        LengthM = d.LengthM, Color = d.Color, Label = d.Label, Status = Map(d.Status),
    };

    public static CableRunEntity ToEntity(CableRunExportDto d) => new()
    {
        Id = d.Id, FloorId = d.FloorId, FromPortId = d.FromPortId, ToOutletId = d.ToOutletId,
        Vertices = (d.Vertices ?? Array.Empty<PlanPointExportDto>()).Select(v => new PlanVertex(v.X, v.Y)).ToList(),
        FirstBend = d.FirstBend, Label = d.Label ?? string.Empty, Category = d.Category ?? string.Empty,
        ColorTokenKey = d.ColorTokenKey, SortOrder = d.SortOrder,
    };

    public static PortAssignmentEntity ToEntity(PortAssignmentExportDto d) => new()
    {
        Id = d.Id, FloorId = d.FloorId, PortId = d.PortId, OutletId = d.OutletId, Label = d.Label ?? string.Empty,
        NetworkId = d.NetworkId, PlanX = d.PlanX, PlanY = d.PlanY, IsWireless = d.IsWireless, SortOrder = d.SortOrder,
    };

    // ===== Enums =====

    public static InfrastructureConnectionKind Map(ConnectionKind kind) => kind switch
    {
        ConnectionKind.PatchCable => InfrastructureConnectionKind.PatchCable,
        ConnectionKind.StructuredCabling => InfrastructureConnectionKind.StructuredCabling,
        ConnectionKind.UserDrop => InfrastructureConnectionKind.UserDrop,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Tipo de conexión desconocido."),
    };

    public static ConnectionKind Map(InfrastructureConnectionKind kind) => kind switch
    {
        InfrastructureConnectionKind.PatchCable => ConnectionKind.PatchCable,
        InfrastructureConnectionKind.StructuredCabling => ConnectionKind.StructuredCabling,
        InfrastructureConnectionKind.UserDrop => ConnectionKind.UserDrop,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Tipo de conexión desconocido."),
    };

    public static InfrastructureConnectionStatus Map(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Active => InfrastructureConnectionStatus.Active,
        ConnectionStatus.Planned => InfrastructureConnectionStatus.Planned,
        ConnectionStatus.Faulty => InfrastructureConnectionStatus.Faulty,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Estado de conexión desconocido."),
    };

    public static ConnectionStatus Map(InfrastructureConnectionStatus status) => status switch
    {
        InfrastructureConnectionStatus.Active => ConnectionStatus.Active,
        InfrastructureConnectionStatus.Planned => ConnectionStatus.Planned,
        InfrastructureConnectionStatus.Faulty => ConnectionStatus.Faulty,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Estado de conexión desconocido."),
    };
}
