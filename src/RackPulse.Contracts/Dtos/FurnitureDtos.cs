using RackPulse.Contracts.Catalogs;

namespace RackPulse.Contracts.Dtos;

// ORC-268 · Mobiliario y elementos arquitectónicos del plano.

/// <summary>Elemento de mobiliario colocado en el plano de una planta.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="FloorId">Planta.</param>
/// <param name="RoomId">Sala que contiene su centro (la DEFAULT si ninguna), o nulo.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="Label">Etiqueta opcional (vacía = sin etiqueta).</param>
/// <param name="Center">Centro en px de plano.</param>
/// <param name="WidthPx">Ancho en px de plano.</param>
/// <param name="DepthPx">Fondo en px de plano.</param>
/// <param name="RotationDeg">Giro en grados [0,360).</param>
/// <param name="FlipX">Volteo horizontal.</param>
/// <param name="FlipY">Volteo vertical.</param>
/// <param name="ZOrder">Orden relativo dentro del mobiliario de la planta.</param>
/// <param name="IsLocked">Posición bloqueada.</param>
public sealed record FurnitureDto(
    FurnitureId Id,
    FloorId FloorId,
    RoomId? RoomId,
    FurnitureKind Kind,
    string Label,
    PlanPoint Center,
    double WidthPx,
    double DepthPx,
    double RotationDeg,
    bool FlipX,
    bool FlipY,
    int ZOrder,
    bool IsLocked);

/// <summary>Datos editables de un elemento de mobiliario (alta o edición).</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="Label">Etiqueta opcional.</param>
/// <param name="Center">Centro en px de plano.</param>
/// <param name="WidthPx">Ancho en px.</param>
/// <param name="DepthPx">Fondo en px.</param>
/// <param name="RotationDeg">Giro en grados.</param>
/// <param name="FlipX">Volteo horizontal.</param>
/// <param name="FlipY">Volteo vertical.</param>
/// <param name="IsLocked">Posición bloqueada.</param>
public sealed record FurnitureDraft(
    FurnitureKind Kind,
    string Label,
    PlanPoint Center,
    double WidthPx,
    double DepthPx,
    double RotationDeg = 0,
    bool FlipX = false,
    bool FlipY = false,
    bool IsLocked = false)
{
    /// <summary>Borrador equivalente a un elemento existente.</summary>
    /// <param name="f">Elemento.</param>
    /// <returns>Borrador.</returns>
    public static FurnitureDraft From(FurnitureDto f)
        => new(f.Kind, f.Label, f.Center, f.WidthPx, f.DepthPx, f.RotationDeg, f.FlipX, f.FlipY, f.IsLocked);
}

/// <summary>Movimiento de un elemento en el orden Z del mobiliario.</summary>
public enum FurnitureZMove
{
    /// <summary>Traer al frente.</summary>
    Front,

    /// <summary>Enviar atrás.</summary>
    Back,
}
