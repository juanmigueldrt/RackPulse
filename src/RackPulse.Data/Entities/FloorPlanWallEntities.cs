using RackPulse.Contracts.Catalogs;

namespace RackPulse.Data.Entities;

/// <summary>
/// Pared del plano de una planta (editor de planos v2; tabla <c>FloorPlanWalls</c>): segmento recto o arco circular de
/// P1 a P2. Sin <c>OrganizationId</c>: la organización se deriva de Planta → Local (<c>ForOrganization</c>).
/// </summary>
public class FloorPlanWallEntity
{
    /// <summary>Identificador (mismo GUID que <c>FloorPlanWallId</c>).</summary>
    public Guid Id { get; set; }

    /// <summary>Planta.</summary>
    public Guid FloorId { get; set; }

    /// <summary>P1, X (px de plano).</summary>
    public double X1 { get; set; }

    /// <summary>P1, Y (px de plano).</summary>
    public double Y1 { get; set; }

    /// <summary>P2, X (px de plano).</summary>
    public double X2 { get; set; }

    /// <summary>P2, Y (px de plano).</summary>
    public double Y2 { get; set; }

    /// <summary>Barrido del arco en grados [-180, 180]; 0 = recta.</summary>
    public double SweepDeg { get; set; }

    /// <summary>Grosor físico en cm.</summary>
    public double ThicknessCm { get; set; }

    /// <summary>Altura física en metros.</summary>
    public double HeightM { get; set; }

    /// <summary>Tipo de pared (se persiste por nombre).</summary>
    public WallKind Kind { get; set; }

    /// <summary>Orden dentro de la planta.</summary>
    public int SortOrder { get; set; }

    /// <summary>Etiqueta opcional.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>Alta (UTC).</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>Última modificación (UTC).</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; }

    /// <summary>Planta.</summary>
    public FloorEntity? Floor { get; set; }
}
