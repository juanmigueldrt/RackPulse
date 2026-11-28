using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels;

namespace RackPulse.App.Views;

/// <summary>Lista de racks en rejilla adaptable de tarjetas.</summary>
public sealed partial class RacksPage : Page
{
    public RacksPage()
    {
        ViewModel = App.Services.GetRequiredService<RacksViewModel>();
        InitializeComponent();
    }

    public RacksViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RackCardItem item })
        {
            ViewModel.OpenRackCommand.Execute(item.Rack);
        }
    }
}
