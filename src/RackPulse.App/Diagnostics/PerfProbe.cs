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
/// <para>OPT-B0 (ORC-240): las métricas con prefijo <c>app.</c>, <c>db.</c>, <c>nav.</c>, <c>search.</c>, <c>org.</c> o
/// <c>editor.</c> se guardan aparte (<see cref="SnapshotOptBSamples"/>): <see cref="Reset"/> no las borra y no aparecen en
/// <see cref="SnapshotSamples"/>, así las mediciones M2-11 existentes no cambian.</para>
/// </remarks>
public static class PerfProbe
{
    /// <summary>Muestras por métrica que conserva el búfer circular.</summary>
    public const int Capacity = 4096;

    /// <summary>Prefijo de las métricas creadas por <see cref="Mark"/>.</summary>
    public const string MarkPrefix = "mark.";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, SampleRing> Rings = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SampleRing> OptBRings = new(StringComparer.Ordinal);
    private static readonly string[] OptBPrefixes = { "app.", "db.", "nav.", "search.", "org.", "editor." };
    private static readonly List<PendingSample> PendingFrame = new();
    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
    private static readonly long Origin = Stopwatch.GetTimestamp();
    private static bool renderingHooked;
    private static long appStartTimestamp;
    private static int appStartClosed;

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

    /// <summary>OPT-B0: inicia <c>app.start</c> (constructor de <c>App</c>). No-op si la sonda está inactiva.</summary>
    public static void BeginAppStart()
    {
        if (IsEnabled)
        {
            Interlocked.CompareExchange(ref appStartTimestamp, Stopwatch.GetTimestamp(), 0);
        }
    }

    /// <summary>
    /// OPT-B0: cierra <c>app.start</c> en el primer fotograma tras <c>ShellPage.Loaded</c> (solo la primera vez; hilo de UI).
    /// </summary>
    public static void EndAppStartOnNextFrame()
    {
        if (!IsEnabled || Interlocked.Exchange(ref appStartClosed, 1) == 1)
        {
            return;
        }

        EndOnNextFrame("app.start", Interlocked.Read(ref appStartTimestamp));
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

    /// <summary>OPT-B0: copia de las muestras de las métricas OPT-B (<c>app.</c>, <c>db.</c>, <c>nav.</c>, <c>search.</c>, <c>org.</c>, <c>editor.</c>).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<double>> SnapshotOptBSamples()
    {
        var result = new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal);
        if (!IsEnabled)
        {
            return result;
        }

        lock (Gate)
        {
            foreach (var (metric, ring) in OptBRings)
            {
                result[metric] = ring.ToArray();
            }
        }

        return result;
    }

    /// <summary>Descarta las muestras M2-11 y las mediciones pendientes de fotograma (no las métricas OPT-B).</summary>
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
            RingFor(metric).Add(milliseconds);
        }
    }

    /// <summary>Búfer de la métrica (en el almacén OPT-B si su prefijo lo indica). Llamar con <see cref="Gate"/> tomado.</summary>
    private static SampleRing RingFor(string metric)
    {
        var store = IsOptBMetric(metric) ? OptBRings : Rings;
        if (!store.TryGetValue(metric, out var ring))
        {
            ring = new SampleRing();
            store[metric] = ring;
        }

        return ring;
    }

    private static bool IsOptBMetric(string metric)
    {
        foreach (var prefix in OptBPrefixes)
        {
            if (metric.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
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
                RingFor(pending.Metric).Add((now - pending.Start) * TicksToMs);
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
