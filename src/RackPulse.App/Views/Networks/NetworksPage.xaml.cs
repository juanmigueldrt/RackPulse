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

/// <summary>Redes LAN / VLAN (ORC-188, D15/D16): tabla UniFi con KPIs, filtro y modal de edición.</summary>
public sealed partial class NetworksPage : Page
{
    private readonly PageGate _gate;
    private bool _dialogOpen;

    public NetworksPage()
    {
        ViewModel = App.Services.GetRequiredService<NetworksViewModel>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewNetworkButton, Permission.EditNetworks, () => ResourceScopeTarget.Organization, "crear redes LAN / VLAN");
        ViewModel.BrushResolver = key => NetworkTokenBrushes.Resolve(key, this);
        ActualThemeChanged += (_, _) => ViewModel.RefreshBrushes();
    }

    public NetworksViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void OnNewNetworkClick(object sender, RoutedEventArgs e) => await ShowEditorAsync(null);

    /// <summary>Exporta todas las redes LAN/VLAN a CSV (ORC-213).</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, CsvExportEntityKind.Vlans);

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: NetworkRowItem row })
        {
            await ShowEditorAsync(row);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: NetworkRowItem row } || _dialogOpen || XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
            RequestedTheme = ActualTheme,
            Title = "Eliminar red",
            Content = row.IsVlan
                ? $"¿Eliminar la VLAN {row.VlanText} «{row.Name}»? Se quitarán sus {row.AssignedText} asignaciones de puertos."
                : $"¿Eliminar la LAN «{row.Name}»? Se quitarán sus {row.AssignedText} asignaciones de puertos.",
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

    private async Task ShowEditorAsync(NetworkRowItem? row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        var dialog = new NetworkEditorDialog(ViewModel.NetworkService, row?.Network, ViewModel.AllNetworks, this)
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

        if (dialog.SavedNetwork is not null)
        {
            ViewModel.ErrorMessage = null;
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    // P1 · ORC-210: las redes son de la organización (EditNetworks).
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditNetworks, _ => ResourceScopeTarget.Organization, "modificar redes LAN / VLAN");
}
