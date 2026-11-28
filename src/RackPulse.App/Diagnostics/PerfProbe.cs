using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// Instrumentación ligera de rendimiento (ADR-002 §9). Solo está activa si la variable de entorno
/// <c>RACKPULSE_PERF=1</c> está definida al arrancar; si no, todos los métodos son no-op.
/// </summary>
/// <remarks>
/// <para>Cada métrica guarda sus muestras (milisegundos) en un búfer circular de
/// <see cref="Capacity"/> entradas. <see cref="Mark"/> guarda en la métrica <c>mark.{name}</c> los
/// milisegundos transcurridos desde que se activó la sonda.</para>
/// <para><see cref="EndOnNextFrame"/> debe llamarse desde el hilo de UI (usa
/// <see cref="CompositionTarget.Rendering"/>). El resto de métodos son seguros entre hilos.</para>
/// <para><see cref="SnapshotSamples"/> y <see cref="Reset"/> los usa <c>PerfReport</c> (ORC-173).</para>
/// </remarks>
public static class PerfProbe
{
    /// <summary>Muestras por métrica que conserva el búfer circular.</summary>
    public const int Capacity = 4096;

    /// <summary>Prefijo de las métricas creadas por <see cref="Mark"/>.</summary>
    public const string MarkPrefix = "mark.";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, SampleRing> Rings = new(StringComparer.Ordinal);
    private static readonly List<PendingSample> PendingFrame = new();
    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
    private static readonly long Origin = Stopwatch.GetTimestamp();
    private static bool renderingHooked;

    /// <summary>Indica si la sonda está activa (<c>RACKPULSE_PERF=1</c> al arrancar).</summary>
    public static bool IsEnabled { get; } =
        string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_PERF"), "1", StringComparison.Ordinal);

    /// <summary>Registra una marca de tiempo con nombre (ms desde el arranque de la sonda).</summary>
    public static void Mark(string name)
    {
        if (!IsEnabled || string.IsNullOrEmpty(name))
        {
            return;
        }

        Record(MarkPrefix + name, (Stopwatch.GetTimestamp() - Origin) * TicksToMs);
    }

    /// <summary>Inicia una medición y devuelve su marca de tiempo (0 si la sonda está inactiva).</summary>
    public static long Begin(string metric) => IsEnabled ? Stopwatch.GetTimestamp() : 0;

    /// <summary>Cierra una medición: guarda en <paramref name="metric"/> los ms desde <paramref name="startTimestamp"/>.</summary>
    public static void End(string metric, long startTimestamp)
    {
        if (!IsEnabled || startTimestamp == 0 || string.IsNullOrEmpty(metric))
        {
            return;
        }

        Record(metric, (Stopwatch.GetTimestamp() - startTimestamp) * TicksToMs);
    }

    /// <summary>
    /// Cierra la medición en el siguiente <see cref="CompositionTarget.Rendering"/> (siguiente fotograma).
    /// Debe llamarse desde el hilo de UI. Varias muestras pendientes comparten una única suscripción.
    /// </summary>
    public static void EndOnNextFrame(string metric, long startTimestamp)
    {
        if (!IsEnabled || startTimestamp == 0 || string.IsNullOrEmpty(metric))
        {
            return;
        }

        lock (Gate)
        {
            PendingFrame.Add(new PendingSample(metric, startTimestamp));
            if (renderingHooked)
            {
                return;
            }

            renderingHooked = true;
        }

        try
        {
            CompositionTarget.Rendering += OnRendering;
        }
        catch (Exception ex)
        {
            // Fuera del hilo de UI no hay CompositionTarget: se cierra ya para no perder la muestra.
            Debug.WriteLine($"PerfProbe.EndOnNextFrame fuera del hilo de UI: {ex.Message}");
            FlushPending();
        }
    }

    /// <summary>Copia de las muestras por métrica, en orden cronológico (de la más antigua a la más reciente).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<double>> SnapshotSamples()
    {
        var result = new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal);
        if (!IsEnabled)
        {
            return result;
        }

        lock (Gate)
        {
            foreach (var (metric, ring) in Rings)
            {
                result[metric] = ring.ToArray();
            }
        }

        return result;
    }

    /// <summary>Descarta todas las muestras y las mediciones pendientes de fotograma.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Rings.Clear();
            PendingFrame.Clear();
        }
    }

    private static void Record(string metric, double milliseconds)
    {
        lock (Gate)
        {
            if (!Rings.TryGetValue(metric, out var ring))
            {
                ring = new SampleRing();
                Rings[metric] = ring;
            }

            ring.Add(milliseconds);
        }
    }

    private static void OnRendering(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnRendering;
        FlushPending();
    }

    private static void FlushPending()
    {
        var now = Stopwatch.GetTimestamp();
        lock (Gate)
        {
            renderingHooked = false;
            foreach (var pending in PendingFrame)
            {
                if (!Rings.TryGetValue(pending.Metric, out var ring))
                {
                    ring = new SampleRing();
                    Rings[pending.Metric] = ring;
                }

                ring.Add((now - pending.Start) * TicksToMs);
            }

            PendingFrame.Clear();
        }
    }

    private readonly record struct PendingSample(string Metric, long Start);

    private sealed class SampleRing
    {
        private readonly double[] buffer = new double[Capacity];
        private int next;
        private int count;

        public void Add(double value)
        {
            buffer[next] = value;
            next = (next + 1) % Capacity;
            if (count < Capacity)
            {
                count++;
            }
        }

        public double[] ToArray()
        {
            var copy = new double[count];
            var start = count < Capacity ? 0 : next;
            for (var i = 0; i < count; i++)
            {
                copy[i] = buffer[(start + i) % Capacity];
            }

            return copy;
        }
    }
}
