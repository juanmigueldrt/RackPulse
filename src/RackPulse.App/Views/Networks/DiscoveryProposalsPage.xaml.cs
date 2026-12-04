using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Networks;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Networks;

/// <summary>
/// Propuestas de descubrimiento (ORC-257). Los diálogos se abren solo por clic explícito del usuario; los eventos del
/// servicio (otro hilo) únicamente recargan la lista con <c>DispatcherQueue.TryEnqueue</c>.
/// </summary>
public sealed partial class DiscoveryProposalsPage : Page
{
    private readonly PageGate _gate;
    private bool _dialogOpen;

    public DiscoveryProposalsPage()
    {
        ViewModel = App.Services.GetRequiredService<DiscoveryProposalsViewModel>();
        InitializeComponent();
        _gate = new PageGate(this);
    }

    public DiscoveryProposalsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.UiDispatch = action => DispatcherQueue.TryEnqueue(() => action());
        ViewModel.Attach();
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.Detach();
        ViewModel.UiDispatch = null;
        base.OnNavigatedFrom(e);
    }

    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditNetworks, _ => ResourceScopeTarget.Organization, "revisar propuestas de descubrimiento");

    private async void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || XamlRoot is null || (sender as FrameworkElement)?.Tag is not DiscoveryProposalRow row)
        {
            return;
        }

        // ORC-258: las propuestas SNMP (enlace nuevo / VLAN) se aceptan con el clic: no hay campos que editar.
        if (row.IsSnmp)
        {
            await ViewModel.AcceptAsync(row, new RackPulse.Contracts.Discovery.DiscoveryAcceptOptions());
            return;
        }

        var dialog = new DiscoveryAcceptDialog(row.Proposal, ActualTheme) { XamlRoot = XamlRoot };
        _dialogOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }

        if (dialog.Options is { } options)
        {
            await ViewModel.AcceptAsync(row, options);
        }
    }

    private async void Reject_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DiscoveryProposalRow row)
        {
            await ViewModel.RejectAsync(row);
        }
    }

    private async void Ignore_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DiscoveryProposalRow row)
        {
            await ViewModel.IgnoreAsync(row);
        }
    }
}
