using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;

namespace RackPulse.App.Views;

/// <summary>Shell: NavigationView lateral + Frame de contenido.</summary>
public sealed partial class ShellPage : Page
{
    private bool _syncingSelection;

    public ShellPage()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();

        ContentFrame.Navigated += ContentFrame_Navigated;
        App.Services.GetRequiredService<INavigationService>().Initialize(ContentFrame);
        ViewModel.NavigateCommand.Execute(PageKeys.Racks);
    }

    public ShellViewModel ViewModel { get; }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingSelection || args.SelectedItemContainer?.Tag is not string key)
        {
            return;
        }

        ViewModel.NavigateCommand.Execute(key);
    }

    // Mantiene la selección alineada con la página actual (también tras GoBack).
    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        var key = e.SourcePageType.Name switch
        {
            nameof(RacksPage) => PageKeys.Racks,
            nameof(OutletsPage) => PageKeys.Outlets,
            nameof(EndpointsPage) => PageKeys.Endpoints,
            _ => PageKeys.Racks, // RackDetail pertenece a la sección Racks
        };

        foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>())
        {
            if (Equals(item.Tag, key))
            {
                if (!ReferenceEquals(NavView.SelectedItem, item))
                {
                    _syncingSelection = true;
                    NavView.SelectedItem = item;
                    _syncingSelection = false;
                }
                break;
            }
        }
    }
}
