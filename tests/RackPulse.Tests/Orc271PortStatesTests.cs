using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Export;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Tests;

/// <summary>ORC-271: recalculado único del estado documentado y compatibilidad con JSON antiguo («Down»).</summary>
public sealed class Orc271PortStatesTests
{
    private static async Task RemoveMarkerAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        await db.SeedHistory.Where(s => s.Id == Orc271PortStatesUpgrade.MarkerId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Upgrade_EmptyDatabase_IsSafeAndIdempotent()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        await RemoveMarkerAsync(fx);
        await using var db = fx.CreateDbContext();
        Assert.True(await Orc271PortStatesUpgrade.ApplyAsync(db));
        Assert.False(await Orc271PortStatesUpgrade.ApplyAsync(db));
        Assert.True(await db.SeedHistory.AnyAsync(s => s.Id == Orc271PortStatesUpgrade.MarkerId));
    }

    [Fact]
    public async Task Upgrade_ForcedDownOnCompleteChain_MarksCableFaulty_LogsActivity_AndIsIdempotent()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var commands = fx.Get<RackPulse.Contracts.Commands.IInfrastructureCommandService>();
        var rack = await commands.CreateRackAsync(new CreateRackCommand("RACK-271", "Sala", 24));
        var rackId = rack.Value!.Id;
        Assert.True((await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 20, 1, "SW-271"))).Succeeded);
        Assert.True((await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.PatchPanel, 18, 1, "PP-271"))).Succeeded);
        var outlet = await commands.CreateOutletAsync(new OutletDraft("R-271", "Puesto"));
        var pc = await commands.CreateEndpointAsync(new EndpointDraft("PC-271", EndpointKind.Pc, "10.71.0.10", "02:00:00:27:10:01", "T"));
        var sw = await fx.PortAsync("SW-271", 1);
        var pp = await fx.PortAsync("PP-271", 1);
        Assert.True((await commands.ConnectSwitchToPatchPanelAsync(sw, pp)).Succeeded);
        Assert.True((await commands.ConnectPatchPanelToOutletAsync(pp, outlet.Value!.Id)).Succeeded);
        Assert.True((await commands.ConnectOutletToEndpointAsync(outlet.Value.Id, pc.Value!.Id)).Succeeded);

        // Estado heredado: el técnico forzó el puerto a «Down» aunque la cadena está completa.
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(PortLinkState.Up, (await db.Ports.SingleAsync(p => p.Id == sw.Value)).State);
            await db.Ports.Where(p => p.Id == sw.Value).ExecuteUpdateAsync(s => s.SetProperty(p => p.State, PortLinkState.Down));
        }
        await RemoveMarkerAsync(fx);

        await using (var db = fx.CreateDbContext())
        {
            Assert.True(await Orc271PortStatesUpgrade.ApplyAsync(db));
        }

        await using (var db = fx.CreateDbContext())
        {
            var cord = await db.Connections.SingleAsync(c => c.Kind == ConnectionKind.PatchCable);
            Assert.Equal(ConnectionStatus.Faulty, cord.Status);
            Assert.Equal(PortLinkState.Faulty, (await db.Ports.SingleAsync(p => p.Id == sw.Value)).State);
            Assert.Equal(1, await db.ActivityEntries.CountAsync(a => a.Message == Orc271PortStatesUpgrade.MigrationMessage));
        }

        // Segunda ejecución: marcador presente → no hace nada.
        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await Orc271PortStatesUpgrade.ApplyAsync(db));
            Assert.Equal(1, await db.ActivityEntries.CountAsync(a => a.Message == Orc271PortStatesUpgrade.MigrationMessage));
        }
    }

    [Fact]
    public async Task JsonImport_LegacyDownState_IsAcceptedAndRecomputed()
    {
        await using var source = await SqliteTestFixture.CreateAsync();
        var json = await source.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();
        var original = await StatesAsync(source);

        // JSON antiguo: un puerto «Up» exportado como «Down».
        var legacy = Regex.Replace(json, @"(""state""\s*:\s*)""Up""", "$1\"Down\"", RegexOptions.IgnoreCase);
        Assert.NotEqual(json, legacy);

        await using var target = await SqliteTestFixture.CreateAsync(seed: false);
        var applied = await target.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(legacy, InfrastructureImportMode.ReplaceAll);
        Assert.True(applied.Succeeded, applied.ErrorMessage);
        Assert.Equal(original, await StatesAsync(target));
    }

    private static async Task<Dictionary<Guid, PortLinkState>> StatesAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.Ports.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.State);
    }
}
