using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.Networks;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Networks;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Networks;

/// <summary>Redes WLAN / Wi-Fi (ORC-188, D17): tabla UniFi con filtro por banda y editor modal.</summary>
public sealed partial class WlanPage : Page
{
    private readonly PageGate _gate;
    private bool _dialogOpen;

    public WlanPage()
    {
        ViewModel = App.Services.GetRequiredService<WlanViewModel>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewWlanButton, Permission.EditNetworks, () => ResourceScopeTarget.Organization, "crear redes WLAN");
        ViewModel.BrushResolver = key => key is null ? null : NetworkTokenBrushes.Resolve(key, this);
        ActualThemeChanged += (_, _) => ViewModel.RefreshBrushes();
    }

    public WlanViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void OnNewWlanClick(object sender, RoutedEventArgs e) => await ShowEditorAsync(null);

    /// <summary>Exporta todas las WLAN a CSV (ORC-213).</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, CsvExportEntityKind.Wlans);

    private async Task DeleteRowAsync(WlanRowItem row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
            RequestedTheme = ActualTheme,
            Title = "Eliminar WLAN",
            Content = $"¿Eliminar la WLAN «{row.Ssid}»? Los puntos de acceso dejarán de emitir este SSID.",
            PrimaryButtonText = "Eliminar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
        };

        _dialogOpen = true;
        try
        {
            if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.DeleteAsync(row);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task ShowEditorAsync(WlanRowItem? row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        var dialog = new WlanEditorDialog(ViewModel.NetworkService, ViewModel.AvailableNetworks, ViewModel.AllWlans, row?.Wlan, this)
        {
            XamlRoot = XamlRoot,
        };

        _dialogOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }

        if (dialog.SavedWlan is not null)
        {
            ViewModel.ErrorMessage = null;
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ExportInfoBar, JsonExportKind.Wlans);

    private IEnumerable<RowAction>? ActionsFor(object tag)
    {
        if (tag is not WlanRowItem row)
        {
            return null;
        }

        return new[]
        {
            new RowAction("RowAction_Edit", "Editar…", "\uE70F", () => Guard(() => ShowEditorAsync(row))),
            new RowAction("RowAction_ExportJson", "Exportar JSON…", "\uEDE1", () => JsonExportUiHelper.ExportAsync(this, ExportInfoBar, JsonExportKind.Wlans, row.Wlan.Id.Value)),
            new RowAction("RowAction_Delete", "Eliminar", "\uE74D", () => Guard(() => DeleteRowAsync(row)), SeparatorBefore: true),
        };
    }

    private async Task Guard(Func<Task> action)
    {
        if (await _gate.EnsureAsync(this, Permission.EditNetworks, ResourceScopeTarget.Organization, "modificar redes WLAN"))
        {
            await action();
        }
    }

    private void RowMore_Click(object sender, RoutedEventArgs e) => RowActionMenu.ShowAtButton(sender, ActionsFor, ExportInfoBar);

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e) => RowActionMenu.ShowAtPointer(sender, e, ActionsFor, ExportInfoBar);

    // P1 · ORC-210: las redes son de la organización (EditNetworks).
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditNetworks, _ => ResourceScopeTarget.Organization, "modificar redes WLAN");
}
