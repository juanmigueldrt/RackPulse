using Microsoft.UI.Xaml;
using RackPulse.App.Services;
using RackPulse.Contracts.Reports;

namespace RackPulse.App.Views;

/// <summary>Exportación PDF del rack (P1 · ORC-209): selector de Windows + InfoBar con «Abrir PDF».</summary>
public sealed partial class RackDetailPage
{
    private async void ExportPdfButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Rack is not { } rack)
        {
            return;
        }

        await PdfExportPresenter.ExportAsync(StatusInfoBar, ExportPdfButton, PdfReportScopeKind.Rack, rack.Id.Value, rack.Name);
    }
}
