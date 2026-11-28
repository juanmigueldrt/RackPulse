using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Activity;

namespace RackPulse.App.Views.Activity;

/// <summary>Actividad / Logs (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class ActivityPage : Page
{
    public ActivityPage()
    {
        ViewModel = App.Services.GetRequiredService<ActivityViewModel>();
        InitializeComponent();
    }

    public ActivityViewModel ViewModel { get; }
}
