using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Activity;
using RackPulse.Contracts.Export;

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

    /// <summary>Exporta el registro de actividad completo (sin filtros, máx. 10.000 filas) a CSV (ORC-213).</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, CsvExportEntityKind.ActivityLog);

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ExportInfoBar, JsonExportKind.ActivityLog);

    private async void OnPreviousClick(object sender, RoutedEventArgs e) =>
        await ViewModel.PreviousPageCommand.ExecuteAsync(null);

    private async void OnNextClick(object sender, RoutedEventArgs e) =>
        await ViewModel.NextPageCommand.ExecuteAsync(null);
}
