using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts.Reports;

namespace RackPulse.App.Views;

/// <summary>Lista de materiales (BOM) del rack (P2 · ORC-214): calcula la BOM y abre <see cref="RackBomDialog"/>.</summary>
public sealed partial class RackDetailPage
{
    private bool _bomLoading;

    /// <summary>Botón «Lista de materiales» de la cabecera del rack.</summary>
    /// <param name="sender">Botón.</param>
    /// <param name="e">Argumentos.</param>
    private async void OnShowRackBomClick(object sender, RoutedEventArgs e)
    {
        if (_bomLoading || ViewModel.Rack is not { } rack)
        {
            return;
        }

        var bomService = App.Services.GetService<IRackBomService>();
        if (bomService is null)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "Lista de materiales no disponible", "El servicio de BOM no está registrado.");
            return;
        }

        var trigger = sender as Control;
        var wasEnabled = trigger?.IsEnabled ?? false;
        if (trigger is not null)
        {
            trigger.IsEnabled = false;
        }

        _bomLoading = true;
        try
        {
            var bom = await bomService.BuildRackBomAsync(rack.Id);
            if (bom is null)
            {
                CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Warning, "Lista de materiales no disponible", "El rack ya no existe o no tienes permiso para verlo.");
                return;
            }

            var rackId = rack.Id;
            var dialog = new RackBomDialog(bom, ct => bomService.ExportRackBomCsvAsync(rackId, ct), ActualTheme);
            await ShowDialogAsync(dialog);
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo calcular la lista de materiales", ex.Message);
        }
        finally
        {
            _bomLoading = false;
            if (trigger is not null)
            {
                trigger.IsEnabled = wasEnabled;
            }
        }
    }
}
