using RackPulse.Contracts.Catalogs;

namespace RackPulse.Contracts.Dtos;

// Editor de planos v2 · Paredes rectas y curvas (arco circular) con grosor y tipo.

/// <summary>Pared del plano de una planta: segmento recto o arco circular de P1 a P2.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="FloorId">Planta.</param>
/// <param name="P1">Primer extremo en px de plano.</param>
/// <param name="P2">Segundo extremo en px de plano.</param>
/// <param name="SweepDeg">Barrido del arco en grados [-180, 180]; 0 = recta. Positivo: la flecha cae hacia la derecha del avance P1→P2.</param>
/// <param name="ThicknessCm">Grosor físico en cm.</param>
/// <param name="HeightM">Altura física en metros.</param>
/// <param name="Kind">Tipo de pared.</param>
/// <param name="SortOrder">Orden dentro de la planta.</param>
/// <param name="Label">Etiqueta opcional.</param>
public sealed record FloorPlanWallDto(
    FloorPlanWallId Id,
    FloorId FloorId,
    PlanPoint P1,
    PlanPoint P2,
    double SweepDeg,
    double ThicknessCm,
    double HeightM,
    WallKind Kind,
    int SortOrder,
    string Label);

/// <summary>Datos editables de una pared (alta o edición).</summary>
/// <param name="P1">Primer extremo en px de plano.</param>
/// <param name="P2">Segundo extremo en px de plano.</param>
/// <param name="SweepDeg">Barrido del arco en grados [-180, 180]; 0 = recta.</param>
/// <param name="ThicknessCm">Grosor en cm.</param>
/// <param name="HeightM">Altura en metros.</param>
/// <param name="Kind">Tipo.</param>
/// <param name="Label">Etiqueta opcional.</param>
public sealed record FloorPlanWallDraft(
    PlanPoint P1,
    PlanPoint P2,
    double SweepDeg = 0,
    double ThicknessCm = 15,
    double HeightM = 2.8,
    WallKind Kind = WallKind.Solid,
    string Label = "")
{
    /// <summary>Borrador equivalente a una pared existente.</summary>
    /// <param name="w">Pared.</param>
    /// <returns>Borrador.</returns>
    public static FloorPlanWallDraft From(FloorPlanWallDto w)
        => new(w.P1, w.P2, w.SweepDeg, w.ThicknessCm, w.HeightM, w.Kind, w.Label);
}
