using System.Globalization;
using System.Text;

namespace RackPulse.App.Diagnostics;

/// <summary>Resumen estadístico de una métrica de <see cref="PerfProbe"/> (milisegundos).</summary>
public sealed record PerfMetricSummary(
    string Metric,
    int Count,
    double Min,
    double P50,
    double P95,
    double Max,
    double Mean);

/// <summary>
/// Informe de rendimiento de M2-11 (ADR-002 §9): calcula <c>count / min / p50 / p95 / max / mean</c> por
/// métrica a partir de <see cref="PerfProbe.SnapshotSamples"/> y lo exporta a CSV en
/// <c>%LOCALAPPDATA%\RackPulse\perf\</c>. Es un archivo de diagnóstico, no persistencia de datos.
/// </summary>
public static class PerfReport
{
    /// <summary>Umbral de ADR-002 §7 para <c>rack.load</c>.</summary>
    public const double LoadThresholdMs = 500;

    /// <summary>Umbral de ADR-002 §7 para el p95 de <c>hover.frame</c> / <c>hover.handler</c>.</summary>
    public const double HoverP95ThresholdMs = 16;

    /// <summary>Carpeta de los CSV de diagnóstico: <c>%LOCALAPPDATA%\RackPulse\perf</c>.</summary>
    public static string PerfDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RackPulse", "perf");

    /// <summary>Resume las muestras dadas (o las actuales de la sonda) por métrica, en orden alfabético.</summary>
    public static IReadOnlyList<PerfMetricSummary> Summarize(IReadOnlyDictionary<string, IReadOnlyList<double>>? samples = null)
    {
        samples ??= PerfProbe.SnapshotSamples();
        var result = new List<PerfMetricSummary>(samples.Count);
        foreach (var (metric, values) in samples.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (values.Count == 0)
            {
                continue;
            }

            result.Add(Summarize(metric, values));
        }

        return result;
    }

    /// <summary>Resume una serie de muestras (percentiles por rango más cercano).</summary>
    public static PerfMetricSummary Summarize(string metric, IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return new PerfMetricSummary(metric, 0, 0, 0, 0, 0, 0);
        }

        var sorted = values.ToArray();
        Array.Sort(sorted);
        return new PerfMetricSummary(
            metric,
            sorted.Length,
            sorted[0],
            Percentile(sorted, 50),
            Percentile(sorted, 95),
            sorted[^1],
            sorted.Average());
    }

    /// <summary>Percentil por rango más cercano sobre una serie ya ordenada.</summary>
    public static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    /// <summary>Texto de una línea por métrica (para el registro y el informe).</summary>
    public static string Format(IEnumerable<PerfMetricSummary> summaries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("metric                     count      min      p50      p95      max     mean");
        foreach (var s in summaries)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{s.Metric,-24} {s.Count,7} {s.Min,8:0.000} {s.P50,8:0.000} {s.P95,8:0.000} {s.Max,8:0.000} {s.Mean,8:0.000}"));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Exporta el resumen y las muestras brutas a <c>perf-{theme}-{timestamp}.csv</c> en
    /// <see cref="PerfDirectory"/> (o en <paramref name="directory"/>). Devuelve la ruta escrita.
    /// </summary>
    public static string ExportCsv(
        string theme,
        IReadOnlyDictionary<string, IReadOnlyList<double>>? samples = null,
        string? directory = null)
    {
        samples ??= PerfProbe.SnapshotSamples();
        directory ??= PerfDirectory;
        Directory.CreateDirectory(directory);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var safeTheme = string.Concat((theme ?? "unknown").Where(char.IsLetterOrDigit)).ToLowerInvariant();
        var path = Path.Combine(directory, $"perf-{safeTheme}-{stamp}.csv");

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# RackPulse PerfReport (ADR-002 §9) · diagnóstico, no persistencia");
        sb.AppendLine("section,metric,count,min_ms,p50_ms,p95_ms,max_ms,mean_ms");
        foreach (var s in Summarize(samples))
        {
            sb.AppendLine(string.Create(inv, $"summary,{s.Metric},{s.Count},{s.Min:0.0000},{s.P50:0.0000},{s.P95:0.0000},{s.Max:0.0000},{s.Mean:0.0000}"));
        }

        sb.AppendLine();
        sb.AppendLine("section,metric,index,value_ms");
        foreach (var (metric, values) in samples.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            for (var i = 0; i < values.Count; i++)
            {
                sb.AppendLine(string.Create(inv, $"sample,{metric},{i},{values[i]:0.0000}"));
            }
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
