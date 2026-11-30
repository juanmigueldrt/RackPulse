using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace RackPulse.App.Dialogs;

/// <summary>Fila de la tabla de materiales del diálogo BOM (textos ya formateados).</summary>
public sealed class RackBomGroupRow
{
    /// <summary>Fabricante («—» si no consta).</summary>
    public string Manufacturer { get; init; } = string.Empty;
    /// <summary>Modelo.</summary>
    public string Model { get; init; } = string.Empty;
    /// <summary>Categoría del equipo.</summary>
    public string Category { get; init; } = string.Empty;
    /// <summary>Cantidad.</summary>
    public string Quantity { get; init; } = "0";
    /// <summary>U por unidad.</summary>
    public string UnitsPerDevice { get; init; } = "0";
    /// <summary>U totales.</summary>
    public string TotalUnits { get; init; } = "0";
    /// <summary>Nombres de los equipos del grupo.</summary>
    public string DeviceNames { get; init; } = string.Empty;
}

/// <summary>Fila del desglose de puertos y cables por medio físico.</summary>
public sealed class RackBomMediumRow
{
    /// <summary>Medio.</summary>
    public string Medium { get; init; } = string.Empty;
    /// <summary>Puertos totales.</summary>
    public string TotalPorts { get; init; } = "0";
    /// <summary>Puertos usados.</summary>
    public string UsedPorts { get; init; } = "0";
    /// <summary>Puertos libres.</summary>
    public string FreePorts { get; init; } = "0";
    /// <summary>Latiguillos.</summary>
    public string PatchCables { get; init; } = "0";
    /// <summary>Cableado estructurado.</summary>
    public string StructuredCables { get; init; } = "0";
}

/// <summary>Fila de cables por categoría.</summary>
public sealed class RackBomCategoryRow
{
    /// <summary>Categoría.</summary>
    public string Category { get; init; } = string.Empty;
    /// <summary>Número de cables.</summary>
    public string Count { get; init; } = "0";
}

/// <summary>
/// Lista de materiales de un rack (P2 · ORC-214): KPIs (equipos, U, puertos, latiguillos, estructurado), materiales
/// agrupados por fabricante/modelo/categoría/U, desglose por medio y por categoría de cable. «Exportar CSV» llama a
/// <c>IRackBomService.ExportRackBomCsvAsync</c> (callback del constructor), abre el <see cref="FileSavePicker"/> nativo
/// inicializado con el HWND de la ventana principal y guarda los bytes; el diálogo sigue abierto y muestra el resultado
/// en su propia <see cref="InfoBar"/>. El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class RackBomDialog : ContentDialog
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    private readonly Func<CancellationToken, Task<CsvExportResult?>> _exportCsv;
    private bool _exporting;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="bom">BOM ya calculada.</param>
    /// <param name="exportCsv">Genera el CSV de la BOM (normalmente <c>IRackBomService.ExportRackBomCsvAsync</c>).</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public RackBomDialog(RackBomDto bom, Func<CancellationToken, Task<CsvExportResult?>> exportCsv, ElementTheme theme)
    {
        Bom = bom ?? throw new ArgumentNullException(nameof(bom));
        _exportCsv = exportCsv ?? throw new ArgumentNullException(nameof(exportCsv));
        InitializeComponent();
        RequestedTheme = theme;
        Render(bom);
    }

    /// <summary>BOM mostrada.</summary>
    public RackBomDto Bom { get; }

    /// <summary>Ruta del último CSV guardado, o nulo.</summary>
    public string? SavedFilePath { get; private set; }

    private void Render(RackBomDto bom)
    {
        RackNameText.Text = $"{bom.RackName} · {bom.RackHeightU}U";
        LocationText.Text = string.IsNullOrWhiteSpace(bom.LocationPath) ? "Sin ubicación" : bom.LocationPath;
        GeneratedText.Text = "Generado " + bom.GeneratedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Es);

        var deviceCount = RackBomCsvLayout.DeviceCount(bom);
        var freeU = RackBomCsvLayout.FreeUnits(bom);
        var occupancy = RackBomCsvLayout.OccupancyPercent(bom);
        var c = bom.Connections;
        var freePorts = Math.Max(0, c.TotalPorts - c.UsedPorts);

        DevicesKpi.Text = N(deviceCount);
        GroupsKpi.Text = bom.DeviceGroups.Count == 1 ? "1 referencia" : $"{N(bom.DeviceGroups.Count)} referencias";
        UnitsKpi.Text = $"{N(bom.UsedUnits)} / {N(bom.RackHeightU)}";
        FreeUnitsKpi.Text = freeU == 1 ? "1 U libre" : $"{N(freeU)} U libres";
        PortsKpi.Text = $"{N(c.UsedPorts)} / {N(c.TotalPorts)}";
        FreePortsKpi.Text = freePorts == 1 ? "1 libre" : $"{N(freePorts)} libres";
        PatchKpi.Text = N(c.PatchCableCount);
        StructuredKpi.Text = N(c.StructuredCablingCount);

        OccupancyBar.Value = occupancy;
        OccupancyText.Text = occupancy.ToString("0.0", Es) + " %";

        GroupsList.ItemsSource = bom.DeviceGroups
            .Select(g => new RackBomGroupRow
            {
                Manufacturer = string.IsNullOrWhiteSpace(g.Manufacturer) ? "—" : g.Manufacturer,
                Model = string.IsNullOrWhiteSpace(g.Model) ? "(sin modelo)" : g.Model,
                Category = RackBomCsvLayout.KindLabel(g.Kind),
                Quantity = N(g.Quantity),
                UnitsPerDevice = N(g.UnitsPerDevice),
                TotalUnits = N(g.TotalUnits),
                DeviceNames = string.Join(", ", g.DeviceNames),
            })
            .ToList();
        GroupsEmptyText.Visibility = bom.DeviceGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TotalQuantityText.Text = N(deviceCount);
        TotalUnitsText.Text = N(bom.DeviceGroups.Sum(g => g.TotalUnits));

        MediumList.ItemsSource = c.ByMedium
            .Select(m => new RackBomMediumRow
            {
                Medium = RackBomCsvLayout.MediumLabel(m.Medium),
                TotalPorts = N(m.TotalPorts),
                UsedPorts = N(m.UsedPorts),
                FreePorts = N(Math.Max(0, m.TotalPorts - m.UsedPorts)),
                PatchCables = N(m.PatchCables),
                StructuredCables = N(m.StructuredCables),
            })
            .ToList();
        MediumEmptyText.Visibility = c.ByMedium.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        CategoryList.ItemsSource = c.ByCategory
            .Select(kv => new RackBomCategoryRow { Category = kv.Key, Count = N(kv.Value) })
            .ToList();
        CategoryPanel.Visibility = c.ByCategory.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ExportButton_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // El diálogo sigue abierto: el resultado se muestra en su InfoBar.
        args.Cancel = true;
        if (_exporting)
        {
            return;
        }

        var deferral = args.GetDeferral();
        _exporting = true;
        IsPrimaryButtonEnabled = false;
        BusyBar.Visibility = Visibility.Visible;
        ExportInfoBar.IsOpen = false;
        try
        {
            if (App.MainWindow is not { } window)
            {
                ShowResult(InfoBarSeverity.Error, "No se pudo exportar", "No hay ventana principal para el selector de archivos.");
                return;
            }

            var csv = await _exportCsv(CancellationToken.None);
            if (csv is null)
            {
                ShowResult(InfoBarSeverity.Warning, "Exportación no disponible", "El rack ya no existe o no tienes permiso para verlo.");
                return;
            }

            var file = await PickTargetAsync(window, csv.SuggestedFileName);
            if (file is null)
            {
                return;
            }

            await FileIO.WriteBytesAsync(file, csv.Content);
            SavedFilePath = file.Path;
            var message = csv.Truncated
                ? $"{file.Path} (truncado a {N(csv.RowCount)} filas)"
                : file.Path;
            ShowResult(csv.Truncated ? InfoBarSeverity.Warning : InfoBarSeverity.Success, "BOM exportada a CSV", message);
        }
        catch (Exception ex)
        {
            ShowResult(InfoBarSeverity.Error, "No se pudo exportar la BOM", ex.Message);
        }
        finally
        {
            BusyBar.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = true;
            _exporting = false;
            deferral.Complete();
        }
    }

    private static async Task<StorageFile?> PickTargetAsync(Window hostWindow, string suggestedFileName)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName),
            DefaultFileExtension = ".csv",
        };
        picker.FileTypeChoices.Add("CSV (separado por punto y coma)", new List<string> { ".csv" });

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(hostWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        return await picker.PickSaveFileAsync();
    }

    private void ShowResult(InfoBarSeverity severity, string title, string message)
    {
        ExportInfoBar.Severity = severity;
        ExportInfoBar.Title = title;
        ExportInfoBar.Message = message;
        ExportInfoBar.IsOpen = true;
    }

    private static string N(int value) => value.ToString("N0", Es);
}
