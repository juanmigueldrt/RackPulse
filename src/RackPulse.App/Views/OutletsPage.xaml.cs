using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Views;

/// <summary>
/// Tabla de rosetas de pared con búsqueda local. ORC-198: nueva / editar / eliminar con
/// <see cref="IOutletEndpointCommandService"/> y cablear (patch panel ↔ roseta o roseta ↔ equipo final) con
/// <see cref="IConnectionCommandService"/>; confirmaciones y avisos en la InfoBar.
/// </summary>
public sealed partial class OutletsPage : Page
{
    private readonly PageGate _gate;
    private readonly IInfrastructureCommandService _commands;
    private readonly IRackQueryService _query;
    private bool _dialogOpen;

    public OutletsPage()
    {
        ViewModel = App.Services.GetRequiredService<OutletsViewModel>();
        _commands = App.Services.GetRequiredService<IInfrastructureCommandService>();
        _query = App.Services.GetRequiredService<IRackQueryService>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewOutletButton, Permission.EditCabling, null, "crear rosetas");
    }

    public OutletsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // Ctrl+K (ORC-201): el elemento elegido no llega a ningún rack; se abre la lista ya filtrada por él.
        if (e.Parameter is ListFilterRequest filter)
        {
            ViewModel.SearchQuery = filter.Query;
        }

        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private static OutletRowItem? RowOf(object sender) => (sender as FrameworkElement)?.Tag as OutletRowItem;

    private void NewButton_Click(object sender, RoutedEventArgs e) => _ = EditAsync(null);

    private void EditButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            _ = EditAsync(row);
        }
    }

    private void WireButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            _ = WireAsync(row);
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            _ = DeleteAsync(row);
        }
    }

    private async Task<bool> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return false;
        }

        _dialogOpen = true;
        try
        {
            dialog.XamlRoot = XamlRoot;
            await CommandFeedback.ShowSafeAsync(dialog);
            return true;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task EditAsync(OutletRowItem? row)
    {
        var dialog = new OutletEditDialog(_commands, _commands, _query, row?.Outlet, ActualTheme);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            var code = result.Value?.Code ?? row?.Code ?? "roseta";
            CommandFeedback.ShowResult(StatusInfoBar, result, row is null ? $"Roseta creada: {code}" : $"Roseta actualizada: {code}", dialog.ExtraWarnings);
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async Task WireAsync(OutletRowItem row)
    {
        // ORC-220: migas «Sitio › Planta › Sala» de la roseta (nulo si no está colocada en ningún plano).
        var locations = await LocationBreadcrumbFormatter.LoadIndexAsync(App.Services.GetService<ISiteQueryService>());
        var source = WiringSource.ForOutlet(row.Outlet, locations.ForOutlet(row.Outlet.Id));
        var dialog = new PortWiringDialog(_commands, _query, source, null, ActualTheme, locations);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            CommandFeedback.ShowResult(StatusInfoBar, result, dialog.SuccessMessage);
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async Task DeleteAsync(OutletRowItem row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        bool accepted;
        _dialogOpen = true;
        try
        {
            accepted = await CommandFeedback.ConfirmAsync(
                XamlRoot,
                ActualTheme,
                "Eliminar roseta",
                $"Se eliminará la roseta {row.Code} y su cableado (patch panel y equipo final). Esta acción no se puede deshacer.",
                "Eliminar");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            accepted = false;
        }
        finally
        {
            _dialogOpen = false;
        }

        if (!accepted)
        {
            return;
        }

        try
        {
            var result = await _commands.DeleteOutletAsync(row.Outlet.Id);
            CommandFeedback.ShowResult(StatusInfoBar, result, $"Roseta eliminada: {row.Code}");
            if (result.Succeeded)
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo eliminar la roseta", ex.Message);
        }
    }

    // P1 · ORC-210: cablear / editar / eliminar cada roseta según su ámbito.
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditCabling, t => t is OutletRowItem r ? ResourceScopeTarget.Of(r.Outlet.Id) : null, "modificar esta roseta");

    // ORC-255: exportación del listado (CSV / JSON).
    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, null, RackPulse.Contracts.Export.CsvExportEntityKind.Outlets);

    private async void ExportJson_Click(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, StatusInfoBar, RackPulse.Contracts.Export.JsonExportKind.Outlets);

    // ORC-255: mover la roseta a otra sala/planta, exportar el elemento a JSON.
    private async void MoveMenu_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row || XamlRoot is null)
        {
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(StatusInfoBar);
            return;
        }

        if (await presenter.MoveOutletToRoomAsync(XamlRoot, row.Outlet.Id, row.Code, null, StatusInfoBar) is not null)
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void ExportRowJson_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            await JsonExportUiHelper.ExportAsync(this, StatusInfoBar, RackPulse.Contracts.Export.JsonExportKind.Outlets, row.Outlet.Id.Value);
        }
    }
}
