using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Users;

namespace RackPulse.App.Views.Users;

/// <summary>Usuarios y permisos (esqueleto C2; ADR-002 §11.4).</summary>
public sealed partial class UsersPage : Page
{
    public UsersPage()
    {
        ViewModel = App.Services.GetRequiredService<UsersViewModel>();
        InitializeComponent();
    }

    public UsersViewModel ViewModel { get; }
}
