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
/// Al pulsar «Guardar»:
/// <list type="bullet">
/// <item>Plantilla nueva: valida y guarda con <see cref="IDeviceLibraryService.SaveTemplateAsync"/> (<see cref="SavedTemplate"/>).</item>
/// <item>
/// Plantilla existente (ORC-219): solo valida y cierra devolviendo el borrador en <see cref="PendingTemplate"/>, sin guardar.
/// El llamador consulta <see cref="IDeviceLibraryService.GetTemplateImpactAsync"/> y, si hay impacto, abre
/// <c>TemplateImpactDialog</c> <b>después</b> de que este diálogo haya cerrado (WinUI 3 no admite dos
/// <see cref="ContentDialog"/> abiertos a la vez). Mientras está abierto, una <see cref="InfoBar"/> informa del uso.
/// </item>
/// </list>
/// El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class DeviceTemplateEditorDialog : ContentDialog
{
    /// <param name="libraryService">Servicio con el que se guarda.</param>
    /// <param name="existing">Plantilla a editar, o nulo para crear.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (la página).</param>
    /// <param name="draft">Borrador sin guardar con el que reabrir el editor (ORC-219), o nulo.</param>
    public DeviceTemplateEditorDialog(IDeviceLibraryService libraryService, DeviceTemplateDto? existing, FrameworkElement themeScope, DeviceTemplateDto? draft = null)
    {
        ArgumentNullException.ThrowIfNull(libraryService);
        ArgumentNullException.ThrowIfNull(themeScope);

        ViewModel = new DeviceTemplateEditorViewModel(libraryService, existing, draft);
        InitializeComponent();

        RequestedTheme = themeScope.ActualTheme;
        Title = ViewModel.DialogTitle;
        FaceCanvas.ViewModel = ViewModel;
        SyncFaceToggles();
        Opened += OnOpened;
        Loaded += OnLoadedFitToWindow;
        Closed += OnClosedDetachWindowFit;
    }

    /// <summary>Ancho preferido del contenido del editor (diseño D23).</summary>
    private const double PreferredEditorWidth = 1080;

    /// <summary>Ancho mínimo útil: ficha técnica (300) + separador + columna de rejilla razonable.</summary>
    private const double MinimumEditorWidth = 640;

    /// <summary>
    /// Holgura horizontal fuera de <c>EditorRoot</c>: canal de scrollbar (16) + padding del
    /// ContentDialog (2 × 24) + borde y margen de seguridad respecto al borde de la ventana.
    /// </summary>
    private const double DialogChromeWidth = 112;

    private XamlRoot? _fitRoot;

    private void OnLoadedFitToWindow(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is not null && !ReferenceEquals(_fitRoot, XamlRoot))
        {
            if (_fitRoot is not null)
            {
                _fitRoot.Changed -= OnXamlRootChanged;
            }

            _fitRoot = XamlRoot;
            _fitRoot.Changed += OnXamlRootChanged;
        }

        FitToWindow();
    }

    private void OnClosedDetachWindowFit(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        if (_fitRoot is not null)
        {
            _fitRoot.Changed -= OnXamlRootChanged;
            _fitRoot = null;
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    /// <summary>
    /// Ajusta el ancho del editor a la ventana: 1080 px si cabe; si no (p. ej. 1280 × 800 con escalado),
    /// lo reduce para que la columna de la rejilla (*) se estreche en vez de recortar controles.
    /// </summary>
    private void FitToWindow()
    {
        if (XamlRoot is null)
        {
            return;
        }

        var available = XamlRoot.Size.Width - DialogChromeWidth;
        EditorRoot.Width = Math.Max(MinimumEditorWidth, Math.Min(PreferredEditorWidth, available));
    }

    /// <summary>ViewModel del editor.</summary>
    public DeviceTemplateEditorViewModel ViewModel { get; }

    /// <summary>Plantilla nueva guardada tras pulsar «Guardar», o nulo si se canceló o era una edición.</summary>
    public DeviceTemplateDto? SavedTemplate { get; private set; }

    /// <summary>
    /// Borrador validado y <b>no guardado</b> de una plantilla existente tras pulsar «Guardar» (ORC-219), o nulo.
    /// El llamador decide si guardarlo tras consultar el impacto.
    /// </summary>
    public DeviceTemplateDto? PendingTemplate { get; private set; }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        VendorBox.Focus(FocusState.Programmatic);
        await ViewModel.LoadImpactNoticeAsync();
    }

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

            if (!ViewModel.IsNew)
            {
                // ORC-219: no se guarda aquí; la página consulta el impacto cuando este diálogo ya ha cerrado.
                var draft = ViewModel.TryBuildDraft();
                if (draft is null)
                {
                    args.Cancel = true;
                    return;
                }

                PendingTemplate = draft;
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
