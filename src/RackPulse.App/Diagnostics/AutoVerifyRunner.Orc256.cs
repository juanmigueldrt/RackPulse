using RackPulse.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Views.Help;
using RackPulse.Contracts;
using RackPulse.Core.Diagnostics;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-256 · «v0.2 · M2» fuera del menú lateral: el <c>PaneFooter</c> del shell no contiene textos de versión y la
/// página Ayuda (capturas Oscuro y Claro) muestra la versión del ensamblado.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private Task RunOrc256ChecksAsync(string shot)
        => UiCheckAsync(shot, $"ORC-256 · Ayuda y versiones · {_theme.CurrentTheme}", PageKeys.Help, null, 800, CheckOrc256Async);

    private async Task<Dictionary<string, object?>> CheckOrc256Async(Func<Task> capture)
    {
        _ = capture;
        var page = await CurrentPageAsync<HelpPage>();
        var expected = AppVersionInfo.FromAssembly(typeof(App).Assembly).Version;
        var nav = FindDescendant<NavigationView>(_window.Content, n => n.Name == "NavView");
        var footerText = nav?.PaneFooter is DependencyObject footer
            ? FindDescendant<TextBlock>(footer, t => t.Text.Contains("v0.", StringComparison.Ordinal) || t.Text.Contains("M2", StringComparison.Ordinal))
            : null;
        var helpItem = nav?.FooterMenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => Equals(i.Tag, PageKeys.Help));
        return new Dictionary<string, object?>
        {
            ["paneFooterHasVersionText"] = footerText is not null,
            ["helpMenuItem"] = helpItem is not null,
            ["displayedVersion"] = page.DisplayedVersion,
            ["expectedVersion"] = expected,
            ["pass"] = nav is not null && footerText is null && helpItem is not null && page.DisplayedVersion == expected,
        };
    }
}
