using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Search;
using RackPulse.App.Views.Networks;
using RackPulse.App.Views.Resources;
using RackPulse.Contracts;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Search;
using RackPulse.Data;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-259 · Etiquetas: columna «Etiquetas» y chips de filtro en Recursos (pestaña Dispositivos), <c>#demo</c> reduce las filas
/// de verdad, Ctrl+K con <c>#demo</c> devuelve equipos, locales y redes etiquetados, y Redes muestra los chips. Las etiquetas
/// <c>demo</c> y <c>otra</c> se siembran solo en la base de rendimiento (<c>rackpulse-perf.db</c>) y se retiran al terminar.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private const string Orc259Tag = "demo";
    private const string Orc259OtherTag = "otra";
    private const int Orc259DeviceCount = 3;
    private const int Orc259NetworkCount = 2;

    private async Task RunOrc259ChecksAsync(string themeSlug)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_PERF"), "1", StringComparison.Ordinal))
        {
            return; // nunca se siembra fuera de rackpulse-perf.db
        }

        await SeedOrc259Async();
        try
        {
            await UiCheckAsync($"ui-orc259-resources-{themeSlug}", $"ORC-259 · Recursos: columna Etiquetas, chips y filtro #demo ({themeSlug})", PageKeys.Resources, null, 1500,
                capture => CheckOrc259ResourcesAsync(capture));
            await UiCheckAsync($"ui-orc259-ctrlk-{themeSlug}", $"ORC-259 · Ctrl+K con #demo ({themeSlug})", PageKeys.Resources, null, 1200,
                capture => CheckOrc259CtrlKAsync(capture));
            await UiCheckAsync($"ui-orc259-networks-{themeSlug}", $"ORC-259 · Redes: chips de etiquetas y filtro ({themeSlug})", PageKeys.Networks, null, 1200,
                _ => CheckOrc259NetworksAsync());
        }
        finally
        {
            await CleanupOrc259Async();
        }
    }

    private async Task SeedOrc259Async()
    {
        var factory = App.Services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>();
        var scope = await OrganizationScope.ResolveAsync(App.Services.GetService<IActiveOrganizationContext>());
        await using var db = await factory.CreateDbContextAsync();
        await RemoveOrc259Async(db);

        var demo = new TagEntity { Id = Guid.NewGuid(), OrganizationId = scope.Id, Name = Orc259Tag, NormalizedName = Orc259Tag, ColorTokenKey = "RpLinkUpBrush", SortOrder = 900 };
        var other = new TagEntity { Id = Guid.NewGuid(), OrganizationId = scope.Id, Name = Orc259OtherTag, NormalizedName = Orc259OtherTag, ColorTokenKey = "RpPoeBrush", SortOrder = 901 };
        db.Tags.AddRange(demo, other);

        var devices = await db.Devices.ForOrganization(scope).OrderBy(d => d.Name).Take(Orc259DeviceCount).Select(d => d.Id).ToListAsync();
        foreach (var id in devices)
        {
            db.DeviceTags.Add(new DeviceTagEntity { TagId = demo.Id, DeviceId = id });
        }

        if (devices.Count > 0)
        {
            db.DeviceTags.Add(new DeviceTagEntity { TagId = other.Id, DeviceId = devices[0] });
        }

        var site = await db.Sites.ForOrganization(scope).OrderBy(s => s.Name).Select(s => s.Id).FirstOrDefaultAsync();
        if (site != Guid.Empty)
        {
            db.SiteTags.Add(new SiteTagEntity { TagId = demo.Id, SiteId = site });
        }

        foreach (var id in await db.Networks.OrderBy(n => n.SortOrder).Take(Orc259NetworkCount).Select(n => n.Id).ToListAsync())
        {
            db.NetworkTags.Add(new NetworkTagEntity { TagId = demo.Id, NetworkId = id });
        }

        await db.SaveChangesAsync();
        WorkspaceDataVersion.Bump(); // invalida la caché de Ctrl+K
    }

    private static async Task RemoveOrc259Async(RackPulseDbContext db)
    {
        // Las asignaciones caen en cascada con la etiqueta.
        db.Tags.RemoveRange(await db.Tags.Where(t => t.NormalizedName == Orc259Tag || t.NormalizedName == Orc259OtherTag).ToListAsync());
        await db.SaveChangesAsync();
    }

    private async Task CleanupOrc259Async()
    {
        await using var db = await App.Services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContextAsync();
        await RemoveOrc259Async(db);
        WorkspaceDataVersion.Bump();
    }

    private async Task<Dictionary<string, object?>> CheckOrc259ResourcesAsync(Func<Task> capture)
    {
        var page = await CurrentPageAsync<ResourcesPage>();
        var vm = page.ViewModel;
        vm.ActiveTab = ResourceTab.Devices;
        await WaitUntilAsync(() => vm.VisibleRows.Count > 0 && vm.TagChips.Count >= 2, 10000);
        await DelayAsync(400);
        var total = vm.VisibleRows.Count;
        var header = UiText.Get("Tags_ColumnHeader", "Tags_ColumnHeader");
        var hasColumn = Descendants<TextBlock>(page).Any(t => t.Text == header);
        var chips = vm.TagChips.Select(c => c.Name).ToArray();

        // El buscador acepta «#demo»: solo quedan los equipos etiquetados.
        vm.SearchQuery = $"#{Orc259Tag}";
        await DelayAsync(400);
        var viaQuery = vm.VisibleRows.Count;

        // Chip de filtro (AND) con el buscador vacío.
        vm.SearchQuery = string.Empty;
        var demoChip = vm.TagChips.FirstOrDefault(c => c.Name == Orc259Tag);
        if (demoChip is not null)
        {
            vm.SetTagSelected(demoChip, true);
        }

        await DelayAsync(500);
        var viaChip = vm.VisibleRows.Count;
        await capture();

        var other = vm.TagChips.FirstOrDefault(c => c.Name == Orc259OtherTag);
        if (other is not null)
        {
            vm.SetTagSelected(other, true); // demo AND otra
        }

        await DelayAsync(300);
        var both = vm.VisibleRows.Count;
        foreach (var chip in vm.TagChips)
        {
            vm.SetTagSelected(chip, false);
        }

        await DelayAsync(300);
        var restored = vm.VisibleRows.Count;

        var result = new Dictionary<string, object?>
        {
            ["total"] = total,
            ["tagsColumn"] = hasColumn,
            ["chips"] = string.Join(",", chips),
            ["rowsWithDemoQuery"] = viaQuery,
            ["rowsWithDemoChip"] = viaChip,
            ["rowsWithDemoAndOtra"] = both,
            ["rowsRestored"] = restored,
            ["contentDialogsOpen"] = OpenContentDialogs(page),
        };
        result["pass"] = hasColumn && chips.Contains(Orc259Tag) && chips.Contains(Orc259OtherTag)
            && viaQuery == Orc259DeviceCount && viaChip == Orc259DeviceCount && both == 1 && total > Orc259DeviceCount && restored == total
            && Equals(result["contentDialogsOpen"], 0);
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc259CtrlKAsync(Func<Task> capture)
    {
        var page = await CurrentPageAsync<ResourcesPage>();
        var window = (MainWindow)_window;
        var box = FindDescendant<AutoSuggestBox>(window.Content, b => b.Name == "GlobalSearchBox");
        window.ApplySearchText($"#{Orc259Tag}");
        await WaitUntilAsync(() => box?.ItemsSource is IReadOnlyList<GlobalSearchSuggestion> rows && rows.OfType<GlobalSearchResultSuggestion>().Any(), 8000);
        await DelayAsync(400);
        var shown = (box?.ItemsSource as IReadOnlyList<GlobalSearchSuggestion>)?.OfType<GlobalSearchResultSuggestion>().Select(r => r.Result).ToList() ?? new();
        await capture();

        var groups = await App.Services.GetRequiredService<IGlobalSearchService>().SearchAsync($"#{Orc259Tag}", 50);
        var categories = groups.Select(g => g.Category).ToArray();
        var devices = groups.FirstOrDefault(g => g.Category == GlobalSearchCategory.Device)?.Items.Count ?? 0;

        if (box is not null)
        {
            box.Text = string.Empty;
            box.ItemsSource = null;
            box.IsSuggestionListOpen = false;
        }

        var result = new Dictionary<string, object?>
        {
            ["boxFound"] = box is not null,
            ["shownResults"] = shown.Count,
            ["shownCategories"] = string.Join(",", shown.Select(r => r.Category).Distinct()),
            ["devices"] = devices,
            ["categories"] = string.Join(",", categories),
            ["contentDialogsOpen"] = OpenContentDialogs(page),
        };
        result["pass"] = box is not null && shown.Count > 0 && shown.All(r => r.Category is GlobalSearchCategory.Device or GlobalSearchCategory.Site or GlobalSearchCategory.Network)
            && devices == Orc259DeviceCount && categories.Contains(GlobalSearchCategory.Site) && categories.Contains(GlobalSearchCategory.Network)
            && Equals(result["contentDialogsOpen"], 0);
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc259NetworksAsync()
    {
        var page = await CurrentPageAsync<NetworksPage>();
        var vm = page.ViewModel;
        await WaitUntilAsync(() => vm.Networks.Count > 0 && vm.TagChips.Count > 0, 8000);
        await DelayAsync(400);
        var total = vm.Networks.Count;
        var tagged = vm.Networks.Count(r => r.HasTags);
        var pillStyle = (Style)Application.Current.Resources["DsPillBorderStyle"];
        var visibleChips = Descendants<Microsoft.UI.Xaml.Controls.Border>(page).Count(b => ReferenceEquals(b.Style, pillStyle) && b.Visibility == Visibility.Visible);

        vm.SearchQuery = $"#{Orc259Tag}";
        await DelayAsync(400);
        var filtered = vm.Networks.Count;
        vm.SearchQuery = string.Empty;
        await DelayAsync(300);

        var result = new Dictionary<string, object?>
        {
            ["total"] = total,
            ["tagged"] = tagged,
            ["visibleChips"] = visibleChips,
            ["filteredByDemo"] = filtered,
            ["filterChips"] = vm.TagChips.Count,
            ["contentDialogsOpen"] = OpenContentDialogs(page),
        };
        result["pass"] = tagged == Orc259NetworkCount && visibleChips >= Orc259NetworkCount && filtered == Orc259NetworkCount && total > filtered
            && vm.TagChips.Count >= 1 && Equals(result["contentDialogsOpen"], 0);
        return result;
    }
}
