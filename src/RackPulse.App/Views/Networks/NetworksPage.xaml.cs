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
        _gate = new PageGate(this).Add(NewNetworkButton, Permission.EditNetworks, () => ResourceScopeTarget.Organization, "crear redes LAN / VLAN")
            .Add(DiscoverButton, Permission.EditNetworks, () => ResourceScopeTarget.Organization, "descubrir dispositivos en la red")
            .Add(ImportSnmpButton, Permission.EditNetworks, () => ResourceScopeTarget.Organization, "importar la topología SNMP")
            .Add(SnmpProfilesButton, Permission.EditNetworks, () => ResourceScopeTarget.Organization, "gestionar perfiles SNMP");
        ViewModel.TagScope = this;
        ViewModel.BrushResolver = key => NetworkTokenBrushes.Resolve(key, this);
        ActualThemeChanged += (_, _) => ViewModel.RefreshBrushes();
    }

    public NetworksViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.UiDispatch = action => DispatcherQueue.TryEnqueue(() => action());
        ViewModel.AttachDiscovery();

        // Ctrl+K (ORC-259): la red elegida llega como filtro de búsqueda ya aplicado (admite #etiqueta).
        if (e.Parameter is ListFilterRequest filter)
        {
            ViewModel.SearchQuery = filter.Query;
        }

        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    // Solo se retira la suscripción: un barrido en curso sigue en segundo plano (ORC-257).
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.DetachDiscovery();
        ViewModel.UiDispatch = null;
        base.OnNavigatedFrom(e);
    }

    /// <summary>ORC-259: marca o desmarca un chip de etiqueta del filtro.</summary>
    private void OnTagChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Tag: RackPulse.App.ViewModels.Resources.TagFilterChip chip } toggle)
        {
            ViewModel.SetTagSelected(chip, toggle.IsChecked == true);
        }
    }

    private async void OnNewNetworkClick(object sender, RoutedEventArgs e) => await ShowEditorAsync(null);

    /// <summary>Exporta todas las redes LAN/VLAN a CSV (ORC-213).</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, CsvExportEntityKind.Vlans);

    private async Task DeleteRowAsync(NetworkRowItem row)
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

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ExportInfoBar, JsonExportKind.Networks);

    private IEnumerable<RowAction>? ActionsFor(object tag)
    {
        if (tag is not NetworkRowItem row)
        {
            return null;
        }

        return new[]
        {
            new RowAction("RowAction_Edit", "Editar…", "\uE70F", () => Guard(() => ShowEditorAsync(row))),
            new RowAction("Networks_DiscoverRow", "Networks_DiscoverRow", "\uE721", () => Guard(() => ViewModel.DiscoverCommand.ExecuteAsync(row)), Enabled: !ViewModel.IsDiscovering),
            new RowAction("RowAction_ExportJson", "Exportar JSON…", "\uEDE1", () => JsonExportUiHelper.ExportAsync(this, ExportInfoBar, JsonExportKind.Networks, row.Network.Id.Value)),
            new RowAction("RowAction_Delete", "Eliminar", "\uE74D", () => Guard(() => DeleteRowAsync(row)), SeparatorBefore: true),
        };
    }

    private async Task Guard(Func<Task> action)
    {
        if (await _gate.EnsureAsync(this, Permission.EditNetworks, ResourceScopeTarget.Organization, "modificar redes LAN / VLAN"))
        {
            await action();
        }
    }

    private void RowMore_Click(object sender, RoutedEventArgs e) => RowActionMenu.ShowAtButton(sender, ActionsFor, ExportInfoBar);

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e) => RowActionMenu.ShowAtPointer(sender, e, ActionsFor, ExportInfoBar);

    // P1 · ORC-210: las redes son de la organización (EditNetworks).
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditNetworks, _ => ResourceScopeTarget.Organization, "modificar redes LAN / VLAN");

    private bool _snmpDialogOpen;

    /// <summary>Abre los perfiles SNMP solo por clic explícito (nunca desde un evento de segundo plano).</summary>
    private async void SnmpProfilesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_snmpDialogOpen || XamlRoot is null || ViewModel.SnmpService is not { } service)
        {
            return;
        }

        _snmpDialogOpen = true;
        try
        {
            await new RackPulse.App.Dialogs.SnmpProfilesDialog(service, ActualTheme) { XamlRoot = XamlRoot }.ShowAsync();
        }
        finally
        {
            _snmpDialogOpen = false;
        }
    }
}
