using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Networks;

namespace RackPulse.App.Views.Networks;

/// <summary>Asignación de puertos (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class PortAssignmentPage : Page
{
    public PortAssignmentPage()
    {
        ViewModel = App.Services.GetRequiredService<PortAssignmentViewModel>();
        InitializeComponent();
    }

    public PortAssignmentViewModel ViewModel { get; }
}
