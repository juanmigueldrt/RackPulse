using System.Globalization;
using System.Text;
using RackPulse.Contracts.Naming;

namespace RackPulse.Core.Naming;

/// <summary>
/// Formateo puro del esquema de nombres (P3 · ORC-224). Con <see cref="NamingSchemeDefaults"/> reproduce exactamente
/// el nombre histórico de los equipos de rack: <c>{prefijo}-{rack sin "RACK-"}-{n:00}</c>.
/// </summary>
public static class DeviceNameFormatter
{
    /// <summary>Token del contador (obligatorio en todo patrón).</summary>
    public const string CounterToken = "{n}";

    /// <summary>Tokens admitidos.</summary>
    public static IReadOnlyList<string> Tokens { get; } = new[] { "{prefix}", "{sep}", CounterToken, "{rack}", "{room}", "{floor}", "{site}" };

    /// <summary>Máximo de intentos de <see cref="NextAvailable"/>.</summary>
    public const int MaxAttempts = 100_000;

    /// <summary>Código de rack histórico: nombre sin «RACK-» (sensible a mayúsculas, como el código previo).</summary>
    /// <param name="rackName">Nombre del rack.</param>
    /// <returns>Código.</returns>
    public static string RackCode(string? rackName) => (rackName ?? string.Empty).Replace("RACK-", string.Empty, StringComparison.Ordinal);

    /// <summary>Formatea un nombre con un valor de contador.</summary>
    /// <param name="rule">Regla.</param>
    /// <param name="context">Variables.</param>
    /// <param name="counter">Valor del contador.</param>
    /// <returns>Nombre (sin separadores duplicados ni en los extremos cuando un token opcional queda vacío).</returns>
    public static string Format(NamingSchemeRuleDto rule, NamingContext? context, int counter)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var ctx = context ?? NamingContext.Empty;
        var sep = rule.Separator ?? string.Empty;
        var pad = Math.Clamp(rule.ZeroPadding, 0, 6);
        var n = counter.ToString(pad > 0 ? new string('0', pad) : "0", CultureInfo.InvariantCulture);

        var result = new StringBuilder(rule.EffectivePattern)
            .Replace("{prefix}", rule.Prefix ?? string.Empty)
            .Replace("{rack}", ctx.Rack ?? string.Empty)
            .Replace("{room}", ctx.Room ?? string.Empty)
            .Replace("{floor}", ctx.Floor ?? string.Empty)
            .Replace("{site}", ctx.Site ?? string.Empty)
            .Replace(CounterToken, n)
            .ToString();

        // {sep} al final: un token vacío no deja «SW--01» ni «-01».
        var parts = result.Split("{sep}");
        if (parts.Length == 1) return result;
        return string.Join(sep, parts.Where(p => p.Length > 0));
    }

    /// <summary>Primer nombre libre empezando en <see cref="NamingSchemeRuleDto.StartIndex"/>.</summary>
    /// <param name="rule">Regla.</param>
    /// <param name="context">Variables.</param>
    /// <param name="existingNames">Nombres ya usados en el ámbito de unicidad (rack, planta…).</param>
    /// <param name="comparer">Comparador (por defecto sin distinguir mayúsculas, como <c>CreateDeviceAsync</c>).</param>
    /// <returns>Nombre libre.</returns>
    public static string NextAvailable(NamingSchemeRuleDto rule, NamingContext? context, IEnumerable<string> existingNames, StringComparer? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(existingNames);
        var used = existingNames as ISet<string> ?? new HashSet<string>(existingNames, comparer ?? StringComparer.OrdinalIgnoreCase);
        var start = Math.Max(0, rule.StartIndex);
        for (var i = 0; i < MaxAttempts; i++)
        {
            var name = Format(rule, context, start + i);
            if (!used.Contains(name)) return name;
        }
        return Format(rule, context, start + MaxAttempts) + "-" + Guid.NewGuid().ToString("N")[..4];
    }

    /// <summary>Valida una regla; devuelve el motivo o nulo si es válida.</summary>
    /// <param name="rule">Regla.</param>
    /// <returns>Mensaje de error, o nulo.</returns>
    public static string? Validate(NamingSchemeRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (string.IsNullOrWhiteSpace(rule.Category)) return "La categoría es obligatoria.";
        if (string.IsNullOrWhiteSpace(rule.Prefix) && (rule.Pattern?.Contains("{prefix}", StringComparison.Ordinal) ?? true))
            return "El prefijo es obligatorio.";
        if (rule.Prefix is { Length: > 16 }) return "El prefijo no puede superar 16 caracteres.";
        if (rule.Separator is { Length: > 4 }) return "El separador no puede superar 4 caracteres.";
        if (rule.ZeroPadding is < 0 or > 6) return "El relleno de ceros debe estar entre 0 y 6.";
        if (rule.StartIndex < 0) return "El primer número no puede ser negativo.";
        if (!rule.EffectivePattern.Contains(CounterToken, StringComparison.Ordinal)) return "El patrón debe incluir {n}.";
        if (rule.Pattern is { Length: > 128 }) return "El patrón no puede superar 128 caracteres.";
        return null;
    }
}
