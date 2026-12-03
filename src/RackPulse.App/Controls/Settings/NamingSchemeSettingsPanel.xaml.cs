using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Settings;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Controls.Settings;

/// <summary>
/// Panel del esquema de nombres (P3 · ORC-224) para <c>SettingsPage</c>. Se autoabastece: resuelve su
/// <see cref="NamingSchemeSettingsViewModel"/> del contenedor (o lo crea con <see cref="ActivatorUtilities"/> si aún no está
/// registrado), lo carga al mostrarse y bloquea Guardar/Restablecer sin <see cref="Permission.EditRacks"/>
/// (<see cref="PageGate"/> + <see cref="PermissionUiHelper"/>). El backend vuelve a comprobar el permiso y registra Actividad.
/// </summary>
public sealed partial class NamingSchemeSettingsPanel : UserControl
{
    private const string EditAction = "cambiar el esquema de nombres";
    private readonly PageGate _gate;
    private bool _canEdit = true;
    private bool _loadedOnce;

    public NamingSchemeSettingsPanel()
        : this(ResolveViewModel())
    {
    }

    /// <summary>Crea el panel con un ViewModel concreto (p. ej. el que expone <c>SettingsViewModel</c>).</summary>
    /// <param name="viewModel">ViewModel.</param>
    public NamingSchemeSettingsPanel(NamingSchemeSettingsViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        _gate = new PageGate(this);
        _gate.Changed += async (_, _) => await RefreshPermissionsAsync();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += NamingSchemeSettingsPanel_Loaded;
        UpdateButtons();
    }

    /// <summary>ViewModel del panel.</summary>
    public NamingSchemeSettingsViewModel ViewModel { get; }

    /// <summary>Recarga las reglas (p. ej. al cambiar la organización activa).</summary>
    /// <returns>Tarea.</returns>
    public async Task ReloadAsync()
    {
        await ViewModel.LoadAsync();
        await RefreshPermissionsAsync();
    }

    private static NamingSchemeSettingsViewModel ResolveViewModel() =>
        App.Services.GetService<NamingSchemeSettingsViewModel>()
        ?? ActivatorUtilities.CreateInstance<NamingSchemeSettingsViewModel>(App.Services);

    private async void NamingSchemeSettingsPanel_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_loadedOnce)
        {
            _loadedOnce = true;
            await ViewModel.LoadAsync();
        }

        await RefreshPermissionsAsync();
    }

    private async Task RefreshPermissionsAsync()
    {
        try
        {
            await _gate.RefreshAsync();
            _canEdit = await _gate.CanAsync(Permission.EditRacks, ResourceScopeTarget.Organization);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"NamingSchemeSettingsPanel: error al comprobar permisos: {ex}");
            _canEdit = true; // el backend vuelve a comprobarlo
        }

        UpdateButtons();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NamingSchemeSettingsViewModel.CanSave) or nameof(NamingSchemeSettingsViewModel.CanReset)
            or nameof(NamingSchemeSettingsViewModel.IsBusy))
        {
            UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        SaveButton.IsEnabled = _canEdit && ViewModel.CanSave;
        ResetButton.IsEnabled = _canEdit && ViewModel.CanReset;
        var denied = _canEdit ? null : _gate.DeniedReason(Permission.EditRacks, EditAction);
        ToolTipService.SetToolTip(SaveButton, denied ?? "Guarda las reglas modificadas (queda registrado en Actividad)");
        ToolTipService.SetToolTip(ResetButton, denied ?? "Vuelve a los prefijos por defecto (SW, RT, PP, SRV, UPS, FW, ACC, PC, AP, CAM, PRN, EQ, RACK, R)");
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, EditAction))
        {
            return;
        }

        var result = await ViewModel.SaveAsync();
        if (result.Succeeded)
        {
            CommandFeedback.Show(FeedbackInfoBar, InfoBarSeverity.Success, "Esquema guardado", "Los nuevos nombres se aplicarán a los próximos equipos, racks y tomas.");
        }
        else
        {
            CommandFeedback.ShowErrors(FeedbackInfoBar, result);
        }
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, EditAction))
        {
            return;
        }

        if (XamlRoot is { } root)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
                RequestedTheme = ActualTheme,
                Title = "Restablecer el esquema de nombres",
                Content = new TextBlock
                {
                    Text = ViewModel.OrganizationId is null
                        ? "Las reglas globales volverán a los valores por defecto. Los nombres ya asignados no cambian."
                        : "Se eliminarán las reglas propias de la organización activa y volverá a usar las reglas globales. Los nombres ya asignados no cambian.",
                    TextWrapping = TextWrapping.WrapWholeWords,
                },
                PrimaryButtonText = "Restablecer",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        var result = await ViewModel.ResetAsync();
        if (result.Succeeded)
        {
            CommandFeedback.Show(FeedbackInfoBar, InfoBarSeverity.Success, "Valores por defecto restablecidos", "El esquema de nombres vuelve a los prefijos por defecto.");
        }
        else
        {
            CommandFeedback.ShowErrors(FeedbackInfoBar, result);
        }
    }
}
