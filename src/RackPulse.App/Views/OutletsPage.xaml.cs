using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels;

namespace RackPulse.App.Views;

/// <summary>Tabla de rosetas de pared con búsqueda local (solo lectura).</summary>
public sealed partial class OutletsPage : Page
{
    public OutletsPage()
    {
        ViewModel = App.Services.GetRequiredService<OutletsViewModel>();
        InitializeComponent();
    }

    public OutletsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }
}
