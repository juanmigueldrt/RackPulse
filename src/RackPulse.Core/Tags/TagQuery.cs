using System.Globalization;
using System.Text;

namespace RackPulse.Core.Tags;

/// <summary>Resultado de <see cref="TagQuery.Parse"/>.</summary>
/// <param name="Tags">Nombres de etiqueta normalizados (minúsculas, sin diacríticos), sin repetidos. Varias = AND.</param>
/// <param name="Text">Resto del texto libre, tal como se escribió (sin las etiquetas) y con espacios simples.</param>
public sealed record TagQueryResult(IReadOnlyList<string> Tags, string Text)
{
    /// <summary>Hay al menos una etiqueta.</summary>
    public bool HasTags => Tags.Count > 0;
}

/// <summary>Analizador puro de filtros de etiqueta compartido por Ctrl+K, Recursos y Redes (ORC-259).</summary>
/// <remarks>
/// Sintaxis: <c>#etiqueta</c>, <c>tag:etiqueta</c> y <c>etiqueta:nombre</c>. Un <c>#</c> solo (o un prefijo sin nombre) es texto
/// vacío, no una etiqueta. Una etiqueta no admite espacios: para nombres con espacios se usa la forma con guiones
/// o se elige el chip.
/// </remarks>
public static class TagQuery
{
    private static readonly string[] Prefixes = { "tag:", "etiqueta:" };

    /// <summary>Analiza <paramref name="query"/>.</summary>
    /// <param name="query">Texto escrito.</param>
    /// <param name="numericHashIsText">Si es verdadero, <c>#12</c> (solo dígitos) no es etiqueta: lo usa Ctrl+K para «puerto 12».</param>
    public static TagQueryResult Parse(string? query, bool numericHashIsText = false)
    {
        var tags = new List<string>();
        var rest = new List<string>();
        foreach (var word in (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var name = ExtractName(word, numericHashIsText);
            if (name is null)
            {
                rest.Add(word);
                continue;
            }

            if (name.Length == 0)
            {
                continue; // «#» o «tag:» sin nombre: se descarta
            }

            var folded = Fold(name);
            if (folded.Length > 0 && !tags.Contains(folded, StringComparer.Ordinal))
            {
                tags.Add(folded);
            }
        }

        return new TagQueryResult(tags, string.Join(' ', rest));
    }

    /// <summary>Minúsculas invariantes y sin diacríticos («Producción» → «produccion»); recorta espacios.</summary>
    public static string Fold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var d = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Indica si todas las etiquetas pedidas (normalizadas) están en <paramref name="entityTags"/>.</summary>
    public static bool Matches(IReadOnlyCollection<string> wanted, IEnumerable<string>? entityTags)
    {
        if (wanted.Count == 0)
        {
            return true;
        }

        if (entityTags is null)
        {
            return false;
        }

        var set = entityTags as ISet<string> ?? entityTags.ToHashSet(StringComparer.Ordinal);
        return wanted.All(set.Contains);
    }

    // null = no es una etiqueta; "" = prefijo sin nombre.
    private static string? ExtractName(string word, bool numericHashIsText)
    {
        if (word[0] == '#')
        {
            var name = word[1..];
            return numericHashIsText && name.Length > 0 && name.All(char.IsAsciiDigit) ? null : name;
        }

        foreach (var prefix in Prefixes)
        {
            if (word.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return word[prefix.Length..].TrimStart('#');
            }
        }

        return null;
    }
}
