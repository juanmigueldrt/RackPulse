using System.Globalization;
using System.Text.RegularExpressions;

namespace RackPulse.Core.Geometry;

/// <summary>
/// Nombres únicos para salas duplicadas (ORC-237): <c>«Barra» → «Barra 2» → «Barra 3»…</c>. La comparación ignora
/// mayúsculas y tildes (<c>«Salón» == «salon»</c>) y nunca devuelve el nombre reservado <c>DEFAULT</c>.
/// </summary>
public static partial class RoomCloneNaming
{
    /// <summary>Nombre reservado de la sala por defecto de cada planta.</summary>
    public const string ReservedName = "DEFAULT";

    /// <summary>Nombre seguro usado cuando el nombre base está vacío o es <c>DEFAULT</c>.</summary>
    public const string FallbackName = "Sala";

    private const CompareOptions NameCompare = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    /// <summary>
    /// Siguiente nombre libre a partir de <paramref name="baseName"/>. Si el nombre (sin sufijo numérico) está libre se
    /// devuelve tal cual; si termina en <c>« N»</c> (N ≥ 2) o ya existe, se busca desde 2 el primer <c>«raíz N»</c> libre.
    /// </summary>
    /// <param name="baseName">Nombre de la sala de origen.</param>
    /// <param name="existing">Nombres ya usados en la planta (incluidas las copias del mismo lote).</param>
    /// <returns>Nombre único (nunca <c>DEFAULT</c>).</returns>
    public static string NextName(string baseName, IEnumerable<string> existing)
    {
        var used = (existing ?? Enumerable.Empty<string>()).Where(n => n is not null).Select(Normalize).ToList();
        var name = Normalize(baseName);
        if (name.Length == 0 || IsReserved(name)) name = FallbackName;

        var root = name;
        var numbered = false;
        var match = TrailingNumber().Match(name);
        if (match.Success && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 2)
        {
            root = match.Groups[1].Value.TrimEnd();
            numbered = true;
            if (root.Length == 0 || IsReserved(root)) root = FallbackName;
        }

        if (!numbered && !Contains(used, root)) return root;
        for (var i = 2; i < int.MaxValue; i++)
        {
            var candidate = string.Create(CultureInfo.InvariantCulture, $"{root} {i}");
            if (!Contains(used, candidate)) return candidate;
        }
        return root; // inalcanzable en la práctica
    }

    /// <summary>Indica si dos nombres son iguales ignorando mayúsculas, tildes y espacios redundantes.</summary>
    /// <param name="a">Primer nombre.</param>
    /// <param name="b">Segundo nombre.</param>
    /// <returns>Verdadero si coinciden.</returns>
    public static bool SameName(string? a, string? b)
        => CultureInfo.InvariantCulture.CompareInfo.Compare(Normalize(a), Normalize(b), NameCompare) == 0;

    /// <summary>Indica si el nombre es el reservado <c>DEFAULT</c> (sin distinguir mayúsculas, tildes ni espacios).</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Verdadero si es <c>DEFAULT</c>.</returns>
    public static bool IsReserved(string? name) => SameName(name, ReservedName);

    /// <summary>Recorta y colapsa espacios en blanco consecutivos.</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Nombre normalizado (vacío si es nulo).</returns>
    public static string Normalize(string? name)
        => string.IsNullOrWhiteSpace(name) ? string.Empty : Whitespace().Replace(name.Trim(), " ");

    private static bool Contains(List<string> used, string candidate) => used.Any(u => SameName(u, candidate));

    [GeneratedRegex(@"^(.*\S)\s+(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingNumber();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
