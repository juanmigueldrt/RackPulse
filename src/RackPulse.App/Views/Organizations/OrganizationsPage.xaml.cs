using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Services.CommandPalette;
using RackPulse.App.ViewModels.Organizations;
using RackPulse.Contracts;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Organizations;

/// <summary>
/// Gestión de organizaciones (P3 · ORC-229): tarjetas con uso (locales, racks, proyectos), badges «Activa» / «Por
/// defecto» y acciones Activar, Crear, Editar y Eliminar. Crear/editar/eliminar exigen <see cref="Permission.ManageUsers"/>
/// sobre la organización (<see cref="PageGate"/>; la seguridad real está en <c>SqliteOrganizationService</c>). Activar no
/// requiere permisos de gestión.
/// </summary>
public sealed partial class OrganizationsPage : Page
{
    private const string ManageAction = "gestionar organizaciones";

    private readonly PageGate _gate;

    public OrganizationsPage()
    {
        ViewModel = App.Services.GetRequiredService<OrganizationsViewModel>();
        InitializeComponent();
        _gate = new PageGate(this).Add(CreateButton, Permission.ManageUsers, () => ResourceScopeTarget.Organization, ManageAction);
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += (_, _) => ViewModel.Attach();
        Unloaded += (_, _) => ViewModel.Detach();
    }

    public OrganizationsViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Attach();
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OrganizationsPage: error al cargar organizaciones: {ex}");
        }

        // P3 · ORC-226: «Nueva organización» desde la paleta Ctrl+K.
        if (e.Parameter is CommandPaletteIntent { ActionId: CommandPaletteActionIds.CreateOrganization })
        {
            CommandPaletteIntent.RunWhenLoaded(this, () =>
            {
                Create_Click(this, new RoutedEventArgs());
                return Task.CompletedTask;
            });
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OrganizationsViewModel.StatusIsError) or nameof(OrganizationsViewModel.StatusText))
        {
            StatusBar.Severity = ViewModel.StatusIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        }
    }

    private void StatusBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.DismissStatusCommand.Execute(null);

    private async void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrganizationRowItem item })
        {
            try
            {
                await ViewModel.ActivateCommand.ExecuteAsync(item);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OrganizationsPage: error al activar la organización: {ex}");
            }
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, ManageAction))
        {
            return;
        }

        await ShowEditorAsync(null);
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrganizationRowItem item })
        {
            await EditAsync(item);
        }
    }

    private async Task EditAsync(OrganizationRowItem item)
    {
        if (!await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, ManageAction))
        {
            return;
        }

        await ShowEditorAsync(item);
    }

    private async Task ShowEditorAsync(OrganizationRowItem? item)
    {
        var dialog = new OrganizationEditDialog(ViewModel.Service, item?.Organization, ViewModel.AllOrganizations, ActualTheme)
        {
            XamlRoot = XamlRoot,
        };
        await CommandFeedback.ShowSafeAsync(dialog);
        if (dialog.Result is { Succeeded: true, Value: { } saved })
        {
            try
            {
                await ViewModel.OnSavedAsync(saved, created: item is null);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OrganizationsPage: error al refrescar tras guardar: {ex}");
            }
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrganizationRowItem item })
        {
            await DeleteAsync(item);
        }
    }

    private async Task DeleteAsync(OrganizationRowItem item)
    {
        if (!item.CanDelete)
        {
            // Protegida (última organización): feedback claro en lugar de silencio.
            ExportInfoBar.Severity = InfoBarSeverity.Error;
            ExportInfoBar.Message = item.DeleteToolTip;
            ExportInfoBar.IsOpen = true;
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, ManageAction))
        {
            return;
        }

        if (XamlRoot is null)
        {
            return;
        }

        var confirmed = await ConfirmDeleteOrgAsync(item);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await ViewModel.DeleteAsync(item);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OrganizationsPage: error al eliminar la organización: {ex}");
        }
    }

    private async Task<bool> ConfirmDeleteOrgAsync(OrganizationRowItem item)
    {
        OrganizationDeleteSummary? summary = null;
        try
        {
            summary = await ViewModel.Service.GetDeleteSummaryAsync(item.Id);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OrganizationsPage: error al obtener resumen de borrado: {ex}");
        }

        var message = BuildDeleteMessage(item.Name, summary);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Eliminar organización",
            Content = new ScrollViewer
            {
                MaxHeight = 360,
                Content = new TextBlock
                {
                    Text = message,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
                },
                Style = (Style)Application.Current.Resources["RpDialogScrollViewerStyle"],
            },
            PrimaryButtonText = "Eliminar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private static string BuildDeleteMessage(string orgName, OrganizationDeleteSummary? s)
    {
        if (s is null || (s.Sites == 0 && s.Racks == 0 && s.Projects == 0 && s.Tags == 0 && s.DiscoveryRuns == 0 && s.SnmpProfiles == 0))
            return $"¿Eliminar «{orgName}»? Esta acción no se puede deshacer.";

        var parts = new System.Text.StringBuilder();
        parts.AppendLine($"¿Eliminar «{orgName}»? Se borrarán también:");
        if (s.Sites > 0) parts.AppendLine($"  · {Pl(s.Sites, "local", "locales")}");
        if (s.Floors > 0) parts.AppendLine($"  · {Pl(s.Floors, "planta", "plantas")}");
        if (s.Racks > 0) parts.AppendLine($"  · {Pl(s.Racks, "rack", "racks")}");
        if (s.Devices > 0) parts.AppendLine($"  · {Pl(s.Devices, "equipo", "equipos")}");
        if (s.Projects > 0) parts.AppendLine($"  · {Pl(s.Projects, "proyecto", "proyectos")}");
        if (s.Tags > 0) parts.AppendLine($"  · {Pl(s.Tags, "etiqueta", "etiquetas")}");
        if (s.SnmpProfiles > 0) parts.AppendLine($"  · {Pl(s.SnmpProfiles, "perfil SNMP", "perfiles SNMP")}");
        if (s.DiscoveryRuns > 0) parts.AppendLine($"  · {Pl(s.DiscoveryRuns, "ejecución de descubrimiento", "ejecuciones de descubrimiento")}");
        parts.Append("Esta acción no se puede deshacer.");
        return parts.ToString();
    }

    private static string Pl(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    // ===== ORC-254/255: cabecera (Exportar) y menú ⋮ / clic derecho =====

    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, RackPulse.Contracts.Export.CsvExportEntityKind.Organizations);

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ExportInfoBar, RackPulse.Contracts.Export.JsonExportKind.Organizations);

    private IEnumerable<RowAction>? ActionsFor(object tag)
    {
        if (tag is not OrganizationRowItem item)
        {
            return null;
        }

        return new[]
        {
            new RowAction("RowAction_Edit", "Editar…", "", () => EditAsync(item)),
            new RowAction("RowAction_ExportJson", "Exportar JSON…", "", () => JsonExportUiHelper.ExportAsync(this, ExportInfoBar, RackPulse.Contracts.Export.JsonExportKind.Organizations, item.Organization.Id.Value)),
            new RowAction("RowAction_Delete", "Eliminar", "", () => DeleteAsync(item), SeparatorBefore: true),
        };
    }

    private void RowMore_Click(object sender, RoutedEventArgs e) => RowActionMenu.ShowAtButton(sender, ActionsFor, ExportInfoBar);

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e) => RowActionMenu.ShowAtPointer(sender, e, ActionsFor, ExportInfoBar);

    private void EditButton_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.ManageUsers, _ => ResourceScopeTarget.Organization, ManageAction);

    private void DeleteButton_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        // Protección de negocio (por defecto, activa o con datos) antes que permisos: deshabilitado con el motivo en el tooltip.
        if (button.Tag is OrganizationRowItem { CanDelete: false } item)
        {
            button.IsEnabled = false;
            ToolTipService.SetToolTip(button, item.DeleteToolTip);
            return;
        }

        button.IsEnabled = true;
        _gate.AddRow(sender, Permission.ManageUsers, _ => ResourceScopeTarget.Organization, "eliminar organizaciones");
    }
}
