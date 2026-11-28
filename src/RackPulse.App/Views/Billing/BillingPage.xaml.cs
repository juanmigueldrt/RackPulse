using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Billing;

namespace RackPulse.App.Views.Billing;

/// <summary>Pagos y suscripciones (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class BillingPage : Page
{
    public BillingPage()
    {
        ViewModel = App.Services.GetRequiredService<BillingViewModel>();
        InitializeComponent();
    }

    public BillingViewModel ViewModel { get; }
}
