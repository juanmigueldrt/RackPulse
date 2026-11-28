using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Library;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Controls.Library;

/// <summary>
/// Modal crear / editar plantilla de dispositivo (ORC-190, D23 / L23): ficha técnica, conmutador
/// Front/Back, barra de puertos y rejilla arrastrable <see cref="DeviceFaceEditorCanvas"/>.
/// Al pulsar «Guardar» valida y guarda con <see cref="IDeviceLibraryService.SaveTemplateAsync"/>.
/// El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class DeviceTemplateEditorDialog : ContentDialog
{
    /// <param name="libraryService">Servicio con el que se guarda.</param>
    /// <param name="existing">Plantilla a editar, o nulo para crear.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (la página).</param>
    public DeviceTemplateEditorDialog(IDeviceLibraryService libraryService, DeviceTemplateDto? existing, FrameworkElement themeScope)
    {
        ArgumentNullException.ThrowIfNull(libraryService);
        ArgumentNullException.ThrowIfNull(themeScope);

        ViewModel = new DeviceTemplateEditorViewModel(libraryService, existing);
        InitializeComponent();

        RequestedTheme = themeScope.ActualTheme;
        Title = ViewModel.DialogTitle;
        FaceCanvas.ViewModel = ViewModel;
        SyncFaceToggles();
        Opened += (_, _) => VendorBox.Focus(FocusState.Programmatic);
    }

    /// <summary>ViewModel del editor.</summary>
    public DeviceTemplateEditorViewModel ViewModel { get; }

    /// <summary>Plantilla guardada tras pulsar «Guardar», o nulo si se canceló.</summary>
    public DeviceTemplateDto? SavedTemplate { get; private set; }

    /// <summary>Opacidad del panel de propiedades del puerto: atenuado sin selección.</summary>
    public double SelectionOpacity(bool hasSelection) => hasSelection ? 1.0 : 0.5;

    private void OnFrontToggleClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SetFaceCommand.Execute(nameof(RackFace.Front));
        SyncFaceToggles();
    }

    private void OnBackToggleClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SetFaceCommand.Execute(nameof(RackFace.Back));
        SyncFaceToggles();
    }

    /// <summary>Los ToggleButton se alternan solos al pulsarlos; aquí se fijan al estado real del ViewModel.</summary>
    private void SyncFaceToggles()
    {
        FrontToggle.IsChecked = ViewModel.IsFrontActive;
        BackToggle.IsChecked = ViewModel.IsBackActive;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (ViewModel.IsSaving)
            {
                args.Cancel = true;
                return;
            }

            var saved = await ViewModel.SaveAsync();
            if (saved is null)
            {
                args.Cancel = true;
                return;
            }

            SavedTemplate = saved;
        }
        finally
        {
            deferral.Complete();
        }
    }
}
