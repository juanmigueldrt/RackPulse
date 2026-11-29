using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Persistence;
using RackPulse.Data.Seeding;

namespace RackPulse.Tests;

/// <summary>
/// Base SQLite <c>:memory:</c> aislada por test: una conexión viva propia (cada <c>:memory:</c> es una base distinta),
/// un <see cref="ServiceProvider"/> con <c>AddSqliteData(conn)</c>, migraciones aplicadas y, opcionalmente, la semilla demo.
/// </summary>
public sealed class SqliteTestFixture : IAsyncDisposable
{
    private SqliteTestFixture(SqliteConnection connection, ServiceProvider services)
    {
        Connection = connection;
        Services = services;
    }

    /// <summary>Conexión abierta compartida por todos los contextos de este fixture.</summary>
    public SqliteConnection Connection { get; }

    /// <summary>Contenedor con todos los servicios de RackPulse.Data.</summary>
    public ServiceProvider Services { get; }

    /// <summary>Crea una base nueva, la migra y (opcionalmente) la siembra.</summary>
    /// <param name="seed">Sembrar la demo de la Fase 1.</param>
    /// <param name="includePerfRack">Incluir RACK-PERF-42U en la semilla (independiente de RACKPULSE_PERF).</param>
    public static async Task<SqliteTestFixture> CreateAsync(bool seed = true, bool includePerfRack = false)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddSingleton(new RackPulseSeedOptions { IncludePerfRack = includePerfRack });
        services.AddSqliteData(connection);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false, ValidateScopes = true });

        var fixture = new SqliteTestFixture(connection, provider);
        await using (var db = fixture.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            if (seed) await provider.GetRequiredService<IRackPulseDbSeeder>().SeedAsync(db);
        }
        return fixture;
    }

    /// <summary>Contexto nuevo sobre la conexión compartida (el llamador lo libera).</summary>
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
