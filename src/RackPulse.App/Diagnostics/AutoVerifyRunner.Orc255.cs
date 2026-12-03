using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-255 · Paridad CRUD: el menú «⋮» de la primera fila/tarjeta de cada familia abre un menú con varias acciones
/// (Editar, Exportar, Eliminar…). Solo se abre y se cierra el menú: no se ejecuta ninguna acción ni se muta la BD.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private static readonly (string Slug, string Page)[] Orc255Pages =
    {
        ("racks", PageKeys.Racks),
        ("library", PageKeys.Library),
        ("networks", PageKeys.Networks),
        ("wlan", PageKeys.Wlan),
        ("organizations", PageKeys.Organizations),
        ("users", PageKeys.Users),
        ("projects", PageKeys.Projects),
    };

    private async Task RunOrc255ChecksAsync(string themeSlug)
    {
        foreach (var (slug, pageKey) in Orc255Pages)
        {
            await UiCheckAsync($"ui-orc255-{slug}-{themeSlug}", $"ORC-255 · {slug}: menú ⋮ con Editar / Exportar / Eliminar ({themeSlug})", pageKey, null, 1500,
                _ => CheckOrc255MenuAsync());
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc255MenuAsync()
    {
        var page = await CurrentPageAsync<Page>();
        var result = new Dictionary<string, object?>();
        var more = Descendants<Button>(page).FirstOrDefault(b => b.IsEnabled && b.Content is Viewbox { Child: FontIcon { Glyph: "" } });
        if (more is null)
        {
            result["reason"] = "Sin botón ⋮ (¿lista vacía?)";
            result["pass"] = false;
            return result;
        }

        if (new ButtonAutomationPeer(more).GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
        {
            invoke.Invoke();
        }

        await DelayAsync(500);
        var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot);
        var items = popups.SelectMany(p => p.Child is DependencyObject child ? Descendants<MenuFlyoutItemBase>(child) : Enumerable.Empty<MenuFlyoutItemBase>()).ToList();
        var texts = items.OfType<MenuFlyoutItem>().Select(i => i.Text).ToList();
        var subTexts = items.OfType<MenuFlyoutSubItem>().Select(i => i.Text).ToList();
        result["menuItems"] = texts.Concat(subTexts).ToList();
        result["pass"] = texts.Count + subTexts.Count >= 3;
        foreach (var popup in popups)
        {
            popup.IsOpen = false;
        }

        await DelayAsync(200);
        return result;
    }
}
