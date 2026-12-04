using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;
using RackPulse.App.Views.Networks;
using RackPulse.Contracts.Discovery;
using RackPulse.Core.Discovery;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// Sonda simulada para AutoVerify (ORC-257): nunca toca la red. Responde solo en tres IP de la VLAN «IoT VLAN» de la
/// semilla (10.2.0.241-243). Solo se registra con RACKPULSE_AUTO_VERIFY + RACKPULSE_PERF (base <c>rackpulse-perf.db</c>).
/// </summary>
internal sealed class SimulatedArpPingProbe : IArpPingProbe
{
    private static readonly Dictionary<string, string?> Alive = new()
    {
        ["10.2.0.241"] = "00:50:56:AB:CD:01",
        ["10.2.0.242"] = "B8:27:EB:AB:CD:02",
        ["10.2.0.243"] = null,
    };

    public Task<HostProbeResult> ProbeAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct)
        => Task.FromResult(Alive.TryGetValue(ip.ToString(), out var mac)
            ? new HostProbeResult(ip, true, mac, TimeSpan.FromMilliseconds(1))
            : new HostProbeResult(ip, false, null));
}

/// <summary>
/// ORC-257 · Descubrimiento ARP/ping: botón «Descubrir» en Redes, barrido simulado no modal, página de propuestas con
/// 3 filas y badges, <c>InfoBadge</c> «3» en el menú Redes y ningún <c>ContentDialog</c> abierto.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private async Task RunOrc257ChecksAsync(string themeSlug)
    {
        await UiCheckAsync($"ui-orc257-networks-{themeSlug}", $"ORC-257 · Redes: botón Descubrir y barrido simulado ({themeSlug})", PageKeys.Networks, null, 1200,
            _ => CheckOrc257NetworksAsync());
        await UiCheckAsync($"ui-orc257-proposals-{themeSlug}", $"ORC-257 · Propuestas de descubrimiento ({themeSlug})", PageKeys.DiscoveryProposals, null, 1500,
            _ => CheckOrc257ProposalsAsync());
    }

    private async Task<Dictionary<string, object?>> CheckOrc257NetworksAsync()
    {
        var page = await CurrentPageAsync<NetworksPage>();
        var vm = page.ViewModel;
        var button = FindDescendant<Button>(page, b => b.Name == "DiscoverButton");
        await WaitUntilAsync(() => vm.Networks.Count > 0, 8000);
        var service = App.Services.GetRequiredService<INetworkDiscoveryService>();
        var result = new Dictionary<string, object?> { ["discoverButton"] = button is not null };

        if (string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_PERF"), "1", StringComparison.Ordinal) && await service.CountPendingAsync() == 0)
        {
            vm.SelectedNetwork = vm.Networks.FirstOrDefault(r => r.Name == "IoT VLAN");
            if (vm.SelectedNetwork is not null)
            {
                await vm.DiscoverCommand.ExecuteAsync(vm.SelectedNetwork);
                await WaitUntilAsync(() => !vm.IsDiscovering && vm.ShowDiscoveryDone, 20000);
            }
        }

        result["doneInfoBar"] = vm.ShowDiscoveryDone;
        result["pending"] = await service.CountPendingAsync();
        result["modalOpen"] = OpenContentDialogs(page) > 0;
        result["pass"] = button is not null && Equals(result["modalOpen"], false) && (int)result["pending"]! == 3;
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc257ProposalsAsync()
    {
        var page = await CurrentPageAsync<DiscoveryProposalsPage>();
        var vm = page.ViewModel;
        await WaitUntilAsync(() => vm.Rows.Count > 0, 8000);

        var nav = FindDescendant<NavigationView>(_window.Content, n => n.Name == "NavView");
        var badge = nav?.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => Equals(i.Tag, PageKeys.Networks))?.InfoBadge;
        await WaitUntilAsync(() => badge is { Value: 3, Visibility: Visibility.Visible }, 8000);

        var badgeStyle = (Style)Application.Current.Resources["DsBadgeBorderStyle"];
        var visibleBadges = Descendants<Border>(page).Count(b => ReferenceEquals(b.Style, badgeStyle) && b.Visibility == Visibility.Visible);
        var result = new Dictionary<string, object?>
        {
            ["rows"] = vm.Rows.Count,
            ["kindBadges"] = visibleBadges,
            ["shellBadgeValue"] = badge?.Value,
            ["shellBadgeVisible"] = badge?.Visibility == Visibility.Visible,
            ["contentDialogsOpen"] = OpenContentDialogs(page),
        };
        result["pass"] = vm.Rows.Count == 3 && visibleBadges == 3 && badge is { Value: 3 } && Equals(result["shellBadgeVisible"], true)
            && Equals(result["contentDialogsOpen"], 0);
        return result;
    }

    private static int OpenContentDialogs(FrameworkElement page)
        => VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
            .Count(p => p.Child is ContentDialog || (p.Child is DependencyObject c && FindDescendant<ContentDialog>(c, _ => true) is not null));
}
