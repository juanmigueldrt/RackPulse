using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Racks;

namespace RackPulse.App.Views.Racks;

/// <summary>Editor de rack (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class RackEditorPage : Page
{
    public RackEditorPage()
    {
        ViewModel = App.Services.GetRequiredService<RackEditorViewModel>();
        InitializeComponent();
    }

    public RackEditorViewModel ViewModel { get; }
}
