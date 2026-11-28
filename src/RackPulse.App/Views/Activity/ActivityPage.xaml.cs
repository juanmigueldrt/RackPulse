using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.ViewModels.Activity;

namespace RackPulse.App.Views.Activity;

/// <summary>
/// Actividad / Logs (ORC-189, D21): <see cref="Controls.Activity.ActivityFilterBar"/> con filtros combinables y
/// tabla de auditoría paginada en el servicio (<c>IActivityLogService.QueryAsync</c>).
/// </summary>
public sealed partial class ActivityPage : Page
{
    public ActivityPage()
    {
        ViewModel = App.Services.GetRequiredService<ActivityViewModel>();
        InitializeComponent();
    }

    public ActivityViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void OnPreviousClick(object sender, RoutedEventArgs e) =>
        await ViewModel.PreviousPageCommand.ExecuteAsync(null);

    private async void OnNextClick(object sender, RoutedEventArgs e) =>
        await ViewModel.NextPageCommand.ExecuteAsync(null);
}
