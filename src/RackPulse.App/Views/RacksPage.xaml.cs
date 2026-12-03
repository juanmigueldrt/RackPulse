using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Services.CommandPalette;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views;

/// <summary>
/// Lista de racks en rejilla adaptable de tarjetas. ORC-198: «Nuevo rack» y el menú contextual de cada tarjeta
/// (editar / eliminar) persisten en SQLite con <see cref="IRackCommandService"/>.
/// </summary>
public sealed partial class RacksPage : Page
{
    private readonly PageGate _gate;
    private readonly IRackCommandService _commands;
    private bool _dialogOpen;

    public RacksPage()
    {
        ViewModel = App.Services.GetRequiredService<RacksViewModel>();
        _commands = App.Services.GetRequiredService<IRackCommandService>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewRackButton, Permission.EditRacks, null, "crear racks");
    }

    public RacksViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);

        // P3 · ORC-226: «Nuevo rack» desde la paleta Ctrl+K abre el mismo diálogo que el botón.
        if (e.Parameter is CommandPaletteIntent { ActionId: CommandPaletteActionIds.CreateRack })
        {
            CommandPaletteIntent.RunWhenLoaded(this, async () =>
            {
                if (await _gate.EnsureAsync(this, Permission.EditRacks, null, "crear racks"))
                {
                    await EditRackAsync(null);
                }
            });
        }
    }

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RackCardItem item })
        {
            ViewModel.OpenRackCommand.Execute(item.Rack);
        }
    }

    private void OpenMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RackCardItem item })
        {
            ViewModel.OpenRackCommand.Execute(item.Rack);
        }
    }

    // P1 · ORC-209: informe PDF del rack desde el menú contextual de la tarjeta.
    private async void ExportPdfMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RackCardItem item })
        {
            await PdfExportPresenter.ExportAsync(StatusInfoBar, null, PdfReportScopeKind.Rack, item.Rack.Id.Value, item.Rack.Name);
        }
    }

    // P2 · ORC-213: listado de racks a CSV.
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, CsvExportEntityKind.Racks);

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, StatusInfoBar, RackPulse.Contracts.Export.JsonExportKind.Racks);

    // ORC-255: PDF / PNG de la cabecera = primer rack del listado (no hay selección en la rejilla).
    private void OnExportFirstPdfClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Racks.FirstOrDefault() is { } first)
        {
            ExportPdfMenuItem_Click(new Border { Tag = first }, e);
        }
    }

    private void OnExportFirstPngClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Racks.FirstOrDefault() is { } first)
        {
            ExportPngMenuItem_Click(new Border { Tag = first }, e);
        }
    }

    private async void ExportJsonRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RackCardItem item })
        {
            await JsonExportUiHelper.ExportAsync(this, StatusInfoBar, RackPulse.Contracts.Export.JsonExportKind.Racks, item.Rack.Id.Value);
        }
    }

    // ORC-255: mover el rack a otra sala (el servicio rechaza el mismo destino).
    private async void MoveMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: RackCardItem item } || XamlRoot is null)
        {
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(StatusInfoBar);
            return;
        }

        if (await presenter.MoveRackToRoomAsync(XamlRoot, item.Rack.Id, item.Rack.Name, null, StatusInfoBar) is not null)
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    // P2 · ORC-215: imagen PNG de la tarjeta del rack (solo si está materializada en el ItemsRepeater).
    private async void ExportPngMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: RackCardItem item } || XamlRoot is not { } xamlRoot)
        {
            return;
        }

        try
        {
            StatusInfoBar.IsOpen = false;
            var result = await RackPngExportHelper.ExportRackPreviewToPngAsync(RacksRepeater, ViewModel.Racks.IndexOf(item), item.Rack.Name, xamlRoot);
            RackPngExportHelper.ShowExportFeedback(StatusInfoBar, result);
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo exportar la imagen", ex.Message);
        }
    }

    private void NewRackButton_Click(object sender, RoutedEventArgs e) => _ = EditRackAsync(null);

    private void EditMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RackCardItem item })
        {
            _ = EditRackAsync(item);
        }
    }

    private void DeleteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RackCardItem item })
        {
            _ = DeleteRackAsync(item);
        }
    }

    private async Task EditRackAsync(RackCardItem? item)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        var rack = item?.Rack;
        var dialog = new RackEditDialog(
            _commands,
            rack is null ? null : (rack.Id, rack.Name, rack.Location, rack.HeightU),
            ActualTheme)
        {
            XamlRoot = XamlRoot,
        };

        _dialogOpen = true;
        try
        {
            await CommandFeedback.ShowSafeAsync(dialog);
        }
        finally
        {
            _dialogOpen = false;
        }

        if (dialog.Result is { } result)
        {
            var name = result.Value?.Name ?? rack?.Name ?? "rack";
            CommandFeedback.ShowResult(StatusInfoBar, result, rack is null ? $"Rack creado: {name}" : $"Rack actualizado: {name}");
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private async Task DeleteRackAsync(RackCardItem item)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        var rack = item.Rack;
        var cascade = rack.DeviceCount > 0;
        bool accepted;
        _dialogOpen = true;
        try
        {
            accepted = await CommandFeedback.ConfirmAsync(
                XamlRoot,
                ActualTheme,
                "Eliminar rack",
                cascade
                    ? $"Se eliminará {rack.Name} con sus {rack.DeviceCount} equipos, sus puertos y todas sus conexiones. Esta acción no se puede deshacer."
                    : $"Se eliminará {rack.Name}. Esta acción no se puede deshacer.",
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
            var result = await _commands.DeleteRackAsync(rack.Id, cascade);
            CommandFeedback.ShowResult(StatusInfoBar, result, $"Rack eliminado: {rack.Name}");
            if (result.Succeeded)
            {
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo eliminar el rack", ex.Message);
        }
    }

    // P1 · ORC-210: editar / eliminar cada rack según su ámbito (cascada Local → Planta → Sala → Rack).
    private void RackMenuItem_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditRacks, t => t is RackCardItem i ? ResourceScopeTarget.Of(i.Rack.Id) : null, "editar o eliminar este rack");
}
