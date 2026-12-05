namespace RackPulse.Contracts.Catalogs;

/// <summary>Tipo de pared del plano (se persiste por nombre en <c>FloorPlanWalls.Kind</c>).</summary>
public enum WallKind
{
    /// <summary>Muro macizo o estructural.</summary>
    Solid = 0,

    /// <summary>Tabique ligero.</summary>
    Light = 1,

    /// <summary>Acristalado (mampara).</summary>
    Glass = 2,
}
