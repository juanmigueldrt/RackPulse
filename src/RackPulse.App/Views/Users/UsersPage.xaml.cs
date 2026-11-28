using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Users;
using RackPulse.App.ViewModels.Users;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Views.Users;

/// <summary>Usuarios, roles y permisos granulares (D26 / L26), con el modal D27 / L27.</summary>
public sealed partial class UsersPage : Page
{
    private bool _dialogOpen;

    public UsersPage()
    {
        ViewModel = App.Services.GetRequiredService<UsersViewModel>();
        InitializeComponent();
    }

    public UsersViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UsersPage: error al cargar usuarios: {ex}");
        }
    }

    private async void AddUser_Click(object sender, RoutedEventArgs e)
    {
        var result = await ShowUserDialogAsync(null);
        if (result is not null)
        {
            await RunSafeAsync(() => ViewModel.InviteAsync(result));
        }
    }

    private async void EditUser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: UserRowItem item })
        {
            return;
        }

        var result = await ShowUserDialogAsync(item.User);
        if (result is not null)
        {
            await RunSafeAsync(() => ViewModel.UpdateAsync(result));
        }
    }

    private async void ToggleActive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: UserRowItem item })
        {
            await RunSafeAsync(() => ViewModel.ToggleActiveCommand.ExecuteAsync(item));
        }
    }

    private async Task<UserDto?> ShowUserDialogAsync(UserDto? existing)
    {
        // Solo un ContentDialog abierto a la vez por XamlRoot.
        if (_dialogOpen || XamlRoot is null)
        {
            return null;
        }

        _dialogOpen = true;
        try
        {
            var dialog = new AddUserDialog(ViewModel.RoleTemplates, existing, this) { XamlRoot = XamlRoot };
            var outcome = await dialog.ShowAsync();
            return outcome == ContentDialogResult.Primary ? dialog.Result : null;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private static async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UsersPage: error en la operación: {ex}");
        }
    }
}
