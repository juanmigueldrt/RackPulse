using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;
using RackPulse.Core.Sites;
using RackPulse.Core.Traceability;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Persistence;
using RackPulse.Data.Seeding;
using RackPulse.Data.Traceability;
using Xunit.Abstractions;

namespace RackPulse.Tests;

/// <summary>
/// OPT-B0 (ORC-240) · Benchmarks deterministas de la ola OPT-B: número exacto de comandos SQL por operación
/// (<see cref="SqlCommandCountingInterceptor"/>), mediana/p95 de <c>1 warmup + 20</c> iteraciones y bytes asignados por
/// llamada en la geometría pura. Con <c>RACKPULSE_BENCH_OUT</c> se vuelcan todas las métricas a un JSON.
/// </summary>
/// <remarks>
/// En OPT-B0 solo se valida la corrección funcional (resultados no vacíos y <c>sqlCommands &gt; 0</c>): nunca topes de
/// milisegundos, que fallarían con la CPU cargada. OPT-B1..B3 fijarán topes deterministas de <c>sqlCommands</c>.
/// <para>OPT-B3: <see cref="RackPulse.Data.WorkspaceDataVersion"/> es global al proceso y toda escritura la sube; para que
/// los conteos de la caché caliente sean exactos, estos benchmarks corren en una colección sin paralelismo (después de
/// las demás, sin otras pruebas escribiendo a la vez), lo que además aísla sus tiempos.</para>
/// </remarks>
[Trait("Category", "Perf")]
[Collection(OptBPerfCollection.Name)]
public sealed class OptBPerformanceBenchmarkTests
{
    /// <summary>Iteraciones medidas (tras 1 de calentamiento).</summary>
    public const int Iterations = 20;

    private readonly ITestOutputHelper _output;

    public OptBPerformanceBenchmarkTests(ITestOutputHelper output) => _output = output;

    // =====================================================================================================
    // 1-5 · Consultas SQLite
    // =====================================================================================================

    [Fact]
    public async Task Bench01_PlanLocator_ByFloorId_And_ByRackId()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var sites = fx.Get<ISiteQueryService>();
        var rackId = await fx.RackAsync("RACK-CPD-01");
        var located = await PlanLocator.ResolveAsync(sites, rackId, CancellationToken.None);
        Assert.NotNull(located);
        var floorId = located!.Value.Floor.Id;

        var byFloor = await MeasureAsync(fx, async () =>
        {
            var r = await PlanLocator.ResolveAsync(sites, floorId, CancellationToken.None);
            Assert.NotNull(r);
            Assert.Equal(floorId, r!.Value.Floor.Id);
        });
        var byRack = await MeasureAsync(fx, async () =>
        {
            var r = await PlanLocator.ResolveAsync(sites, rackId, CancellationToken.None);
            Assert.NotNull(r);
            Assert.Equal(floorId, r!.Value.Floor.Id);
        });

        // OPT-B3 (ORC-240): topes deterministas tras B1 (antes 5 y 11 comandos SQL).
        Assert.InRange(byFloor.SqlCommands, 1, 2);
        Assert.InRange(byRack.SqlCommands, 1, 2);
        Report("Bench01_PlanLocator_ByFloorId_And_ByRackId", new()
        {
            ["byFloorId"] = byFloor.ToJson(),
            ["byRackId"] = byRack.ToJson(),
        });
    }

    [Fact]
    public async Task Bench02_GlobalSearch_Cold_And_Warm()
    {
        const string query = "sw core";
        await using var fx = await BenchFixture.CreateAsync();
        var search = fx.Get<IGlobalSearchService>();
        var graph = fx.Get<ITraceabilityGraphService>();

        // Primera llamada real sobre un proveedor recién creado (grafo sin cargar): una sola muestra.
        fx.Counter.Reset();
        var sw = Stopwatch.StartNew();
        var first = await search.SearchAsync(query);
        sw.Stop();
        var firstCall = new Dictionary<string, object?>
        {
            ["sqlCommands"] = fx.Counter.Count,
            ["ms"] = Round(sw.Elapsed.TotalMilliseconds),
            ["groups"] = first.Count,
            ["items"] = first.Sum(g => g.Items.Count),
        };
        AssertSearchHits(first);

        // Frío repetible: grafo de trazabilidad invalidado antes de cada búsqueda.
        var cold = await MeasureAsync(fx, async () =>
        {
            graph.Invalidate();
            AssertSearchHits(await search.SearchAsync(query));
        });

        // Caliente: grafo cargado y al día.
        await graph.GetIndexAsync();
        var warm = await MeasureAsync(fx, async () => AssertSearchHits(await search.SearchAsync(query)));

        Assert.True((int)firstCall["sqlCommands"]! > 0);
        Assert.True(cold.SqlCommands > 0);

        // OPT-B3 (ORC-240): con el snapshot de B4 la búsqueda en caliente solo lanza el prefiltro de puertos (antes 8).
        Assert.InRange(warm.SqlCommands, 0, 1);
        Report("Bench02_GlobalSearch_Cold_And_Warm", new()
        {
            ["query"] = query,
            ["firstCall"] = firstCall,
            ["cold"] = cold.ToJson(),
            ["warm"] = warm.ToJson(),
        });
    }

    [Fact]
    public async Task Bench03_GetRackAsync_Perf42U()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var racks = fx.Get<IRackQueryService>();
        var id = await fx.RackAsync("RACK-PERF-42U");
        var ports = 0;

        var m = await MeasureAsync(fx, async () =>
        {
            var rack = await racks.GetRackAsync(id);
            Assert.NotNull(rack);
            ports = rack!.Devices.Sum(d => d.Ports.Count);
        });

        Assert.Equal(1616, ports);
        Assert.InRange(m.SqlCommands, 1, 6);
        Report("Bench03_GetRackAsync_Perf42U", new() { ["ports"] = ports, ["getRack"] = m.ToJson() });
    }

    [Fact]
    public async Task Bench04_GetRacksAsync()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var racks = fx.Get<IRackQueryService>();
        var count = 0;

        var m = await MeasureAsync(fx, async () =>
        {
            var list = await racks.GetRacksAsync();
            Assert.NotEmpty(list);
            count = list.Count;
        });

        Assert.InRange(m.SqlCommands, 1, 4);
        Report("Bench04_GetRacksAsync", new() { ["racks"] = count, ["getRacks"] = m.ToJson() });
    }

    [Fact]
    public async Task Bench05_GetFloorPlanAsync()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var sites = fx.Get<ISiteQueryService>();
        var located = await PlanLocator.ResolveAsync(sites, await fx.RackAsync("RACK-CPD-01"), CancellationToken.None);
        Assert.NotNull(located);
        var floorId = located!.Value.Floor.Id;
        FloorPlanDto? plan = null;

        var m = await MeasureAsync(fx, async () =>
        {
            plan = await sites.GetFloorPlanAsync(floorId);
            Assert.NotNull(plan);
            Assert.NotEmpty(plan!.Racks);
        });

        Assert.InRange(m.SqlCommands, 1, 6);
        Report("Bench05_GetFloorPlanAsync", new()
        {
            ["floor"] = plan!.FloorName,
            ["rooms"] = plan.Rooms.Count,
            ["racks"] = plan.Racks.Count,
            ["outlets"] = plan.Outlets.Count,
            ["cableRuns"] = plan.CableRuns.Count,
            ["getFloorPlan"] = m.ToJson(),
        });
    }

    // =====================================================================================================
    // 6-7 · Geometría pura (sintética y determinista)
    // =====================================================================================================

    [Fact]
    public void Bench06_RoomGeometryHelper_FindOverlaps_200Rooms()
    {
        var floorId = new FloorId(DeterministicGuid(1, 0));
        var rooms = SyntheticRooms(floorId, columns: 20, rows: 10, cell: 100, size: 120);
        Assert.Equal(200, rooms.Count);

        // Candidato de 3×3 celdas en el centro de la rejilla: solapa con un bloque fijo de salas.
        var candidate = RoomGeometryHelper.RectToPolygon(new PlanRect(905, 405, 290, 290));
        var expected = RoomGeometryHelper.FindOverlaps(candidate, rooms).Count;
        Assert.True(expected > 0);

        var m = MeasurePure(() =>
        {
            var overlaps = RoomGeometryHelper.FindOverlaps(candidate, rooms);
            if (overlaps.Count != expected)
            {
                throw new InvalidOperationException("FindOverlaps no es determinista.");
            }
        });

        Report("Bench06_RoomGeometryHelper_FindOverlaps_200Rooms", new()
        {
            ["rooms"] = rooms.Count,
            ["overlaps"] = expected,
            ["findOverlaps"] = m.ToJson(),
        });
    }

    [Fact]
    public void Bench07_RoomRotationPlanner_Preview_50Rooms_100Racks_200Outlets()
    {
        var floorId = new FloorId(DeterministicGuid(2, 0));
        var rooms = SyntheticRooms(floorId, columns: 10, rows: 5, cell: 300, size: 260);
        var racks = new List<RackPlacementDto>();
        var outlets = new List<OutletPlacementDto>();
        var cables = new List<CableRunDto>();
        for (var i = 0; i < rooms.Count; i++)
        {
            var b = rooms[i].Bounds;
            for (var k = 0; k < 2; k++)
            {
                racks.Add(new RackPlacementDto(new RackId(DeterministicGuid(3, (i * 2) + k)), $"R-{i:00}-{k}",
                    new PlanPoint(b.X + 40 + (k * 60), b.Y + 50), (k % 2) * 90, RoomId: rooms[i].Id));
            }

            for (var k = 0; k < 4; k++)
            {
                var outlet = new OutletPlacementDto(new OutletId(DeterministicGuid(4, (i * 4) + k)), $"RJ-{i:00}-{k}",
                    new PlanPoint(b.X + 30 + (k * 50), b.Y + 200), rooms[i].Id);
                outlets.Add(outlet);
                var from = racks[(i * 2) + (k % 2)].Position;
                cables.Add(new CableRunDto(new CableRunId(DeterministicGuid(5, (i * 4) + k)), null, outlet.OutletId,
                    CableRouteBuilder.BuildL(from, outlet.Position, CableBendOrder.HorizontalFirst), CableBendOrder.HorizontalFirst, $"C-{i:00}-{k}"));
            }
        }

        var plan = new FloorPlanDto(floorId, "Sede", "P0", 3200, 1600, 40, rooms, racks, outlets, cables);
        Assert.Equal(50, plan.Rooms.Count);
        Assert.Equal(100, plan.Racks.Count);
        Assert.Equal(200, plan.Outlets.Count);

        // Giro de 30° de un grupo de 5 salas (fila central) alrededor de su pivote común.
        var selected = rooms.Skip(20).Take(5).Select(r => r.Id).ToArray();
        var pivot = RoomRotationMath.GroupPivot(rooms.Skip(20).Take(5).ToArray());
        var preview = RoomRotationPlanner.Preview(plan, selected, 30, pivot);
        Assert.NotSame(plan.Rooms, preview.Rooms);

        var m = MeasurePure(() =>
        {
            var p = RoomRotationPlanner.Preview(plan, selected, 30, pivot);
            if (p.Rooms.Count != 50)
            {
                throw new InvalidOperationException("Preview perdió salas.");
            }
        });

        Report("Bench07_RoomRotationPlanner_Preview_50Rooms_100Racks_200Outlets", new()
        {
            ["rooms"] = plan.Rooms.Count,
            ["racks"] = plan.Racks.Count,
            ["outlets"] = plan.Outlets.Count,
            ["cableRuns"] = plan.CableRuns.Count,
            ["rotatedRooms"] = selected.Length,
            ["preview"] = m.ToJson(),
        });
    }

    // =====================================================================================================
    // 8 · Grafo de trazabilidad
    // =====================================================================================================

    [Fact]
    public async Task Bench08_TraceabilityGraph_Load_And_Invalidation()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();
        var source = fx.CountingSource;
        Assert.Equal(0, source.LoadCount);

        // Carga perezosa: varias lecturas sin invalidar cargan una sola vez.
        await graph.GetIndexAsync();
        await graph.GetIndexAsync();
        Assert.True(graph.IsLoaded);
        Assert.Equal(1, source.LoadCount);

        // Recarga tras invalidar: 1 warmup + 20 cargas medidas, una carga por invalidación.
        var before = source.LoadCount;
        var nodes = 0;
        var m = await MeasureAsync(fx, async () =>
        {
            graph.Invalidate();
            Assert.False(graph.IsLoaded);
            var index = await graph.GetIndexAsync();
            nodes = index.NodeCount;
        });
        var loads = source.LoadCount - before;
        Assert.Equal(Iterations + 1, loads);
        Assert.True(nodes > 0);
        Assert.InRange(m.SqlCommands, 1, 5);

        // Invalidación barata: no recarga nada hasta el siguiente acceso.
        var afterLoads = source.LoadCount;
        graph.Invalidate();
        graph.Invalidate();
        Assert.Equal(afterLoads, source.LoadCount);
        await graph.GetIndexAsync();
        Assert.Equal(afterLoads + 1, source.LoadCount);

        // OPT-B3 (ORC-240) · B6: mover un rack dentro de su misma sala es una edición solo geométrica y no recarga el grafo.
        var sites = fx.Get<ISiteQueryService>();
        var siteCommands = fx.Get<ISiteCommandService>();
        var located = await PlanLocator.ResolveAsync(sites, await fx.RackAsync("RACK-CPD-01"), CancellationToken.None);
        Assert.NotNull(located);
        var plan = await sites.GetFloorPlanAsync(located!.Value.Floor.Id);
        var placement = Assert.Single(plan!.Racks);
        var geometryLoads = source.LoadCount;
        var graphVersion = graph.Version;
        var moved = await siteCommands.PlaceRackAsync(plan.FloorId, placement with { Position = new PlanPoint(placement.Position.X + 1, placement.Position.Y) });
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal(placement.RoomId, moved.Value!.RoomId);
        Assert.Equal(graphVersion, graph.Version);
        await graph.GetIndexAsync();
        Assert.Equal(geometryLoads, source.LoadCount);

        Report("Bench08_TraceabilityGraph_Load_And_Invalidation", new()
        {
            ["loadCount"] = source.LoadCount,
            ["loadsPerInvalidation"] = 1,
            ["nodes"] = nodes,
            ["load"] = m.ToJson(),
        });
    }

    // =====================================================================================================
    // Infraestructura de medición
    // =====================================================================================================

    private static void AssertSearchHits(IReadOnlyList<GlobalSearchGroupDto> groups)
    {
        Assert.NotEmpty(groups);
        Assert.Contains(groups, g => g.Items.Count > 0);
    }

    /// <summary>1 warmup + <see cref="Iterations"/> medidas; comandos SQL de cada iteración.</summary>
    private static async Task<AsyncMeasurement> MeasureAsync(BenchFixture fx, Func<Task> op)
    {
        fx.Counter.Reset();
        await op();
        var warmupCommands = fx.Counter.Count;

        var ms = new double[Iterations];
        var commands = new int[Iterations];
        for (var i = 0; i < Iterations; i++)
        {
            fx.Counter.Reset();
            var start = Stopwatch.GetTimestamp();
            await op();
            ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            commands[i] = fx.Counter.Count;
        }

        return new AsyncMeasurement(warmupCommands, commands, ms);
    }

    /// <summary>1 warmup + <see cref="Iterations"/> medidas de <paramref name="inner"/> llamadas cada una (µs y bytes por llamada).</summary>
    private static PureMeasurement MeasurePure(Action op, int inner = 50)
    {
        op();
        var us = new double[Iterations];
        var bytes = new long[Iterations];
        for (var i = 0; i < Iterations; i++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var k = 0; k < inner; k++)
            {
                op();
            }

            us[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds * 1000.0 / inner;
            bytes[i] = (GC.GetAllocatedBytesForCurrentThread() - allocated) / inner;
        }

        return new PureMeasurement(inner, us, bytes);
    }

    private static List<RoomDto> SyntheticRooms(FloorId floorId, int columns, int rows, double cell, double size)
    {
        var rooms = new List<RoomDto>(columns * rows);
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                var i = (r * columns) + c;
                rooms.Add(new RoomDto(new RoomId(DeterministicGuid(6, i)), floorId, $"Sala {i:000}", "Oficina",
                    RoomGeometryHelper.RectToPolygon(new PlanRect(c * cell, r * cell, size, size)), RoomShapeKind.Rectangle));
            }
        }

        return rooms;
    }

    private static Guid DeterministicGuid(int kind, int index) => new(index, (short)kind, 0, new byte[8]);

    private static double Round(double value) => Math.Round(value, 4);

    private static double Percentile(IReadOnlyList<double> values, double p)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    private void Report(string name, Dictionary<string, object?> metrics)
    {
        var json = JsonSerializer.Serialize(metrics, BenchJson.Options);
        _output.WriteLine($"[OPT-B0] {name}");
        _output.WriteLine(json);
        BenchJson.Add(name, metrics);
    }

    private sealed record AsyncMeasurement(int WarmupCommands, int[] Commands, double[] Ms)
    {
        public int SqlCommands => Commands.Max();

        public Dictionary<string, object?> ToJson() => new()
        {
            ["sqlCommands"] = SqlCommands,
            ["sqlCommandsMin"] = Commands.Min(),
            ["sqlCommandsWarmup"] = WarmupCommands,
            ["iterations"] = Ms.Length,
            ["medianMs"] = Round(Percentile(Ms, 50)),
            ["p95Ms"] = Round(Percentile(Ms, 95)),
            ["minMs"] = Round(Ms.Min()),
            ["maxMs"] = Round(Ms.Max()),
        };
    }

    private sealed record PureMeasurement(int CallsPerIteration, double[] Us, long[] Bytes)
    {
        public Dictionary<string, object?> ToJson() => new()
        {
            ["iterations"] = Us.Length,
            ["callsPerIteration"] = CallsPerIteration,
            ["medianUs"] = Round(Percentile(Us, 50)),
            ["p95Us"] = Round(Percentile(Us, 95)),
            ["minUs"] = Round(Us.Min()),
            ["bytesPerCall"] = Bytes.OrderBy(b => b).ElementAt(Bytes.Length / 2),
            ["bytesPerCallMax"] = Bytes.Max(),
        };
    }
}

/// <summary>Volcado acumulado de los benchmarks en <c>RACKPULSE_BENCH_OUT</c> (si está definida).</summary>
internal static class BenchJson
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static readonly object Gate = new();
    private static readonly SortedDictionary<string, object?> Results = new(StringComparer.Ordinal);

    public static void Add(string name, Dictionary<string, object?> metrics)
    {
        var path = Environment.GetEnvironmentVariable("RACKPULSE_BENCH_OUT");
        lock (Gate)
        {
            Results[name] = metrics;
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var doc = new Dictionary<string, object?>
            {
                ["suite"] = "OPT-B0 (ORC-240) OptBPerformanceBenchmarkTests",
                ["generatedAt"] = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                ["iterations"] = OptBPerformanceBenchmarkTests.Iterations,
                ["warmup"] = 1,
#if DEBUG
                ["configuration"] = "Debug",
#else
                ["configuration"] = "Release",
#endif
                ["framework"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                ["processorCount"] = Environment.ProcessorCount,
                ["benchmarks"] = Results,
            };
            File.WriteAllText(path, JsonSerializer.Serialize(doc, Options), new UTF8Encoding(false));
        }
    }
}

/// <summary>Cuenta los comandos SQL ejecutados (lecturas, escalares y no-query), síncronos o asíncronos.</summary>
public sealed class SqlCommandCountingInterceptor : DbCommandInterceptor
{
    private int _count;

    /// <summary>Comandos desde el último <see cref="Reset"/>.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Pone el contador a cero.</summary>
    public void Reset() => Interlocked.Exchange(ref _count, 0);

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Interlocked.Increment(ref _count);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _count);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Interlocked.Increment(ref _count);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _count);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Interlocked.Increment(ref _count);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _count);
        return ValueTask.FromResult(result);
    }
}

/// <summary>Decorador de la fuente SQLite del grafo que cuenta las cargas (equivalente a <c>InMemoryTraceabilityGraphSource.LoadCount</c>).</summary>
public sealed class CountingTraceabilityGraphSource : ITraceabilityGraphSource
{
    private readonly ITraceabilityGraphSource _inner;
    private int _loadCount;

    public CountingTraceabilityGraphSource(ITraceabilityGraphSource inner) => _inner = inner;

    /// <summary>Cargas completas del snapshot.</summary>
    public int LoadCount => Volatile.Read(ref _loadCount);

    public ValueTask<TraceabilityGraphSnapshot> LoadSnapshotAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _loadCount);
        return _inner.LoadSnapshotAsync(ct);
    }
}

/// <summary>
/// Base SQLite en memoria con la misma semilla que <see cref="SqliteTestFixture"/> (demo de la Fase 1 + RACK-PERF-42U),
/// con <see cref="SqlCommandCountingInterceptor"/> en todos los contextos y la fuente del grafo contada.
/// </summary>
internal sealed class BenchFixture : IAsyncDisposable
{
    private BenchFixture(SqliteConnection connection, ServiceProvider services, SqlCommandCountingInterceptor counter, CountingTraceabilityGraphSource source)
    {
        Connection = connection;
        Services = services;
        Counter = counter;
        CountingSource = source;
    }

    public SqliteConnection Connection { get; }

    public ServiceProvider Services { get; }

    public SqlCommandCountingInterceptor Counter { get; }

    public CountingTraceabilityGraphSource CountingSource { get; }

    public static async Task<BenchFixture> CreateAsync()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"rackpulse-bench-{Guid.NewGuid():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();

        var counter = new SqlCommandCountingInterceptor();
        var services = new ServiceCollection();
        services.AddSingleton(new RackPulseSeedOptions { IncludePerfRack = true });
        // TryAdd en AddSqliteData: esta fuente contada sustituye a la SQLite sin cambiar nada más.
        services.AddSingleton<CountingTraceabilityGraphSource>(sp =>
            new CountingTraceabilityGraphSource(new SqliteTraceabilityGraphSource(sp.GetRequiredService<IDbContextFactory<RackPulseDbContext>>())));
        services.AddSingleton<ITraceabilityGraphSource>(sp => sp.GetRequiredService<CountingTraceabilityGraphSource>());
        services.AddSqliteData(options => options
            .UseSqlite(connectionString, sqlite => sqlite.MigrationsAssembly(typeof(RackPulseDbContext).Assembly.GetName().Name))
            .AddInterceptors(counter));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true });

        await using (var db = provider.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContext())
        {
            await db.Database.MigrateAsync();
            await provider.GetRequiredService<IRackPulseDbSeeder>().SeedAsync(db);
        }

        return new BenchFixture(connection, provider, counter, provider.GetRequiredService<CountingTraceabilityGraphSource>());
    }

    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    public async Task<RackId> RackAsync(string name)
    {
        await using var db = Services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContext();
        return new RackId(await db.Racks.AsNoTracking().Where(r => r.Name == name).Select(r => r.Id).SingleAsync());
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Connection.CloseAsync();
        await Connection.DisposeAsync();
    }
}

/// <summary>Colección sin paralelismo de los benchmarks OPT-B (OPT-B3 · ORC-240).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OptBPerfCollection
{
    /// <summary>Nombre de la colección.</summary>
    public const string Name = "OptB-Perf";
}
