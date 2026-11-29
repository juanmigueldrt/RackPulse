using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Data.Entities;

namespace RackPulse.Tests;

/// <summary>Ciclo CRUD completo vía <see cref="IInfrastructureCommandService"/> y round-trip JSON versionado (M4-03).</summary>
public sealed class CrudAndJsonRoundTripTests
{
    private static readonly (string Device, int Number)[] EightTracePorts =
    {
        ("SW-Core-01", 14), ("PP-02", 5), ("SW-Core-01", 24), ("SW-Core-01", 20),
        ("SW-Core-01", 29), ("SW-Core-01", 49), ("SW-Core-01", 1), ("PP-01", 14),
    };

    // =====================================================================================================
    // CRUD
    // =====================================================================================================

    [Fact]
    public async Task FullCrudCycle_RackDevicesOutletEndpointCabling_TraceCompleteThenFreed()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var commands = fx.Get<IInfrastructureCommandService>();
        var tooltip = fx.Get<IPortTraceTooltipService>();

        // 1. Rack.
        var rack = await commands.CreateRackAsync(new CreateRackCommand("RACK-TEST-01", "Sala de pruebas", 24));
        Assert.True(rack.Succeeded, rack.ErrorMessage);
        var rackId = rack.Value!.Id;
        Assert.Equal(24, rack.Value.HeightU);

        // 2. Switch + patch panel con generación automática de puertos.
        var sw = await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Switch, 20, 1, "SW-T-01", PoE: true, PoeBudgetWatts: 370));
        Assert.True(sw.Succeeded, sw.ErrorMessage);
        Assert.Equal(28, sw.Value!.Ports.Count); // 24 RJ45 + 4 SFP+
        Assert.Equal(24, sw.Value.Ports.Count(p => p.Medium == PortMedium.Rj45));
        Assert.Equal(4, sw.Value.Ports.Count(p => p.Medium == PortMedium.SfpPlus));
        Assert.All(sw.Value.Ports.Where(p => p.Medium == PortMedium.Rj45), p => Assert.True(p.PoE));

        var pp = await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.PatchPanel, 18, 1, "PP-T-01"));
        Assert.True(pp.Succeeded, pp.ErrorMessage);
        await using (var db = fx.CreateDbContext())
        {
            var faces = await db.Ports.Where(p => p.DeviceId == pp.Value!.Id.Value).GroupBy(p => p.Face).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
            Assert.Equal(24, faces.Single(f => f.Key == RackFace.Front).Count);
            Assert.Equal(24, faces.Single(f => f.Key == RackFace.Back).Count);
        }

        // Rechazo de solape de U (U20 ya ocupada por el switch) sin escribir nada.
        var devicesBefore = await CountAsync(fx, db => db.Devices);
        var overlap = await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Server, 20, 2, "SRV-T-01"));
        Assert.False(overlap.Succeeded);
        Assert.Equal(TopologyRuleCode.RackUOverlap, overlap.ErrorCode);
        Assert.Equal(devicesBefore, await CountAsync(fx, db => db.Devices));
        var outOfBounds = await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, DeviceKind.Server, 24, 2, "SRV-T-02"));
        Assert.False(outOfBounds.Succeeded);
        Assert.Equal(TopologyRuleCode.RackUOutOfBounds, outOfBounds.ErrorCode);

        // 3. Roseta + equipo final.
        var outlet = await commands.CreateOutletAsync(new OutletDraft("R-T-001", "Sala de pruebas · Puesto 1"));
        Assert.True(outlet.Succeeded, outlet.ErrorMessage);
        var pc = await commands.CreateEndpointAsync(new EndpointDraft("PC-T-001", EndpointKind.Pc, "10.50.0.10", "02:00:00:AA:00:01", "Tester"));
        Assert.True(pc.Succeeded, pc.ErrorMessage);
        Assert.False(pc.HasWarnings);

        // 4. Cableado: Switch ↔ PP (frontal), PP (trasero) ↔ Roseta, Roseta ↔ Equipo final.
        var swP1 = await fx.PortAsync("SW-T-01", 1);
        var ppP1 = await fx.PortAsync("PP-T-01", 1);
        var cord = await commands.ConnectSwitchToPatchPanelAsync(swP1, ppP1);
        Assert.True(cord.Succeeded, cord.ErrorMessage);
        Assert.Equal(TopologyConnectionKind.PatchCable, cord.Value!.Kind);

        var structured = await commands.ConnectPatchPanelToOutletAsync(ppP1, outlet.Value!.Id); // frontal → gemelo trasero
        Assert.True(structured.Succeeded, structured.ErrorMessage);
        Assert.Equal(await fx.PortAsync("PP-T-01", 1, RackFace.Back), structured.Value!.FromPortId);

        var drop = await commands.ConnectOutletToEndpointAsync(outlet.Value.Id, pc.Value!.Id);
        Assert.True(drop.Succeeded, drop.ErrorMessage);

        // 5. Traza completa de 4 saltos desde el switch y desde el panel.
        var trace = await tooltip.GetTraceAsync(swP1);
        Assert.Equal(TraceCompleteness.Complete, trace.Completeness);
        Assert.Equal(new[] { TraceHopKind.RackDevice, TraceHopKind.PatchPanel, TraceHopKind.WallOutlet, TraceHopKind.Endpoint }, trace.Hops.Select(h => h.Kind));
        Assert.Equal("SW-T-01 · Puerto 1", trace.Hops[0].Title);
        Assert.Equal("Roseta R-T-001", trace.Hops[2].Title);
        Assert.Equal("PC-T-001", trace.Hops[3].Title);
        Assert.Equal(TraceFormat.Hops(trace), TraceFormat.Hops(await tooltip.GetTraceAsync(ppP1)));
        Assert.Equal(PortLinkState.Up, (await PortStateAsync(fx, swP1)));

        // 6. Liberar el puerto del switch → Free; el panel queda con roseta + equipo pero sin latiguillo.
        var freed = await commands.FreePortAsync(swP1);
        Assert.True(freed.Succeeded, freed.ErrorMessage);
        Assert.Equal(1, freed.Value);
        var free = await tooltip.GetTraceAsync(swP1);
        Assert.Equal(TraceCompleteness.Free, free.Completeness);
        Assert.Single(free.Hops);
        Assert.Equal(TraceCompleteness.MissingPatchCord, (await tooltip.GetTraceAsync(ppP1)).Completeness);
        Assert.Equal(PortLinkState.Free, await PortStateAsync(fx, swP1));
        Assert.Equal(0, (await commands.FreePortAsync(swP1)).Value); // ya estaba libre

        // 7. Liberar la cara trasera del panel → la roseta pierde su puerto.
        var freedBack = await commands.FreePortAsync(ppP1, RackFace.Back);
        Assert.Equal(1, freedBack.Value);
        Assert.Equal(TraceCompleteness.Free, (await tooltip.GetTraceAsync(ppP1)).Completeness);

        // 8. Borrados.
        Assert.True((await commands.DeleteEndpointAsync(pc.Value.Id)).Succeeded);
        Assert.True((await commands.DeleteOutletAsync(outlet.Value.Id)).Succeeded);
        var inUse = await commands.DeleteRackAsync(rackId);
        Assert.False(inUse.Succeeded);
        Assert.Equal(CommandErrorCode.InUse, inUse.ErrorCode);
        Assert.True((await commands.DeleteRackAsync(rackId, cascade: true)).Succeeded);
        Assert.Equal(0, await CountAsync(fx, db => db.Racks));
        Assert.Equal(0, await CountAsync(fx, db => db.Ports));
    }

    [Fact]
    public async Task InvalidCommand_Rj45ToSfp_FailsWithoutWritingToSqlite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        var graph = fx.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>();
        var connectionsBefore = await CountAsync(fx, db => db.Connections);
        var activityBefore = await CountAsync(fx, db => db.ActivityEntries);
        var version = graph.Version;

        var result = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("SW-Core-01", 52), await fx.PortAsync("PP-02", 23));

        Assert.False(result.Succeeded);
        Assert.Equal(TopologyRuleCode.IncompatiblePortTypes, result.ErrorCode);
        Assert.Null(result.Value);
        Assert.Equal(connectionsBefore, await CountAsync(fx, db => db.Connections));
        Assert.Equal(activityBefore, await CountAsync(fx, db => db.ActivityEntries));
        Assert.Equal(version, graph.Version);

        var loop = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("PP-02", 23), await fx.PortAsync("PP-02", 24));
        Assert.False(loop.Succeeded);
        Assert.Equal(TopologyRuleCode.PatchPanelLoop, loop.ErrorCode);

        var occupied = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("SW-Core-01", 29), await fx.PortAsync("PP-01", 14));
        Assert.False(occupied.Succeeded);
        Assert.Equal(TopologyRuleCode.PortSideAlreadyOccupied, occupied.ErrorCode);
        Assert.Equal(connectionsBefore, await CountAsync(fx, db => db.Connections));
    }

    [Fact]
    public async Task CommandsWithWarnings_PoeAndDuplicateIp_SucceedWithWarnings()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();

        // IP duplicada (normalizada) con un equipo final de la semilla.
        var dupIp = await commands.CreateEndpointAsync(new EndpointDraft("PC-DUP-IP", EndpointKind.Pc, " 10.1.20.14 "));
        Assert.True(dupIp.Succeeded, dupIp.ErrorMessage);
        Assert.Contains(dupIp.Warnings, w => w.Code == TopologyRuleCode.DuplicateIpAddress);
        Assert.NotNull(dupIp.WarningMessage);
        Assert.NotNull(await FindEndpointAsync(fx, "PC-DUP-IP"));

        // MAC duplicada en otro formato.
        string seedMac;
        await using (var db = fx.CreateDbContext()) seedMac = (await db.Endpoints.FirstAsync(e => e.Mac != null)).Mac!;
        var dupMac = await commands.CreateEndpointAsync(new EndpointDraft("PC-DUP-MAC", EndpointKind.Pc, Mac: seedMac.Replace(':', '-').ToLowerInvariant()));
        Assert.True(dupMac.Succeeded, dupMac.ErrorMessage);
        Assert.Contains(dupMac.Warnings, w => w.Code == TopologyRuleCode.DuplicateMacAddress);

        // PoE: cámara (PoE) detrás de PP-02 p24 (sin roseta en la semilla) → R-POE-01, latiguillo desde SW-Core-02 (sin PoE).
        var outlet = await commands.CreateOutletAsync(new OutletDraft("R-POE-01", "Pasillo"));
        var cam = await commands.CreateEndpointAsync(new EndpointDraft("CAM-POE-01", EndpointKind.IpCamera, "10.1.30.200", PoeDrawWatts: 8), outlet.Value!.Id);
        Assert.True(cam.Succeeded, cam.ErrorMessage);
        var wired = await commands.ConnectPatchPanelToOutletAsync(await fx.PortAsync("PP-02", 24), outlet.Value.Id);
        Assert.True(wired.Succeeded, wired.ErrorMessage);

        var poe = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("SW-Core-02", 40), await fx.PortAsync("PP-02", 24));
        Assert.True(poe.Succeeded, poe.ErrorMessage);
        Assert.Contains(poe.Warnings, w => w.Code == TopologyRuleCode.PoeUnsupported);
        Assert.Empty(poe.Errors);
        Assert.Equal(TraceCompleteness.Complete, (await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await fx.PortAsync("SW-Core-02", 40))).Completeness);
    }

    [Fact]
    public async Task UpdateAndMoveDevice_RespectExcludeDeviceIdAndOverlap()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<IInfrastructureCommandService>();
        DeviceId sw;
        await using (var db = fx.CreateDbContext()) sw = new DeviceId(await db.Devices.Where(d => d.Name == "SW-Core-01").Select(d => d.Id).SingleAsync());

        Assert.True((await commands.MoveDeviceAsync(sw, 38)).Succeeded); // misma posición: no choca consigo mismo
        var clash = await commands.MoveDeviceAsync(sw, 37);              // SW-Core-02
        Assert.False(clash.Succeeded);
        Assert.Equal(TopologyRuleCode.RackUOverlap, clash.ErrorCode);
        var moved = await commands.MoveDeviceAsync(sw, 10);
        Assert.True(moved.Succeeded, moved.ErrorMessage);
        Assert.Equal(10, moved.Value!.PositionU);

        // Las trazas siguen intactas tras mover.
        Assert.Equal(TraceCompleteness.Complete, (await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await fx.PortAsync("SW-Core-01", 14))).Completeness);
    }

    // =====================================================================================================
    // Round-trip JSON
    // =====================================================================================================

    [Fact]
    public async Task JsonRoundTrip_ExportClearImportReplaceAll_ReproducesInfrastructureAndEightTraces()
    {
        await using var source = await SqliteTestFixture.CreateAsync();
        var json = await source.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();
        var sourceTraces = await EightTracesAsync(source);
        var sourceCounts = await InfraCountsAsync(source);

        // Base vacía (solo migrada): equivalente a «borrar la BD».
        await using var target = await SqliteTestFixture.CreateAsync(seed: false);
        var port = target.Get<IInfrastructureJsonPortService>();
        var preview = await port.PreviewImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);

        Assert.True(preview.CanImport, string.Join("; ", preview.FormatErrors.Concat(preview.Validation.Errors.Select(e => e.Message))));
        Assert.Empty(preview.FormatErrors);
        Assert.Equal(InfrastructurePackageVersion, preview.SchemaVersion);
        Assert.Equal(InfrastructureExportScope.FullInfrastructure, preview.Scope);
        Assert.Equal(sourceCounts.Racks, preview.RacksToCreate);
        Assert.Equal(sourceCounts.Devices, preview.DevicesToCreate);
        Assert.Equal(sourceCounts.Ports, preview.PortsToCreate);
        Assert.Equal(sourceCounts.Outlets, preview.OutletsToCreate);
        Assert.Equal(sourceCounts.Endpoints, preview.EndpointsToCreate);
        Assert.Equal(sourceCounts.Connections, preview.ConnectionsToCreate);
        Assert.Equal(0, preview.RacksToOverwrite + preview.DevicesToOverwrite + preview.PortsToOverwrite);
        Assert.Equal(0, preview.TotalToDelete);
        Assert.Equal(0, await CountAsync(target, db => db.Racks)); // la vista previa no escribe

        var graphVersion = target.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>().Version;
        var applied = await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(applied.Succeeded, applied.ErrorMessage);
        Assert.True(target.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>().Version > graphVersion);

        Assert.Equal(sourceCounts, await InfraCountsAsync(target));
        var reexported = await port.ExportAllToJsonAsync();
        Assert.Equal(Normalize(json), Normalize(reexported));
        Assert.Equal(sourceTraces, await EightTracesAsync(target));

        // Paridad de todas las trazas de los racks.
        foreach (var rack in await source.Get<IRackQueryService>().GetRacksAsync())
        {
            var a = await source.Get<IPortTraceTooltipService>().GetTracesForRackAsync(rack.Id);
            var b = await target.Get<IPortTraceTooltipService>().GetTracesForRackAsync(rack.Id);
            Assert.Equal(a.OrderBy(kv => kv.Key.Value).Select(kv => TraceFormat.Full(kv.Value)), b.OrderBy(kv => kv.Key.Value).Select(kv => TraceFormat.Full(kv.Value)));
        }
    }

    [Fact]
    public async Task JsonRoundTrip_ReplaceAllOnModifiedDatabase_RestoresOriginal()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var commands = fx.Get<IInfrastructureCommandService>();
        var json = await port.ExportAllToJsonAsync();
        var traces = await EightTracesAsync(fx);

        // Vaciar la infraestructura: borrar los racks en cascada y crear otro.
        foreach (var rack in await fx.Get<IRackQueryService>().GetRacksAsync())
            Assert.True((await commands.DeleteRackAsync(rack.Id, cascade: true)).Succeeded);
        Assert.True((await commands.CreateRackAsync(new CreateRackCommand("RACK-BASURA", "Temporal", 10))).Succeeded);
        Assert.Equal(TraceCompleteness.Free, (await fx.Get<IPortTraceTooltipService>().GetTraceAsync(await SeedPortIdAsync(json, "SW-Core-01", 14))).Completeness);

        var preview = await port.PreviewImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(preview.CanImport);
        Assert.True(preview.TotalToDelete >= 1); // RACK-BASURA

        var applied = await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(applied.Succeeded, applied.ErrorMessage);
        Assert.Equal(Normalize(json), Normalize(await port.ExportAllToJsonAsync()));
        Assert.Equal(traces, await EightTracesAsync(fx));
        Assert.Equal(new[] { "RACK-CPD-01", "RACK-P1-01" }, (await fx.Get<IRackQueryService>().GetRacksAsync()).Select(r => r.Name));
    }

    [Fact]
    public async Task ExportSingleRack_ContainsOnlyThatRackAndReimportsAsOverwrite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var rackId = await fx.RackAsync("RACK-P1-01");

        var json = await port.ExportRackToJsonAsync(rackId.Value);
        var root = JsonNode.Parse(json)!;
        Assert.Equal("SingleRack", root["scope"]!.GetValue<string>());
        Assert.Equal(rackId.Value, root["sourceRackId"]!.GetValue<Guid>());
        var racks = root["racks"]!.AsArray();
        Assert.Single(racks);
        Assert.Equal("RACK-P1-01", racks[0]!["name"]!.GetValue<string>());
        var devices = root["devices"]!.AsArray();
        Assert.Equal(3, devices.Count);
        Assert.All(devices, d => Assert.Equal(rackId.Value, d!["rackId"]!.GetValue<Guid>()));
        var deviceIds = devices.Select(d => d!["id"]!.GetValue<Guid>()).ToHashSet();
        Assert.All(root["ports"]!.AsArray(), p => Assert.Contains(p!["deviceId"]!.GetValue<Guid>(), deviceIds));
        Assert.Equal(20, root["outlets"]!.AsArray().Count); // rosetas de PP-P1-01

        var preview = await port.PreviewImportFromJsonAsync(json);
        Assert.True(preview.CanImport, string.Join("; ", preview.FormatErrors.Concat(preview.Validation.Errors.Select(e => e.Message))));
        Assert.Equal(InfrastructureExportScope.SingleRack, preview.Scope);
        Assert.Equal("RACK-P1-01", preview.SourceRackName);
        Assert.Equal(0, preview.RacksToCreate);
        Assert.Equal(1, preview.RacksToOverwrite);
        Assert.Equal(3, preview.DevicesToOverwrite);

        var applied = await port.ApplyImportFromJsonAsync(json);
        Assert.True(applied.Succeeded, applied.ErrorMessage);
        Assert.Equal(2, (await fx.Get<IRackQueryService>().GetRacksAsync()).Count);
    }

    [Fact]
    public async Task Import_FutureSchemaVersion_IsRejected()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var root = JsonNode.Parse(await port.ExportAllToJsonAsync())!;
        root["schemaVersion"] = InfrastructurePackageVersion + 1;
        var json = root.ToJsonString();

        var preview = await port.PreviewImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.False(preview.CanImport);
        Assert.Contains(preview.FormatErrors, e => e.Contains("versión de esquema", StringComparison.OrdinalIgnoreCase));

        var before = await InfraCountsAsync(fx);
        var applied = await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.False(applied.Succeeded);
        Assert.NotNull(applied.ErrorMessage);
        Assert.Equal(before, await InfraCountsAsync(fx));

        var garbage = await port.PreviewImportFromJsonAsync("{ esto no es json");
        Assert.False(garbage.CanImport);
        Assert.NotEmpty(garbage.FormatErrors);
    }

    [Fact]
    public async Task Import_RackUOverlap_IsRejectedWithoutChanges()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var root = JsonNode.Parse(await port.ExportAllToJsonAsync())!;
        var sw2 = root["devices"]!.AsArray().Single(d => d!["name"]!.GetValue<string>() == "SW-Core-02")!;
        sw2["positionU"] = 38; // encima de SW-Core-01
        var json = root.ToJsonString();

        var preview = await port.PreviewImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.False(preview.CanImport);
        Assert.True(preview.Validation.Contains(TopologyRuleCode.RackUOverlap));

        var before = await InfraCountsAsync(fx);
        var applied = await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.False(applied.Succeeded);
        Assert.Equal(before, await InfraCountsAsync(fx));
        await using var db = fx.CreateDbContext();
        Assert.Equal(37, await db.Devices.Where(d => d.Name == "SW-Core-02").Select(d => d.PositionU).SingleAsync());
    }

    [Fact]
    public async Task Import_PatchPanelLoop_IsRejectedWithoutChanges()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var root = JsonNode.Parse(await port.ExportAllToJsonAsync())!;
        var connections = root["connections"]!.AsArray();
        var template = connections.First(c => c!["kind"]!.GetValue<string>() == "PatchCable")!;

        // PP-02 p23 ↔ PP-03 p41 y PP-02 p24 ↔ PP-03 p42: dos latiguillos panel-panel = bucle.
        foreach (var (a, b) in new[] { (("PP-02", 23), ("PP-03", 41)), (("PP-02", 24), ("PP-03", 42)) })
        {
            var clone = template.DeepClone();
            clone["id"] = Guid.NewGuid();
            clone["fromPortId"] = (await fx.PortAsync(a.Item1, a.Item2)).Value;
            clone["toPortId"] = (await fx.PortAsync(b.Item1, b.Item2)).Value;
            clone["label"] = "bucle";
            connections.Add(clone);
        }
        var json = root.ToJsonString();

        var preview = await port.PreviewImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.False(preview.CanImport);
        Assert.True(preview.Validation.Contains(TopologyRuleCode.PatchPanelLoop));

        var before = await InfraCountsAsync(fx);
        Assert.False((await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll)).Succeeded);
        Assert.Equal(before, await InfraCountsAsync(fx));
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private const int InfrastructurePackageVersion = InfrastructureExportPackage.CurrentSchemaVersion;

    private sealed record InfraCounts(int Racks, int Devices, int Ports, int Outlets, int Endpoints, int Connections);

    private static async Task<InfraCounts> InfraCountsAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return new InfraCounts(
            await db.Racks.CountAsync(), await db.Devices.CountAsync(), await db.Ports.CountAsync(),
            await db.Outlets.CountAsync(), await db.Endpoints.CountAsync(), await db.Connections.CountAsync());
    }

    private static async Task<int> CountAsync<T>(SqliteTestFixture fx, Func<RackPulse.Data.Persistence.RackPulseDbContext, IQueryable<T>> set)
    {
        await using var db = fx.CreateDbContext();
        return await set(db).CountAsync();
    }

    private static async Task<PortLinkState> PortStateAsync(SqliteTestFixture fx, PortId id)
    {
        await using var db = fx.CreateDbContext();
        return await db.Ports.Where(p => p.Id == id.Value).Select(p => p.State).SingleAsync();
    }

    private static async Task<EndpointEntity?> FindEndpointAsync(SqliteTestFixture fx, string name)
    {
        await using var db = fx.CreateDbContext();
        return await db.Endpoints.AsNoTracking().FirstOrDefaultAsync(e => e.Name == name);
    }

    private static async Task<string[]> EightTracesAsync(SqliteTestFixture fx)
    {
        var tooltip = fx.Get<IPortTraceTooltipService>();
        var result = new List<string>();
        foreach (var (device, number) in EightTracePorts)
            result.Add(TraceFormat.Full(await tooltip.GetTraceAsync(await fx.PortAsync(device, number))));
        return result.ToArray();
    }

    /// <summary>Id del puerto frontal en un JSON exportado (útil cuando la base ya no lo tiene).</summary>
    private static Task<PortId> SeedPortIdAsync(string json, string device, int number)
    {
        var root = JsonNode.Parse(json)!;
        var deviceId = root["devices"]!.AsArray().Single(d => d!["name"]!.GetValue<string>() == device)!["id"]!.GetValue<Guid>();
        var portId = root["ports"]!.AsArray().Single(p => p!["deviceId"]!.GetValue<Guid>() == deviceId
            && p["number"]!.GetValue<int>() == number && p["face"]!.GetValue<string>() == "Front")!["id"]!.GetValue<Guid>();
        return Task.FromResult(new PortId(portId));
    }

    /// <summary>JSON sin la marca de tiempo de exportación.</summary>
    private static string Normalize(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        root.Remove("exportedAtUtc");
        return root.ToJsonString();
    }
}
