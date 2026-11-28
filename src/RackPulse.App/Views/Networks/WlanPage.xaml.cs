using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.Networks;
using RackPulse.App.ViewModels.Networks;

namespace RackPulse.App.Views.Networks;

/// <summary>Redes WLAN / Wi-Fi (ORC-188, D17): tabla UniFi con filtro por banda y editor modal.</summary>
public sealed partial class WlanPage : Page
{
    private bool _dialogOpen;

    public WlanPage()
    {
        ViewModel = App.Services.GetRequiredService<WlanViewModel>();
        InitializeComponent();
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

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WlanRowItem row })
        {
            await ShowEditorAsync(row);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: WlanRowItem row } || _dialogOpen || XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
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
}
