using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Tests;

/// <summary>
/// OPT-B3 (ORC-240): integración de OPT-B1 + OPT-B2 y arranque (B8).
/// <list type="bullet">
/// <item>Toda escritura por <see cref="DbContextFactoryExtensions.WriteAsync{T}"/> sube <see cref="WorkspaceDataVersion"/>
/// (también la de servicios que no lo hacen por su cuenta, como la biblioteca de equipos), incluso si falla.</item>
/// <item><see cref="ServiceCollectionExtensions.PrepareRackPulseDatabaseAsync"/> deja la base lista sin cargar el grafo;
/// <see cref="ServiceCollectionExtensions.WarmUpRackPulseCachesAsync"/> lo carga una vez y es idempotente.</item>
/// </list>
/// </summary>
public sealed class OptB3IntegrationTests
{
    [Fact]
    public async Task WriteAsync_BumpsWorkspaceDataVersion_OnSuccessAndOnFailure()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var factory = fx.Get<IDbContextFactory<RackPulseDbContext>>();

        var before = WorkspaceDataVersion.Current;
        var result = await factory.WriteAsync((_, _) => Task.FromResult(42));
        Assert.Equal(42, result);
        Assert.True(WorkspaceDataVersion.Current > before);

        var beforeFailure = WorkspaceDataVersion.Current;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.WriteAsync((_, _) => Task.FromException(new InvalidOperationException("fallo simulado"))));
        Assert.True(WorkspaceDataVersion.Current > beforeFailure);
    }

    [Fact]
    public async Task Prepare_DoesNotLoadTheGraph_AndWarmUpLoadsItOnce()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();

        var seeded = await fx.Services.PrepareRackPulseDatabaseAsync();
        Assert.False(seeded);
        Assert.False(graph.IsLoaded);
        Assert.Equal(0, fx.CountingSource.LoadCount);

        await fx.Services.WarmUpRackPulseCachesAsync();
        Assert.True(graph.IsLoaded);
        Assert.Equal(1, fx.CountingSource.LoadCount);

        // Idempotente: una segunda precarga (o una carga bajo demanda) reutiliza el índice.
        await fx.Services.WarmUpRackPulseCachesAsync();
        await graph.GetIndexAsync();
        Assert.Equal(1, fx.CountingSource.LoadCount);
    }

    [Fact]
    public async Task WarmUp_ConcurrentWithOnDemandLoad_LoadsTheGraphOnce()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var graph = fx.Get<ITraceabilityGraphService>();
        var racks = fx.Get<IRackQueryService>();
        var perf = await fx.RackAsync("RACK-PERF-42U");

        // El hover o la apertura de un rack pueden llegar antes de que termine la precarga en segundo plano.
        var warmUp = fx.Services.WarmUpRackPulseCachesAsync();
        var traces = graph.GetPortTracesForRackAsync(perf).AsTask();
        var rack = racks.GetRackAsync(perf);
        await Task.WhenAll(warmUp, traces, rack);

        Assert.NotEmpty(await traces);
        Assert.NotNull(await rack);
        Assert.Equal(1, fx.CountingSource.LoadCount);
    }
}
