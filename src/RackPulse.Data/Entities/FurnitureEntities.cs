using RackPulse.Contracts.Catalogs;

namespace RackPulse.Data.Entities;

/// <summary>
/// Elemento de mobiliario o arquitectónico colocado en el plano de una planta (ORC-268; tabla <c>FloorFurniture</c>).
/// Sin <c>OrganizationId</c>: la organización se deriva de Planta → Local (<c>ForOrganization</c>).
/// </summary>
public class FurnitureEntity
{
    /// <summary>Identificador (mismo GUID que <c>FurnitureId</c>).</summary>
    public Guid Id { get; set; }

    /// <summary>Planta.</summary>
    public Guid FloorId { get; set; }

    /// <summary>Sala que contiene su centro (la DEFAULT si ninguna), o nulo.</summary>
    public Guid? RoomId { get; set; }

    /// <summary>Tipo.</summary>
    public FurnitureKind Kind { get; set; }

    /// <summary>Etiqueta opcional.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Centro X (px de plano).</summary>
    public double X { get; set; }

    /// <summary>Centro Y (px de plano).</summary>
    public double Y { get; set; }

    /// <summary>Ancho (px de plano).</summary>
    public double WidthPx { get; set; }

    /// <summary>Fondo (px de plano).</summary>
    public double DepthPx { get; set; }

    /// <summary>Giro en grados [0,360).</summary>
    public double RotationDeg { get; set; }

    /// <summary>Volteo horizontal.</summary>
    public bool FlipX { get; set; }

    /// <summary>Volteo vertical.</summary>
    public bool FlipY { get; set; }

    /// <summary>Orden Z relativo dentro del mobiliario de la planta.</summary>
    public int ZOrder { get; set; }

    /// <summary>Posición bloqueada (impide mover, redimensionar y girar; no impide borrar).</summary>
    public bool IsLocked { get; set; }

    /// <summary>Alta (UTC).</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>Última modificación (UTC).</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>Planta.</summary>
    public FloorEntity? Floor { get; set; }

    /// <summary>Sala.</summary>
    public RoomEntity? Room { get; set; }
}
