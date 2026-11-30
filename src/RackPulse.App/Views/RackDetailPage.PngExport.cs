using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;

namespace RackPulse.App.Views;

/// <summary>
/// Exportación de la imagen PNG del rack (P2 · ORC-215): captura el marco del bastidor (<c>RackFrameCard</c>: lienzo +
/// leyenda, tal como se ve con el zoom y desplazamiento actuales) y lo guarda con el selector de Windows; el resultado
/// se muestra en la <c>StatusInfoBar</c> con «Abrir imagen».
/// </summary>
public sealed partial class RackDetailPage
{
    private async void OnExportRackPngClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Rack is not { } rack)
        {
            return;
        }

        var trigger = sender as Control;
        var wasEnabled = trigger?.IsEnabled ?? false;
        if (trigger is not null)
        {
            trigger.IsEnabled = false;
        }

        try
        {
            StatusInfoBar.IsOpen = false;
            var result = await RackPngExportHelper.ExportElementToPngAsync(RackFrameCard, rack.Name, XamlRoot);
            RackPngExportHelper.ShowExportFeedback(StatusInfoBar, result);
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo exportar la imagen", ex.Message);
        }
        finally
        {
            if (trigger is not null)
            {
                trigger.IsEnabled = wasEnabled;
            }
        }
    }
}
