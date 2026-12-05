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
/// Tabla de rosetas de pared con búsqueda local. ORC-198: nueva / editar / eliminar con
/// <see cref="IOutletEndpointCommandService"/> y cablear (patch panel ↔ roseta o roseta ↔ equipo final) con
/// <see cref="IConnectionCommandService"/>; confirmaciones y avisos en la InfoBar.
/// </summary>
public sealed partial class OutletsPage : Page
{
    private readonly PageGate _gate;
    private readonly IInfrastructureCommandService _commands;
    private readonly IBatchInfraCommandService _batch;
    private readonly IRackQueryService _query;
    private bool _dialogOpen;

    public OutletsPage()
    {
        ViewModel = App.Services.GetRequiredService<OutletsViewModel>();
        _commands = App.Services.GetRequiredService<IInfrastructureCommandService>();
        _batch = App.Services.GetRequiredService<IBatchInfraCommandService>();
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

    // -------------------------------------------------------------------------
    // ORC-270: selección en lote
    // -------------------------------------------------------------------------

    private static bool IsCtrlDown()
        => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);

    private static bool IsShiftDown()
        => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

    private void OutletsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not OutletRowItem row) return;
        if (IsShiftDown())
            ViewModel.RangeSelect(row);
        else if (IsCtrlDown())
            ViewModel.ToggleSelection(row);
        else
            ViewModel.ToggleSelection(row);
    }

    private void RowCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is OutletRowItem row)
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
            var body = string.Format(UiText.Get("Batch_DeleteOutletsBody", "Se eliminarán {0} rosetas y su cableado. Esta acción no se puede deshacer."), ids.Count);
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

        var outletIds = ids.ToList();
        var result = await _batch.DeleteOutletsBatchAsync(outletIds);
        CommandFeedback.ShowResult(StatusInfoBar, result, $"{result.Value?.DeletedCount ?? 0} rosetas eliminadas.");
        if (result.Succeeded)
        {
            ViewModel.ClearSelection();
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void BatchMove_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null || ViewModel.SelectedIds.Count == 0) return;
        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(StatusInfoBar);
            return;
        }

        var outletIds = ViewModel.SelectedIds.ToList();
        var result = await presenter.MoveOutletsBatchAsync(XamlRoot, outletIds, StatusInfoBar);
        if (result)
        {
            ViewModel.ClearSelection();
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async void BatchExport_Click(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportSelectionFromPageAsync(this, null, CsvExportEntityKind.Outlets, ViewModel.SelectedIds.Select(id => id.Value).ToList());

    private void Row_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not OutletRowItem row)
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
