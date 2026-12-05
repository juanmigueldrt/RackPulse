using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using Windows.System;
using Windows.UI.Core;

namespace RackPulse.App.Views;

/// <summary>
/// Tabla de equipos finales con búsqueda y filtro por tipo. ORC-198: nuevo / editar / eliminar con
/// <see cref="IOutletEndpointCommandService"/> y «Conectar a roseta» con <see cref="IConnectionCommandService"/>; los avisos
/// de IP / MAC duplicada y PoE salen en la InfoBar ámbar.
/// </summary>
public sealed partial class EndpointsPage : Page
{
    private readonly PageGate _gate;
    private readonly IInfrastructureCommandService _commands;
    private readonly IBatchInfraCommandService _batch;
    private readonly IRackQueryService _query;
    private bool _dialogOpen;

    public EndpointsPage()
    {
        ViewModel = App.Services.GetRequiredService<EndpointsViewModel>();
        _commands = App.Services.GetRequiredService<IInfrastructureCommandService>();
        _batch = App.Services.GetRequiredService<IBatchInfraCommandService>();
        _query = App.Services.GetRequiredService<IRackQueryService>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewEndpointButton, Permission.EditCabling, null, "crear equipos finales");
    }

    public EndpointsViewModel ViewModel { get; }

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

    private static EndpointRowItem? RowOf(object sender) => (sender as FrameworkElement)?.Tag as EndpointRowItem;

    private void NewButton_Click(object sender, RoutedEventArgs e) => _ = EditAsync(null);

    private void EditButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            _ = EditAsync(row);
        }
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            _ = ConnectAsync(row);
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

    private async Task EditAsync(EndpointRowItem? row)
    {
        var dialog = new EndpointEditDialog(_commands, _query, row?.Endpoint, ActualTheme);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            var name = result.Value?.Name ?? row?.Name ?? "equipo final";
            CommandFeedback.ShowResult(StatusInfoBar, result, row is null ? $"Equipo final creado: {name}" : $"Equipo final actualizado: {name}");
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async Task ConnectAsync(EndpointRowItem row)
    {
        // ORC-220: migas «Sitio › Planta › Sala» del equipo final = las de su roseta (nulo si aún no está conectado).
        var locations = await LocationBreadcrumbFormatter.LoadIndexAsync(App.Services.GetService<ISiteQueryService>());
        var source = WiringSource.ForEndpoint(row.Endpoint, locations.ForEndpoint(row.Endpoint));
        var dialog = new PortWiringDialog(_commands, _query, source, null, ActualTheme, locations);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            CommandFeedback.ShowResult(StatusInfoBar, result, dialog.SuccessMessage);
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async Task DeleteAsync(EndpointRowItem row)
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
                "Eliminar equipo final",
                $"Se eliminará {row.Name} y su conexión con la roseta. Esta acción no se puede deshacer.",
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
            var result = await _commands.DeleteEndpointAsync(row.Endpoint.Id);
            CommandFeedback.ShowResult(StatusInfoBar, result, $"Equipo final eliminado: {row.Name}");
            if (result.Succeeded)
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo eliminar el equipo final", ex.Message);
        }
    }

    // P1 · ORC-210: conectar / editar / eliminar cada equipo final según su ámbito.
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditCabling, t => t is EndpointRowItem r ? ResourceScopeTarget.Of(r.Endpoint.Id) : null, "modificar este equipo final");

    // ORC-255: exportación del listado (CSV / JSON).
    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, null, RackPulse.Contracts.Export.CsvExportEntityKind.Endpoints);

    private async void ExportJson_Click(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, StatusInfoBar, RackPulse.Contracts.Export.JsonExportKind.Endpoints);

    // ORC-255: un equipo final no tiene sala propia; se traspasa moviendo su roseta (o se abre la edición para vincularla).
    private async void MoveMenu_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row || XamlRoot is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(row.Endpoint.OutletCode))
        {
            await EditAsync(row);
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(StatusInfoBar);
            return;
        }

        var outlet = (await _query.GetWallOutletsAsync()).FirstOrDefault(o => string.Equals(o.Code, row.Endpoint.OutletCode, StringComparison.OrdinalIgnoreCase));
        if (outlet is null)
        {
            await EditAsync(row);
            return;
        }

        if (await presenter.MoveOutletToRoomAsync(XamlRoot, outlet.Id, outlet.Code, null, StatusInfoBar) is not null)
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void ExportRowJson_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            await JsonExportUiHelper.ExportAsync(this, StatusInfoBar, JsonExportKind.Endpoints, row.Endpoint.Id.Value);
        }
    }

    // -------------------------------------------------------------------------
    // ORC-270: selección en lote
    // -------------------------------------------------------------------------

    private static bool IsCtrlDown()
        => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);

    private static bool IsShiftDown()
        => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

    private void EndpointsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not EndpointRowItem row) return;
        if (IsShiftDown())
            ViewModel.RangeSelect(row);
        else
            ViewModel.ToggleSelection(row);
    }

    private void RowCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is EndpointRowItem row)
        {
            if (IsShiftDown())
                ViewModel.RangeSelect(row);
            else
                ViewModel.ToggleSelection(row);
        }
    }

    private void Page_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && ViewModel.HasSelection)
        {
            ViewModel.ClearSelection();
            e.Handled = true;
        }
    }

    private void BatchSelectAll_Click(object sender, RoutedEventArgs e) => ViewModel.SelectAll();
    private void BatchClear_Click(object sender, RoutedEventArgs e) => ViewModel.ClearSelection();

    private async void BatchDelete_Click(object sender, RoutedEventArgs e)
    {
        var ids = ViewModel.SelectedIds;
        if (ids.Count == 0 || XamlRoot is null) return;

        bool accepted;
        _dialogOpen = true;
        try
        {
            var body = string.Format(UiText.Get("Batch_DeleteEndpointsBody", "Se eliminarán {0} equipos finales y su cableado. Esta acción no se puede deshacer."), ids.Count);
            accepted = await CommandFeedback.ConfirmAsync(XamlRoot, ActualTheme,
                string.Format(UiText.Get("Batch_DeleteConfirmTitle", "Eliminar {0} elementos"), ids.Count),
                body,
                UiText.Get("Batch_DeletePrimary", "Eliminar"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            accepted = false;
        }
        finally { _dialogOpen = false; }

        if (!accepted) return;

        var endpointIds = ids.ToList();
        var result = await _batch.DeleteEndpointsBatchAsync(endpointIds);
        CommandFeedback.ShowResult(StatusInfoBar, result, $"{result.Value?.DeletedCount ?? 0} equipos eliminados.");
        if (result.Succeeded)
        {
            ViewModel.ClearSelection();
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void BatchMove_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null || ViewModel.SelectedIds.Count == 0) return;
        // Endpoints are moved indirectly via their outlet's room; show info instead.
        CommandFeedback.Show(StatusInfoBar, Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational,
            UiText.Get("Batch_MoveEndpointsInfo", "Mover equipos"),
            UiText.Get("Batch_MoveEndpointsInfoBody", "Para mover equipos finales, mueve primero su roseta a la sala de destino."));
    }

    private async void BatchExport_Click(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportSelectionFromPageAsync(this, null, CsvExportEntityKind.Endpoints, ViewModel.SelectedIds.Select(id => id.Value).ToList());

    private void Row_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not EndpointRowItem row)
            return;
        if (!ViewModel.HasSelection || ViewModel.SelectedIds.Count <= 1 || !row.IsSelected)
            return;

        args.Handled = true;
        var menu = new MenuFlyout();
        const string ns = "[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip";
        var del = new MenuFlyoutItem
        {
            Text = UiText.Get($"BatchBar_Delete.{ns}", "Eliminar seleccionados"),
            Icon = new FontIcon { Glyph = "" }
        };
        del.Click += BatchDelete_Click;
        var move = new MenuFlyoutItem
        {
            Text = UiText.Get($"BatchBar_Move.{ns}", "Mover seleccionados"),
            Icon = new FontIcon { Glyph = "" }
        };
        move.Click += BatchMove_Click;
        var export = new MenuFlyoutItem
        {
            Text = UiText.Get($"BatchBar_Export.{ns}", "Exportar selección"),
            Icon = new FontIcon { Glyph = "" }
        };
        export.Click += BatchExport_Click;
        var clear = new MenuFlyoutItem
        {
            Text = UiText.Get($"BatchBar_Clear.{ns}", "Limpiar selección"),
            Icon = new FontIcon { Glyph = "" }
        };
        clear.Click += BatchClear_Click;

        menu.Items.Add(del);
        menu.Items.Add(move);
        menu.Items.Add(export);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(clear);

        if (args.TryGetPosition(fe, out var pt))
            menu.ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = pt });
        else
            menu.ShowAt(fe);
    }
}
