using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Library;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Library;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Library;

/// <summary>
/// Librería de dispositivos (ORC-190, D22/L22): tabla UniFi de plantillas con miniatura de chasis,
/// búsqueda, filtro por tipo y acciones Editar / Duplicar / Eliminar. Editar y «Nueva plantilla»
/// abren <see cref="DeviceTemplateEditorDialog"/> (D23/L23). Editar o eliminar una plantilla con equipos montados
/// pide confirmación con <see cref="TemplateImpactDialog"/> (ORC-219).
/// </summary>
public sealed partial class DeviceLibraryPage : Page
{
    private readonly PageGate _gate;
    private bool _dialogOpen;

    public DeviceLibraryPage()
    {
        ViewModel = App.Services.GetRequiredService<DeviceLibraryViewModel>();
        InitializeComponent();
        _gate = new PageGate(this).Add(NewTemplateButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, "crear plantillas de la librería");
    }

    public DeviceLibraryViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void OnNewTemplateClick(object sender, RoutedEventArgs e) => await ShowEditorAsync(null);

    private async Task DeleteRowAsync(DeviceTemplateRowItem row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            // ORC-219: si hay equipos montados desde la plantilla se muestra el aviso de impacto en lugar de la
            // confirmación simple. Un único ContentDialog cada vez: este flujo es secuencial y _dialogOpen lo protege.
            var (impact, failed) = await ViewModel.GetImpactAsync(row.Template.Id);
            if (failed || XamlRoot is null)
            {
                return;
            }

            ContentDialog confirm = impact is { HasImpact: true }
                ? new TemplateImpactDialog(impact, TemplateImpactAction.Delete, this) { XamlRoot = XamlRoot }
                : new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
                    RequestedTheme = ActualTheme,
                    Title = "Eliminar plantilla",
                    Content = $"¿Eliminar la plantilla «{row.Vendor} {row.Model}» de la librería? Los equipos ya colocados en racks no se modifican.",
                    PrimaryButtonText = "Eliminar",
                    CloseButtonText = "Cancelar",
                    DefaultButton = ContentDialogButton.Close,
                    PrimaryButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
                };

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

    /// <summary>
    /// Abre el editor de plantilla. Al editar una plantilla existente (ORC-219), el editor solo valida y cierra con el
    /// borrador; aquí, con el editor YA cerrado, se consulta el impacto y, si hay equipos montados, se abre
    /// <see cref="TemplateImpactDialog"/>. Nunca hay dos <see cref="ContentDialog"/> abiertos a la vez (WinUI 3 lanza
    /// <c>COMException</c>): cada <c>ShowAsync()</c> se espera antes de abrir el siguiente.
    /// </summary>
    private async Task ShowEditorAsync(DeviceTemplateRowItem? row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            DeviceTemplateDto? draft = null;
            while (XamlRoot is not null)
            {
                var editor = new DeviceTemplateEditorDialog(ViewModel.LibraryService, row?.Template, this, draft)
                {
                    XamlRoot = XamlRoot,
                };

                if (await editor.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }

                // Plantilla nueva: el editor ya la ha guardado (no puede estar en uso).
                if (row is null)
                {
                    if (editor.SavedTemplate is { } created)
                    {
                        ViewModel.Upsert(created);
                    }

                    return;
                }

                if (editor.PendingTemplate is not { } pending)
                {
                    return;
                }

                draft = pending;

                // El editor ya está cerrado: es seguro consultar y, si procede, abrir el aviso de impacto.
                var (impact, failed) = await ViewModel.GetImpactAsync(row.Template.Id);
                if (failed)
                {
                    return;
                }

                if (impact is { HasImpact: true })
                {
                    if (XamlRoot is null)
                    {
                        return;
                    }

                    var warning = new TemplateImpactDialog(impact, TemplateImpactAction.Edit, this, offerBackToEditor: true)
                    {
                        XamlRoot = XamlRoot,
                    };

                    var choice = await warning.ShowAsync();
                    if (choice == ContentDialogResult.Secondary)
                    {
                        // «Volver al editor»: se reabre con el borrador preservado (el aviso ya ha cerrado).
                        continue;
                    }

                    if (choice != ContentDialogResult.Primary)
                    {
                        // «Cancelar»: la plantilla queda intacta en BD.
                        return;
                    }
                }

                await ViewModel.SaveEditedAsync(pending);
                return;
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    // ===== ORC-254/255: cabecera (Exportar / Importar JSON) y menú ⋮ / clic derecho por plantilla =====

    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, RackPulse.Contracts.Export.CsvExportEntityKind.Templates);

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ExportInfoBar, RackPulse.Contracts.Export.JsonExportKind.Templates);

    private async void OnImportJsonClick(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "importar plantillas"))
        {
            return;
        }

        if (await JsonExportUiHelper.ImportTemplatesAsync(this, ExportInfoBar))
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
    }

    private IEnumerable<RowAction>? ActionsFor(object tag)
    {
        if (tag is not DeviceTemplateRowItem row)
        {
            return null;
        }

        return new[]
        {
            new RowAction("RowAction_Edit", "Editar…", "", () => Guard(() => ShowEditorAsync(row))),
            new RowAction("RowAction_Duplicate", "Duplicar", "", () => Guard(() => ViewModel.DuplicateAsync(row))),
            new RowAction("RowAction_ExportJson", "Exportar JSON…", "", () => JsonExportUiHelper.ExportAsync(this, ExportInfoBar, RackPulse.Contracts.Export.JsonExportKind.Templates, row.Template.Id.Value)),
            new RowAction("RowAction_Delete", "Eliminar", "", () => Guard(() => DeleteRowAsync(row)), SeparatorBefore: true),
        };
    }

    private async Task Guard(Func<Task> action)
    {
        if (await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "modificar la librería de dispositivos"))
        {
            await action();
        }
    }

    private void RowMore_Click(object sender, RoutedEventArgs e) => RowActionMenu.ShowAtButton(sender, ActionsFor, ExportInfoBar);

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e) => RowActionMenu.ShowAtPointer(sender, e, ActionsFor, ExportInfoBar);

    // P1 · ORC-210: la librería es de la organización (EditRacks).
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditRacks, _ => ResourceScopeTarget.Organization, "modificar la librería de dispositivos");
}
