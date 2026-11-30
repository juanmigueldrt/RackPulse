using System.Globalization;
using System.Text;
using RackPulse.Contracts.Export;

namespace RackPulse.Core.Export;

/// <summary>
/// Generador CSV puro (P2 · ORC-213 / ORC-214): RFC 4180 (comillas dobles, saltos CRLF), BOM UTF-8 opcional, límite de
/// filas y neutralización de inyección de fórmulas (celdas que empiezan por <c>= + - @</c>, tabulador o retorno de carro
/// se prefijan con <c>'</c>, salvo números con signo). Sin E/S: devuelve los bytes para que la UI los guarde.
/// </summary>
public static class CsvDocumentBuilder
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Construye un CSV a partir de cabeceras y filas ya formateadas como texto.</summary>
    /// <param name="fileStem">Raíz del nombre de archivo («racks», «bom-RACK-01»…); se sanea y se le añade marca de tiempo.</param>
    /// <param name="headers">Cabeceras.</param>
    /// <param name="rows">Filas (cada una con tantas celdas como cabeceras; las que falten se dejan vacías).</param>
    /// <param name="options">Opciones, o nulo para <see cref="CsvExportOptions.Default"/>.</param>
    /// <param name="timestamp">Marca de tiempo del nombre, o nulo para la hora local actual.</param>
    /// <returns>El archivo CSV.</returns>
    public static CsvExportResult Build(
        string fileStem,
        IReadOnlyList<string> headers,
        IEnumerable<IReadOnlyList<string?>> rows,
        CsvExportOptions? options = null,
        DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        if (headers.Count == 0) throw new ArgumentException("El CSV necesita al menos una cabecera.", nameof(headers));
        var opts = options ?? CsvExportOptions.Default;
        if (opts.MaxRows < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxRows no puede ser negativo.");
        if (opts.Delimiter is '"' or '\r' or '\n') throw new ArgumentException("Separador CSV no válido.", nameof(options));

        var sb = new StringBuilder();
        AppendRow(sb, headers, headers.Count, opts.Delimiter);
        var count = 0;
        var truncated = false;
        foreach (var row in rows)
        {
            if (count >= opts.MaxRows)
            {
                truncated = true;
                break;
            }
            AppendRow(sb, row, headers.Count, opts.Delimiter);
            count++;
        }

        var body = Utf8NoBom.GetBytes(sb.ToString());
        byte[] content;
        if (opts.IncludeUtf8Bom)
        {
            var bom = Encoding.UTF8.GetPreamble();
            content = new byte[bom.Length + body.Length];
            bom.CopyTo(content, 0);
            body.CopyTo(content, bom.Length);
        }
        else
        {
            content = body;
        }
        return new CsvExportResult(content, SuggestFileName(fileStem, timestamp ?? DateTimeOffset.Now), count, truncated);
    }

    /// <summary>Escapa una celda según RFC 4180 y neutraliza fórmulas.</summary>
    /// <param name="value">Valor, o nulo (celda vacía).</param>
    /// <param name="delimiter">Separador en uso.</param>
    /// <returns>Celda lista para escribir.</returns>
    public static string EscapeField(string? value, char delimiter = ';')
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var text = NeedsFormulaGuard(value) ? "'" + value : value;
        var mustQuote = text.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) >= 0 || text[0] == ' ' || text[^1] == ' ';
        return mustQuote ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    /// <summary>Nombre de archivo seguro: <c>rackpulse-{stem}-{yyyyMMdd-HHmm}.csv</c>.</summary>
    /// <param name="fileStem">Raíz.</param>
    /// <param name="timestamp">Marca de tiempo.</param>
    /// <returns>Nombre sugerido.</returns>
    public static string SuggestFileName(string fileStem, DateTimeOffset timestamp)
    {
        var sb = new StringBuilder();
        foreach (var c in (fileStem ?? string.Empty).Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
            else if (char.IsWhiteSpace(c) || c is '.' or '·' or '/' or '\\') sb.Append('-');
            else if (char.IsLetter(c)) sb.Append(RemoveDiacritic(c));
        }
        var stem = CollapseDashes(sb.ToString());
        if (stem.Length == 0) stem = "export";
        return string.Create(CultureInfo.InvariantCulture, $"rackpulse-{stem}-{timestamp:yyyyMMdd-HHmm}.csv");
    }

    private static void AppendRow(StringBuilder sb, IReadOnlyList<string?> cells, int width, char delimiter)
    {
        for (var i = 0; i < width; i++)
        {
            if (i > 0) sb.Append(delimiter);
            sb.Append(EscapeField(i < cells.Count ? cells[i] : null, delimiter));
        }
        sb.Append("\r\n");
    }

    private static bool NeedsFormulaGuard(string value)
    {
        var first = value[0];
        if (first is '=' or '@' or '\t' or '\r') return true;
        if (first is '+' or '-')
        {
            return !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && !double.TryParse(value, NumberStyles.Float, CultureInfo.GetCultureInfo("es-ES"), out _);
        }
        return false;
    }

    private static char RemoveDiacritic(char c)
    {
        var normalized = c.ToString().Normalize(NormalizationForm.FormD);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && char.IsAsciiLetterOrDigit(ch)) return ch;
        }
        return '-';
    }

    private static string CollapseDashes(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c == '-' && sb.Length > 0 && sb[^1] == '-') continue;
            sb.Append(c);
        }
        return sb.ToString().Trim('-');
    }
}
