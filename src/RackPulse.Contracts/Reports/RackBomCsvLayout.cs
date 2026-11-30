using System.Globalization;
using System.Text;

namespace RackPulse.Contracts.Reports;

// P2 · ORC-214 — Formato común del CSV de la BOM de un rack. Puro (sin E/S ni dependencias) para que lo compartan la
// implementación SQLite (que lo serializa con RackPulse.Core.Export.CsvDocumentBuilder), el mock y la UI (etiquetas).

/// <summary>Columnas, filas, etiquetas y nombre de archivo del CSV de lista de materiales (BOM) de un rack.</summary>
public static class RackBomCsvLayout
{
    /// <summary>Texto para categorías de cable vacías.</summary>
    public const string NoCategory = "Sin categoría";

    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Cabeceras del CSV.</summary>
    public static IReadOnlyList<string> Headers { get; } = new[]
    {
        "Sección", "Concepto", "Fabricante", "Modelo", "Categoría", "Cantidad", "U por unidad", "U totales", "Detalle",
    };

    /// <summary>Etiqueta legible de un tipo de equipo.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Etiqueta.</returns>
    public static string KindLabel(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "SAI / UPS",
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => "Accesorio",
        _ => kind.ToString(),
    };

    /// <summary>Etiqueta legible de un medio físico.</summary>
    /// <param name="medium">Medio.</param>
    /// <returns>Etiqueta.</returns>
    public static string MediumLabel(PortMedium medium) => medium switch
    {
        PortMedium.Rj45 => "RJ-45 (cobre)",
        PortMedium.SfpPlus => "SFP+ (fibra/DAC)",
        _ => medium.ToString(),
    };

    /// <summary>U libres del rack (nunca negativas).</summary>
    /// <param name="bom">BOM.</param>
    /// <returns>U libres.</returns>
    public static int FreeUnits(RackBomDto bom) => Math.Max(0, bom.RackHeightU - bom.UsedUnits);

    /// <summary>Porcentaje de ocupación (0–100, una cifra decimal).</summary>
    /// <param name="bom">BOM.</param>
    /// <returns>Porcentaje.</returns>
    public static double OccupancyPercent(RackBomDto bom)
        => bom.RackHeightU <= 0 ? 0 : Math.Round(Math.Min(100.0, bom.UsedUnits * 100.0 / bom.RackHeightU), 1);

    /// <summary>Equipos totales del rack.</summary>
    /// <param name="bom">BOM.</param>
    /// <returns>Número de equipos.</returns>
    public static int DeviceCount(RackBomDto bom) => bom.DeviceGroups.Sum(g => g.Quantity);

    /// <summary>Filas del CSV (sin cabecera), en el orden de <see cref="Headers"/>.</summary>
    /// <param name="bom">BOM.</param>
    /// <returns>Filas.</returns>
    public static IEnumerable<IReadOnlyList<string?>> BuildRows(RackBomDto bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        const string rack = "Rack";
        yield return Info(rack, "Nombre", bom.RackName);
        yield return Info(rack, "Ubicación", bom.LocationPath);
        yield return Info(rack, "Altura (U)", N(bom.RackHeightU));
        yield return Info(rack, "U ocupadas", N(bom.UsedUnits));
        yield return Info(rack, "U libres", N(FreeUnits(bom)));
        yield return Info(rack, "Ocupación (%)", OccupancyPercent(bom).ToString("0.0", Es));
        yield return Info(rack, "Equipos totales", N(DeviceCount(bom)));
        yield return Info(rack, "Generado", bom.GeneratedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

        const string devices = "Equipos";
        foreach (var g in bom.DeviceGroups)
        {
            yield return new string?[]
            {
                devices, "Grupo", g.Manufacturer, g.Model, KindLabel(g.Kind), N(g.Quantity), N(g.UnitsPerDevice), N(g.TotalUnits),
                string.Join(", ", g.DeviceNames),
            };
        }
        yield return new string?[] { devices, "Total", null, null, null, N(DeviceCount(bom)), null, N(bom.DeviceGroups.Sum(g => g.TotalUnits)), null };

        const string cabling = "Cableado";
        var c = bom.Connections;
        yield return Count(cabling, "Puertos totales", c.TotalPorts);
        yield return Count(cabling, "Puertos usados", c.UsedPorts);
        yield return Count(cabling, "Puertos libres", Math.Max(0, c.TotalPorts - c.UsedPorts));
        yield return Count(cabling, "Latiguillos", c.PatchCableCount);
        yield return Count(cabling, "Cableado estructurado", c.StructuredCablingCount);

        const string byMedium = "Por medio";
        foreach (var m in c.ByMedium)
        {
            yield return new string?[]
            {
                byMedium, MediumLabel(m.Medium), null, null, null, N(m.TotalPorts), null, null,
                string.Create(Es, $"Usados {m.UsedPorts} · Libres {Math.Max(0, m.TotalPorts - m.UsedPorts)} · Latiguillos {m.PatchCables} · Estructurado {m.StructuredCables}"),
            };
        }

        const string byCategory = "Cables por categoría";
        foreach (var (category, count) in c.ByCategory)
        {
            yield return Count(byCategory, category, count);
        }
    }

    /// <summary>Nombre de archivo seguro <c>BOM_{rack}_{yyyyMMdd}.csv</c> (ASCII, sin caracteres reservados).</summary>
    /// <param name="rackName">Nombre del rack.</param>
    /// <param name="timestamp">Fecha.</param>
    /// <returns>Nombre sugerido.</returns>
    public static string SuggestFileName(string? rackName, DateTimeOffset timestamp)
    {
        var sb = new StringBuilder();
        foreach (var c in (rackName ?? string.Empty).Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '.') sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        var stem = sb.ToString().Trim('_', '.', '-');
        if (stem.Length == 0) stem = "rack";
        if (stem.Length > 80) stem = stem[..80].TrimEnd('_', '.', '-');
        return string.Create(CultureInfo.InvariantCulture, $"BOM_{stem}_{timestamp:yyyyMMdd}.csv");
    }

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string?[] Info(string section, string concept, string? detail)
        => new[] { section, concept, null, null, null, null, null, null, detail };

    private static string?[] Count(string section, string concept, int count)
        => new[] { section, concept, null, null, null, N(count), null, null, null };
}
