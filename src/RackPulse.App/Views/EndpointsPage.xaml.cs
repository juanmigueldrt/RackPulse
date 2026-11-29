using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;

namespace RackPulse.App.Views;

/// <summary>Tabla de equipos finales con búsqueda y filtro por tipo (solo lectura).</summary>
public sealed partial class EndpointsPage : Page
{
    public EndpointsPage()
    {
        ViewModel = App.Services.GetRequiredService<EndpointsViewModel>();
        InitializeComponent();
    }

    public EndpointsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // Ctrl+K (ORC-201): el elemento elegido no llega a ningún rack; se abre la lista ya filtrada por él.
        if (e.Parameter is ListFilterRequest filter)
        {
            ViewModel.SearchQuery = filter.Query;
        }

        await ViewModel.LoadCommand.ExecuteAsync(null);
    }
}
