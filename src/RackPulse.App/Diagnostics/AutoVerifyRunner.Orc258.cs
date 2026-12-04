using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Views.Networks;
using RackPulse.Contracts;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Core.Discovery;
using RackPulse.Core.Snmp;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Snmp;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// Transporte SNMP simulado para AutoVerify (ORC-258): nunca abre un socket; todo equipo «no responde». Solo se registra con
/// RACKPULSE_AUTO_VERIFY + RACKPULSE_PERF (base <c>rackpulse-perf.db</c>).
/// </summary>
internal sealed class SimulatedSnmpTransport : ISnmpTransport
{
    public Task<ReadOnlyMemory<byte>> SendAsync(IPEndPoint endpoint, ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken ct)
        => throw new TimeoutException("Transporte SNMP simulado (AutoVerify).");
}

/// <summary>
/// ORC-258 · Importación SNMP + LLDP: perfiles con <c>PasswordBox</c> (sin community visible), IP de gestión en la edición de
/// equipo, filtro por origen y badges SNMP en la página de propuestas y ningún <c>ContentDialog</c> espontáneo. Las propuestas
/// <c>VlanMismatch</c> y <c>NewLink</c> se siembran solo en la base de rendimiento y se retiran al terminar.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private const string Orc258FingerprintPrefix = "snmp|autoverify|";
    private const string Orc258ProfileName = "AutoVerify SNMP";

    private async Task RunOrc258ChecksAsync(string themeSlug)
    {
        var perf = string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_PERF"), "1", StringComparison.Ordinal);
        if (perf)
        {
            await SeedOrc258Async();
            // La semilla escribe directo en la base (sin ProposalsChanged): el indicador del menú se refresca a mano.
            if (FindDescendant<Views.ShellPage>(_window.Content, _ => true) is { } shell)
            {
                await shell.RefreshDiscoveryBadgeAsync();
            }
        }

        try
        {
            await UiCheckAsync($"ui-orc258-networks-{themeSlug}", $"ORC-258 · Redes: perfiles SNMP e importación ({themeSlug})", PageKeys.Networks, null, 1000,
                _ => CheckOrc258NetworksAsync());
            await UiCheckAsync($"ui-orc258-snmp-{themeSlug}", $"ORC-258 · Propuestas SNMP: filtro por origen y badges ({themeSlug})", PageKeys.DiscoveryProposals, null, 1500,
                _ => CheckOrc258ProposalsAsync(perf));
        }
        finally
        {
            if (perf)
            {
                await CleanupOrc258Async();
            }
        }
    }

    private async Task SeedOrc258Async()
    {
        var factory = App.Services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>();
        var protector = App.Services.GetRequiredService<ISecretProtector>();
        var scope = await OrganizationScope.ResolveAsync(App.Services.GetService<IActiveOrganizationContext>());
        await using var db = await factory.CreateDbContextAsync();

        var profile = await db.SnmpProfiles.FirstOrDefaultAsync(p => p.OrganizationId == scope.Id && p.Name == Orc258ProfileName);
        if (profile is null)
        {
            profile = new SnmpProfileEntity
            {
                Id = Guid.NewGuid(),
                OrganizationId = scope.Id,
                Name = Orc258ProfileName,
                CommunityProtected = protector.Protect("autoverify-community"),
            };
            db.SnmpProfiles.Add(profile);
        }

        var device = await db.Devices.Where(d => d.Name == "SW-Core-01").FirstOrDefaultAsync();
        if (device is not null && string.IsNullOrEmpty(device.ManagementIp))
        {
            device.ManagementIp = "10.9.9.1";
            device.SnmpProfileId = profile.Id;
        }

        await CleanupProposalsAsync(db);
        var now = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid();
        db.DiscoveryScanRuns.Add(new DiscoveryScanRunEntity
        {
            Id = runId, OrganizationId = scope.Id, Source = DiscoverySource.Snmp, Target = "AutoVerify", StartedAt = now, FinishedAt = now,
            Status = DiscoveryRunStatus.Completed, HostsPlanned = 1, HostsResponded = 1, StartedBy = "AutoVerify",
        });
        string Payload(int? vlan) => JsonSerializer.Serialize(new SnmpProposalPayload(SnmpProposalPayload.CurrentVersion,
            device?.Id ?? Guid.NewGuid(), Guid.NewGuid(), "Gi1/0/3", null, null, null, "SW-Acceso-02", vlan, null, null));
        db.DiscoveryProposals.Add(new DiscoveryProposalEntity
        {
            Id = Guid.NewGuid(), ScanRunId = runId, OrganizationId = scope.Id, Kind = DiscoveryProposalKind.VlanMismatch, Status = DiscoveryProposalStatus.Pending,
            Fingerprint = Orc258FingerprintPrefix + "vlan", Ip = "10.9.9.1", Detail = "SW-Core-01 Gi1/0/3: VLAN sin documentar (observada 20)",
            PayloadJson = Payload(20), FirstSeenAt = now, LastSeenAt = now,
        });
        db.DiscoveryProposals.Add(new DiscoveryProposalEntity
        {
            Id = Guid.NewGuid(), ScanRunId = runId, OrganizationId = scope.Id, Kind = DiscoveryProposalKind.NewLink, Status = DiscoveryProposalStatus.Pending,
            Fingerprint = Orc258FingerprintPrefix + "link", Ip = "10.9.9.1", Detail = "Enlace observado SW-Core-01 Gi1/0/1 ↔ SW-Acceso-02 Gi1/0/48 sin documentar",
            PayloadJson = Payload(null), FirstSeenAt = now, LastSeenAt = now,
        });
        await db.SaveChangesAsync();
    }

    private static async Task CleanupProposalsAsync(RackPulseDbContext db)
    {
        var old = await db.DiscoveryProposals.Where(p => p.Fingerprint.StartsWith(Orc258FingerprintPrefix)).ToListAsync();
        var runIds = old.Select(p => p.ScanRunId).Distinct().ToList();
        db.DiscoveryProposals.RemoveRange(old);
        db.DiscoveryScanRuns.RemoveRange(await db.DiscoveryScanRuns.Where(r => runIds.Contains(r.Id)).ToListAsync());
        await db.SaveChangesAsync();
    }

    private async Task CleanupOrc258Async()
    {
        await using var db = await App.Services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContextAsync();
        await CleanupProposalsAsync(db);
        // Que el indicador del menú vuelva a reflejar solo las propuestas reales.
        if (FindDescendant<Views.ShellPage>(_window.Content, _ => true) is { } shell)
        {
            await shell.RefreshDiscoveryBadgeAsync();
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc258NetworksAsync()
    {
        var page = await CurrentPageAsync<NetworksPage>();
        var profilesButton = FindDescendant<Button>(page, b => b.Name == "SnmpProfilesButton");
        var importButton = FindDescendant<Button>(page, b => b.Name == "ImportSnmpButton");
        var service = App.Services.GetRequiredService<ISnmpTopologyImportService>();

        // Se instancia el diálogo (sin mostrarlo: nada modal) para comprobar el XAML real y que la community no es visible.
        var dialog = new SnmpProfilesDialog(service, page.ActualTheme);
        // El diálogo no está en el árbol visual: FindName resuelve los elementos con nombre del XAML ya cargado.
        var passwordBox = dialog.FindName("CommunityBox") as PasswordBox;
        var communityEmpty = passwordBox is not null && passwordBox.Password.Length == 0;
        var textBoxLeak = (dialog.FindName("NameBox") as TextBox)?.Text.Contains("autoverify-community", StringComparison.Ordinal) == true;

        // Edición de equipo: campo IP de gestión (se instancia, no se muestra).
        var racks = await App.Services.GetRequiredService<IRackQueryService>().GetRacksAsync();
        bool hasManagementIp = false;
        string? ipText = null;
        foreach (var summary in racks)
        {
            var detail = await App.Services.GetRequiredService<IRackQueryService>().GetRackAsync(summary.Id);
            var device = detail?.Devices.FirstOrDefault(d => d.Name == "SW-Core-01");
            if (detail is null || device is null)
            {
                continue;
            }

            var edit = new DeviceEditDialog(App.Services.GetRequiredService<RackPulse.Contracts.Commands.IRackCommandService>(), null, racks, detail, device, page.ActualTheme);
            var box = edit.FindName("ManagementIpBox") as TextBox;
            hasManagementIp = box is not null && edit.FindName("SnmpProfileCombo") is ComboBox;
            ipText = box?.Text;
            break;
        }

        var result = new Dictionary<string, object?>
        {
            ["profilesButton"] = profilesButton is not null,
            ["importButton"] = importButton is not null,
            ["passwordBox"] = passwordBox is not null,
            ["communityEmpty"] = communityEmpty,
            ["communityLeakedInTextBox"] = textBoxLeak,
            ["managementIpField"] = hasManagementIp,
            ["managementIpText"] = ipText,
            ["modalOpen"] = OpenContentDialogs(page) > 0,
        };
        result["pass"] = profilesButton is not null && importButton is not null && passwordBox is not null && communityEmpty && !textBoxLeak
            && hasManagementIp && Equals(result["modalOpen"], false);
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc258ProposalsAsync(bool perf)
    {
        var page = await CurrentPageAsync<DiscoveryProposalsPage>();
        var vm = page.ViewModel;
        await WaitUntilAsync(() => vm.Rows.Count > 0, 8000);
        var allRows = vm.Rows.Count;

        vm.SourceFilterIndex = 2; // SNMP · LLDP
        await WaitUntilAsync(() => vm.Rows.All(r => r.IsSnmp), 4000);
        await DelayAsync(300);
        var snmpRows = vm.Rows.ToList();
        var badgeStyle = (Style)Application.Current.Resources["DsBadgeBorderStyle"];
        var visibleBadges = Descendants<Border>(page).Count(b => ReferenceEquals(b.Style, badgeStyle) && b.Visibility == Visibility.Visible);

        vm.SourceFilterIndex = 1; // ARP · Ping
        await DelayAsync(300);
        var arpRows = vm.Rows.Count;
        var arpOnly = vm.Rows.All(r => !r.IsSnmp);

        vm.SourceFilterIndex = 2;
        await DelayAsync(300);
        var result = new Dictionary<string, object?>
        {
            ["allRows"] = allRows,
            ["snmpRows"] = snmpRows.Count,
            ["snmpBadges"] = visibleBadges,
            ["arpRows"] = arpRows,
            ["acceptable"] = snmpRows.Count(r => r.CanAccept),
            ["contentDialogsOpen"] = OpenContentDialogs(page),
        };
        var expectedSnmp = perf ? 2 : snmpRows.Count;
        result["pass"] = snmpRows.Count == expectedSnmp && visibleBadges >= snmpRows.Count && snmpRows.All(r => (r.BadgeSuccess ? 1 : 0) + (r.BadgeCaution ? 1 : 0) + (r.BadgeAttention ? 1 : 0) == 1) && arpOnly
            && (!perf || (snmpRows.All(r => r.CanAccept) && snmpRows.Any(r => r.Proposal.Kind == DiscoveryProposalKind.VlanMismatch)
                && snmpRows.Any(r => r.Proposal.Kind == DiscoveryProposalKind.NewLink)))
            && Equals(result["contentDialogsOpen"], 0);
        return result;
    }
}
