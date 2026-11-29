using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views;

/// <summary>
/// Bloqueo por permisos del detalle de rack (P1 · ORC-210): la barra del rack se deshabilita con tooltip explicativo
/// cuando el usuario no puede editar este rack (cascada Organización → Local → Planta → Sala → Rack), y cada acción de
/// escritura (menú contextual, traza, ficha del equipo) se comprueba antes de abrir su diálogo. Se reevalúa sola al
/// cambiar de usuario (<see cref="ICurrentUserService.CurrentUserChanged"/>).
/// </summary>
public sealed partial class RackDetailPage
{
    private PermissionUiHelper? _permissionUi;

    private ResourceScopeTarget? CurrentRackTarget()
        => ViewModel.CurrentRackId is { } id ? ResourceScopeTarget.Of(id) : null;

    private async Task ApplyPermissionsAsync()
    {
        if (_permissionUi is null)
        {
            _permissionUi = PermissionUiHelper.TryCreate();
            if (_permissionUi is null)
            {
                return; // datos simulados: sin restricciones
            }

            _permissionUi.Register(AddDeviceButton, Permission.EditRacks, CurrentRackTarget, "añadir equipos a este rack");
            if (RackMoreButton.Flyout is MenuFlyout menu)
            {
                foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
                {
                    if (item.Text.StartsWith("Editar rack", StringComparison.Ordinal))
                    {
                        _permissionUi.Register(item, Permission.EditRacks, CurrentRackTarget, "editar este rack");
                    }
                    else if (item.Text.Contains("JSON", StringComparison.Ordinal))
                    {
                        _permissionUi.Register(item, Permission.ImportExport, CurrentRackTarget, "exportar este rack");
                    }
                }
            }
        }

        try
        {
            await _permissionUi.RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: error al aplicar permisos: {ex}");
        }
    }

    private void DisposePermissions()
    {
        _permissionUi?.Dispose();
        _permissionUi = null;
    }

    /// <summary>Comprueba el permiso sobre el rack actual; si falta, lo explica en la InfoBar y devuelve falso.</summary>
    private async Task<bool> EnsureAllowedAsync(Permission required, string action)
    {
        if (_permissionUi is null || await _permissionUi.CanAsync(required, CurrentRackTarget()))
        {
            return true;
        }

        CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Warning, "Permiso denegado", PermissionUiHelper.DeniedReason(_permissionUi.CurrentUser, required, action));
        return false;
    }
}
