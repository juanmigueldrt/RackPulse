using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Library;
using RackPulse.App.ViewModels.Library;

namespace RackPulse.App.Views.Library;

/// <summary>
/// Librería de dispositivos (ORC-190, D22/L22): tabla UniFi de plantillas con miniatura de chasis,
/// búsqueda, filtro por tipo y acciones Editar / Duplicar / Eliminar. Editar y «Nueva plantilla»
/// abren <see cref="DeviceTemplateEditorDialog"/> (D23/L23).
/// </summary>
public sealed partial class DeviceLibraryPage : Page
{
    private bool _dialogOpen;

    public DeviceLibraryPage()
    {
        ViewModel = App.Services.GetRequiredService<DeviceLibraryViewModel>();
        InitializeComponent();
    }

    public DeviceLibraryViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void OnNewTemplateClick(object sender, RoutedEventArgs e) => await ShowEditorAsync(null);

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeviceTemplateRowItem row })
        {
            await ShowEditorAsync(row);
        }
    }

    private async void OnDuplicateClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeviceTemplateRowItem row })
        {
            await ViewModel.DuplicateAsync(row);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DeviceTemplateRowItem row } || _dialogOpen || XamlRoot is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Eliminar plantilla",
            Content = $"¿Eliminar la plantilla «{row.Vendor} {row.Model}» de la librería? Los equipos ya colocados en racks no se modifican.",
            PrimaryButtonText = "Eliminar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
        };

        _dialogOpen = true;
        try
        {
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

    private async Task ShowEditorAsync(DeviceTemplateRowItem? row)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        var dialog = new DeviceTemplateEditorDialog(ViewModel.LibraryService, row?.Template, this)
        {
            XamlRoot = XamlRoot,
        };

        _dialogOpen = true;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && dialog.SavedTemplate is { } saved)
            {
                ViewModel.Upsert(saved);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
