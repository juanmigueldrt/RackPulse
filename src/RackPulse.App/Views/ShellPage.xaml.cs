using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;

namespace RackPulse.App.Views;

/// <summary>Shell: NavigationView lateral (design/source/ui.py · NAVITEMS) + Frame de contenido.</summary>
public sealed partial class ShellPage : Page
{
    private readonly INavigationService _navigation;

    public ShellPage()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();

        _navigation = App.Services.GetRequiredService<INavigationService>();
        _navigation.Navigated += Navigation_Navigated;
        _navigation.Initialize(ContentFrame);
        Unloaded += (_, _) => _navigation.Navigated -= Navigation_Navigated;

        // Compatibilidad con M2-11: la app arranca en Racks; Locales queda a un clic.
        ViewModel.NavigateCommand.Execute(PageKeys.Racks);
    }

    public ShellViewModel ViewModel { get; }

    // ItemInvoked solo salta por acción del usuario: la selección programática no vuelve a navegar.
    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is string key)
        {
            ViewModel.NavigateCommand.Execute(key);
        }
    }

    // Mantiene la selección alineada con la página actual (botones internos, GoBack…).
    private void Navigation_Navigated(object? sender, string pageKey)
    {
        var menuKey = SectionFor(pageKey);
        if (menuKey is null)
        {
            return;
        }

        var item = FindItem(NavView.MenuItems, menuKey);
        if (item is not null && !ReferenceEquals(NavView.SelectedItem, item))
        {
            NavView.SelectedItem = item;
        }
    }

    /// <summary>Ítem del menú que representa cada página (las de detalle marcan su sección).</summary>
    private static string? SectionFor(string pageKey) => pageKey switch
    {
        PageKeys.RackDetail or PageKeys.RackEditor => PageKeys.Racks,
        PageKeys.FloorPlan or PageKeys.FloorPlanEditor or PageKeys.RackOnPlan => PageKeys.Sites,
        PageKeys.ProjectDetail => PageKeys.Projects,
        PageKeys.TooltipGallery => null,
        _ => pageKey,
    };

    /// <summary>Busca primero en los hijos, para que Networks marque «LAN / VLAN» y no «Redes».</summary>
    private static NavigationViewItem? FindItem(IList<object> items, string key)
    {
        foreach (var item in items.OfType<NavigationViewItem>())
        {
            if (item.MenuItems.Count > 0 && FindItem(item.MenuItems, key) is { } child)
            {
                return child;
            }

            if (Equals(item.Tag, key))
            {
                return item;
            }
        }

        return null;
    }

    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SearchBox.Focus(FocusState.Keyboard);
    }
}
