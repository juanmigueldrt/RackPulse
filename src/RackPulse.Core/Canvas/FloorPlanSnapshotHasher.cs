using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Canvas;

/// <summary>
/// Huella SHA-256 (hex en minúsculas) de una instantánea del plano (ORC-238). Serialización canónica determinista:
/// colecciones ordenadas por Id, coordenadas redondeadas a 1e-6 y formato <see cref="CultureInfo.InvariantCulture"/>.
/// La sala DEFAULT se excluye de la huella: Deshacer/Rehacer nunca la crea, borra ni modifica, así que su aparición
/// (p. ej. al borrar una sala con racks) no debe provocar conflictos de historial.
/// </summary>
public static class FloorPlanSnapshotHasher
{
    /// <summary>Calcula la huella.</summary>
    /// <param name="snapshot">Instantánea.</param>
    /// <returns>SHA-256 en hexadecimal (64 caracteres en minúsculas).</returns>
    public static string Compute(FloorPlanSnapshotDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder(1024);
        sb.Append("floor:").Append(Id(snapshot.FloorId.Value)).Append('\n');

        foreach (var r in (snapshot.Rooms ?? Array.Empty<RoomSnapshotDto>()).Where(r => !r.IsDefault).OrderBy(r => Id(r.Id.Value), StringComparer.Ordinal))
        {
            sb.Append("room:").Append(Id(r.Id.Value)).Append('|');
            Str(sb, r.Name);
            Str(sb, r.Category);
            sb.Append((int)r.ShapeKind).Append('|').Append(r.SortOrder.ToString(CultureInfo.InvariantCulture)).Append('|');
            Str(sb, r.ResponsiblePerson);
            Points(sb, r.Outline);
            // Solo si hay codigo o notas: las salas sin ellos conservan la huella que tenian (ORC-268).
            if (!string.IsNullOrEmpty(r.Code)) { sb.Append("code:"); Str(sb, r.Code); }
            if (!string.IsNullOrEmpty(r.Notes)) { sb.Append("notes:"); Str(sb, r.Notes); }
            sb.Append('\n');
        }

        foreach (var r in (snapshot.Racks ?? Array.Empty<RackPlanSnapshotDto>()).OrderBy(r => Id(r.RackId.Value), StringComparer.Ordinal))
        {
            sb.Append("rack:").Append(Id(r.RackId.Value)).Append('|')
              .Append(OptId(r.FloorId?.Value)).Append('|')
              .Append(Num(r.PlanX)).Append('|').Append(Num(r.PlanY)).Append('|')
              .Append(Num(r.RotationDeg)).Append('|')
              .Append(OptId(r.RoomId?.Value)).Append('\n');
        }

        foreach (var o in (snapshot.Outlets ?? Array.Empty<OutletPlanSnapshotDto>()).OrderBy(o => Id(o.OutletId.Value), StringComparer.Ordinal))
        {
            sb.Append("outlet:").Append(Id(o.OutletId.Value)).Append('|')
              .Append(OptId(o.FloorId?.Value)).Append('|')
              .Append(Num(o.PlanX)).Append('|').Append(Num(o.PlanY)).Append('|')
              .Append(OptId(o.RoomId?.Value));

            // Solo se añade si hay giro manual: las instantáneas sin él conservan la huella que tenían.
            if (o.PinAngleDeg is not null)
            {
                sb.Append('|').Append(Num(o.PinAngleDeg));
            }

            sb.Append('\n');
        }

        foreach (var a in (snapshot.Assignments ?? Array.Empty<AssignmentPlanSnapshotDto>()).OrderBy(a => Id(a.Id), StringComparer.Ordinal))
        {
            sb.Append("assignment:").Append(Id(a.Id)).Append('|')
              .Append(Num(a.PlanX)).Append('|').Append(Num(a.PlanY)).Append('\n');
        }

        foreach (var c in (snapshot.CableRuns ?? Array.Empty<CableRunSnapshotDto>()).OrderBy(c => Id(c.Id.Value), StringComparer.Ordinal))
        {
            sb.Append("cable:").Append(Id(c.Id.Value)).Append('|')
              .Append(OptId(c.FromPortId?.Value)).Append('|')
              .Append(OptId(c.ToOutletId?.Value)).Append('|')
              .Append((int)c.FirstBend).Append('|')
              .Append(c.SortOrder.ToString(CultureInfo.InvariantCulture)).Append('|');
            Str(sb, c.Label);
            Str(sb, c.Category);
            Str(sb, c.ColorTokenKey);
            Points(sb, c.Vertices);
            sb.Append('\n');
        }

        // ORC-268: solo si hay mobiliario, para que la huella de una planta sin muebles no cambie.
        foreach (var f in (snapshot.Furniture ?? Array.Empty<FurniturePlanSnapshotDto>()).OrderBy(f => Id(f.Id.Value), StringComparer.Ordinal))
        {
            sb.Append("furniture:").Append(Id(f.Id.Value)).Append('|')
              .Append(OptId(f.RoomId?.Value)).Append('|')
              .Append(f.Kind).Append('|');
            Str(sb, f.Label);
            sb.Append(Num(f.X)).Append('|').Append(Num(f.Y)).Append('|')
              .Append(Num(f.WidthPx)).Append('|').Append(Num(f.DepthPx)).Append('|')
              .Append(Num(f.RotationDeg)).Append('|')
              .Append(f.FlipX ? '1' : '0').Append(f.FlipY ? '1' : '0').Append(f.IsLocked ? '1' : '0').Append('|')
              .Append(f.ZOrder.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        // Editor de planos v2: solo si hay paredes, para que la huella de una planta sin paredes no cambie.
        foreach (var w in (snapshot.Walls ?? Array.Empty<WallPlanSnapshotDto>()).OrderBy(w => Id(w.Id.Value), StringComparer.Ordinal))
        {
            sb.Append("wall:").Append(Id(w.Id.Value)).Append('|')
              .Append(Num(w.X1)).Append('|').Append(Num(w.Y1)).Append('|')
              .Append(Num(w.X2)).Append('|').Append(Num(w.Y2)).Append('|')
              .Append(Num(w.SweepDeg)).Append('|').Append(Num(w.ThicknessCm)).Append('|').Append(Num(w.HeightM)).Append('|')
              .Append(w.Kind).Append('|')
              .Append(w.SortOrder.ToString(CultureInfo.InvariantCulture)).Append('|');
            Str(sb, w.Label);
            sb.Append('\n');
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Redondea una coordenada a la precisión de la huella (1e-6) normalizando −0.</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Valor redondeado.</returns>
    public static double Round(double value)
    {
        if (!double.IsFinite(value)) return value;
        var r = Math.Round(value, 6, MidpointRounding.AwayFromZero);
        return r == 0 ? 0d : r;
    }

    private static string Id(Guid id) => id.ToString("N", CultureInfo.InvariantCulture);

    private static string OptId(Guid? id) => id is { } g ? Id(g) : "-";

    private static string Num(double? value)
        => value is { } v ? Round(v).ToString("0.######", CultureInfo.InvariantCulture) : "-";

    private static void Str(StringBuilder sb, string? value)
    {
        if (value is null)
        {
            sb.Append("~|");
            return;
        }
        sb.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('|');
    }

    private static void Points(StringBuilder sb, IReadOnlyList<PlanPoint>? points)
    {
        sb.Append('[');
        if (points is not null)
        {
            foreach (var p in points) sb.Append(Num(p.X)).Append(',').Append(Num(p.Y)).Append(';');
        }
        sb.Append(']');
    }
}
