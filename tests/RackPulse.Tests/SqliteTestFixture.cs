using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Persistence;
using RackPulse.Data.Seeding;

namespace RackPulse.Tests;

/// <summary>
/// Base SQLite en memoria aislada por test: una base con nombre único en modo <c>Mode=Memory;Cache=Shared</c> que vive
/// mientras su conexión ancla (<see cref="Connection"/>) siga abierta, un <see cref="ServiceProvider"/> con
/// <c>AddSqliteData</c>, migraciones aplicadas y, opcionalmente, la semilla demo.
/// <para>
/// Cada <c>DbContext</c> abre <b>su propia</b> conexión (igual que la app con el archivo real): los servicios de lectura
/// lanzan consultas en paralelo (<c>Task.WhenAll</c>) y una única <see cref="SqliteConnection"/> compartida entre hilos
/// no es segura (provocaba fallos intermitentes «database is locked» / «unable to delete/modify user-function»).
/// </para>
/// </summary>
public sealed class SqliteTestFixture : IAsyncDisposable
{
    private SqliteTestFixture(SqliteConnection connection, ServiceProvider services)
    {
        Connection = connection;
        Services = services;
    }

    /// <summary>Conexión ancla abierta (misma base en memoria que todos los contextos de este fixture).</summary>
    public SqliteConnection Connection { get; }

    /// <summary>Contenedor con todos los servicios de RackPulse.Data.</summary>
    public ServiceProvider Services { get; }

    /// <summary>Crea una base nueva, la migra y (opcionalmente) la siembra.</summary>
    /// <param name="seed">Sembrar la demo de la Fase 1.</param>
    /// <param name="includePerfRack">Incluir RACK-PERF-42U en la semilla (independiente de RACKPULSE_PERF).</param>
    public static async Task<SqliteTestFixture> CreateAsync(bool seed = true, bool includePerfRack = false)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"rackpulse-test-{Guid.NewGuid():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(); // ancla: mantiene viva la base en memoria compartida

        var services = new ServiceCollection();
        services.AddSingleton(new RackPulseSeedOptions { IncludePerfRack = includePerfRack });
        services.AddSqliteData(options => options.UseSqlite(connectionString,
            sqlite => sqlite.MigrationsAssembly(typeof(RackPulseDbContext).Assembly.GetName().Name)));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true });

        var fixture = new SqliteTestFixture(connection, provider);
        await using (var db = fixture.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            if (seed) await provider.GetRequiredService<IRackPulseDbSeeder>().SeedAsync(db);
        }
        return fixture;
    }

    /// <summary>Contexto nuevo sobre la base del fixture, con su propia conexión (el llamador lo libera).</summary>
    public RackPulseDbContext CreateDbContext() =>
        Services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContext();

    /// <summary>Resuelve un servicio obligatorio.</summary>
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();

    /// <summary>Puerto por nombre de equipo, número y cara.</summary>
    public async Task<PortId> PortAsync(string deviceName, int number, RackFace face = RackFace.Front)
    {
        await using var db = CreateDbContext();
        var id = await db.Ports.AsNoTracking()
            .Where(p => p.Device!.Name == deviceName && p.Number == number && p.Face == face)
            .Select(p => p.Id)
            .SingleAsync();
        return new PortId(id);
    }

    /// <summary>Rack por nombre.</summary>
    public async Task<RackId> RackAsync(string name)
    {
        await using var db = CreateDbContext();
        return new RackId(await db.Racks.AsNoTracking().Where(r => r.Name == name).Select(r => r.Id).SingleAsync());
    }

    /// <summary>Roseta por código.</summary>
    public async Task<OutletId> OutletAsync(string code)
    {
        await using var db = CreateDbContext();
        return new OutletId(await db.Outlets.AsNoTracking().Where(o => o.Code == code).Select(o => o.Id).SingleAsync());
    }

    /// <summary>Equipo final por nombre.</summary>
    public async Task<EndpointId> EndpointAsync(string name)
    {
        await using var db = CreateDbContext();
        return new EndpointId(await db.Endpoints.AsNoTracking().Where(e => e.Name == name).Select(e => e.Id).SingleAsync());
    }

    /// <summary>Libera el proveedor y cierra la conexión (la base en memoria desaparece).</summary>
    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Connection.CloseAsync();
        await Connection.DisposeAsync();
    }
}
