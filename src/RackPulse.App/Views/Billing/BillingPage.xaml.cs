using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels.Billing;

namespace RackPulse.App.Views.Billing;

/// <summary>
/// Pagos y suscripciones 24x7 (D30 / L30) con la ficha de cliente lateral (D31 / L31).
/// Maqueta Fase 1: sin pasarela ni campos de tarjeta.
/// </summary>
public sealed partial class BillingPage : Page
{
    public BillingPage()
    {
        ViewModel = App.Services.GetRequiredService<BillingViewModel>();
        InitializeComponent();
    }

    public BillingViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"BillingPage: error al cargar pagos: {ex}");
        }
    }

    private async void CustomersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomersList.SelectedItem is not CustomerRowItem row)
        {
            return;
        }

        try
        {
            await ViewModel.SelectCustomerCommand.ExecuteAsync(row);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"BillingPage: error al abrir la ficha: {ex}");
        }
    }
}
