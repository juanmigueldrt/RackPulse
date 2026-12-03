using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;
using RackPulse.App.Views.Settings;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-254 · Cabeceras visibles: en las vistas principales hay un «Exportar» (<see cref="DropDownButton"/> con
/// <see cref="MenuFlyout"/> no vacío), un botón de creación donde aplica y «Guardar» + estado en las vistas editables.
/// Solo lectura (no muta la BD de verificación) y con captura en el tema activo.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private sealed record HeaderSpec(string Slug, string Page, bool NeedCreate, bool NeedSave, string[] SaveNames, bool UseParam);

    private static readonly HeaderSpec[] Orc254Specs =
    {
        new("projects", PageKeys.Projects, true, false, Array.Empty<string>(), false),
        new("racks", PageKeys.Racks, true, false, Array.Empty<string>(), false),
        new("rack-detail", PageKeys.RackDetail, false, false, Array.Empty<string>(), true),
        new("rack-editor", PageKeys.RackEditor, false, true, new[] { "SaveButton" }, true),
        new("floor-plan-editor", PageKeys.FloorPlanEditor, false, true, new[] { "SavePlanButton" }, true),
        new("sites-map", PageKeys.Sites, false, false, Array.Empty<string>(), false),
        new("resources", PageKeys.Resources, false, false, Array.Empty<string>(), false),
        new("device-library", PageKeys.Library, true, false, Array.Empty<string>(), false),
        new("networks", PageKeys.Networks, true, false, Array.Empty<string>(), false),
        new("organizations", PageKeys.Organizations, true, false, Array.Empty<string>(), false),
        new("users", PageKeys.Users, true, false, Array.Empty<string>(), false),
        new("settings", PageKeys.Settings, false, true, new[] { "HeaderSaveButton" }, false),
    };

    private async Task RunOrc254ChecksAsync(string themeSlug, object? rackParam)
    {
        foreach (var spec in Orc254Specs)
        {
            await UiCheckAsync($"ui-orc254-{spec.Slug}-{themeSlug}", $"ORC-254 · {spec.Slug}: Exportar / Crear / Guardar en cabecera ({themeSlug})",
                spec.Page, spec.UseParam ? rackParam : null, 1500, _ => CheckOrc254Async(spec));
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc254Async(HeaderSpec spec)
    {
        var page = await CurrentPageAsync<Page>();
        var exports = Descendants<DropDownButton>(page).Where(d => d.Flyout is MenuFlyout { Items.Count: > 0 }).ToList();
        var primary = new[] { "RpPrimaryButtonStyle", "AccentButtonStyle" }
            .Select(k => Application.Current.Resources[k] as Style).Where(s => s is not null).ToList();
        var create = Descendants<Button>(page).Any(b => b.Style is { } st && primary.Contains(st));
        var save = spec.SaveNames.Length == 0 || spec.SaveNames.All(n => page.FindName(n) is not null);
        var result = new Dictionary<string, object?>
        {
            ["exportDropDowns"] = exports.Count,
            ["exportItems"] = exports.Sum(d => ((MenuFlyout)d.Flyout).Items.Count),
            ["createButton"] = create,
            ["saveControls"] = save,
        };
        if (page is SettingsPage)
        {
            result["stateText"] = (page.FindName("SavedStateText") as TextBlock)?.Text;
        }

        result["pass"] = exports.Count > 0 && (!spec.NeedCreate || create) && (!spec.NeedSave || save);
        return result;
    }

    /// <summary>Descendientes de un tipo en el árbol visual.</summary>
    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }
}
