using System.Globalization;
using System.Text;

namespace RackPulse.Contracts.Catalogs;

// ORC-236 — Utilidades compartidas por los catálogos de dominio (búsqueda sin mayúsculas ni acentos).

/// <summary>Normalización y coincidencia de texto de los catálogos (sin mayúsculas ni acentos).</summary>
public static class CatalogText
{
    /// <summary>Normaliza un texto: minúsculas invariantes y sin diacríticos.</summary>
    /// <param name="value">Texto.</param>
    /// <returns>Texto normalizado (vacío si es nulo).</returns>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var decomposed = value.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Indica si <paramref name="query"/> aparece en alguno de los textos (sin mayúsculas ni acentos). Una consulta vacía
    /// no coincide con nada.
    /// </summary>
    /// <param name="query">Consulta.</param>
    /// <param name="candidates">Textos candidatos (etiquetas, clave, palabras clave).</param>
    /// <returns>Verdadero si coincide.</returns>
    public static bool Matches(string? query, IEnumerable<string?> candidates)
    {
        var q = Normalize(query);
        if (q.Length == 0) return false;
        foreach (var candidate in candidates)
        {
            var c = Normalize(candidate);
            if (c.Length > 0 && c.Contains(q, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>Indica si el idioma (normalizado) es inglés.</summary>
    /// <param name="language">Código de idioma, o nulo (= español).</param>
    /// <returns>Verdadero si es inglés.</returns>
    public static bool IsEnglish(string? language)
        => Localization.SupportedLanguages.Normalize(language) == Localization.SupportedLanguages.English;
}
