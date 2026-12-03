using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Users;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Users;
using Windows.ApplicationModel.DataTransfer;

namespace RackPulse.App.Controls.Users;

/// <summary>
/// Lista de invitaciones de usuario (P3 · ORC-225) alojada en la pestaña «Invitaciones» de <c>UsersPage</c>:
/// email, rol, estado (Pendiente / Caducada / Aceptada / Revocada), caducidad con días restantes, veces reenviada y
/// acciones por fila (copiar enlace, reenviar +7 días con enlace nuevo, revocar con confirmación). Los datos y comandos
/// pasan por <see cref="UsersViewModel"/> (<see cref="IUserInvitationService"/>, con <c>PermissionGate</c> y
/// <c>ActivityRecorder</c> en el servicio); el gating visual lo aplica <see cref="UsersViewModel.CanManageInvitations"/>.
/// </summary>
public sealed partial class InvitationsPanel : UserControl
{
    private UsersViewModel? _viewModel;
    private bool _busy;

    public InvitationsPanel()
    {
        InitializeComponent();
        StatusFilterCombo.ItemsSource = UsersViewModel.InvitationFilters.Select(f => f.Label).ToList();
        StatusFilterCombo.SelectedIndex = 0;
        Unloaded += (_, _) => Detach();
    }

    /// <summary>Conecta el panel con el ViewModel de la página.</summary>
    /// <param name="viewModel">ViewModel de usuarios.</param>
    public void Attach(UsersViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        Detach();
        _viewModel = viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        InvitationsRepeater.ItemsSource = viewModel.Invitations;
        StatusFilterCombo.SelectedIndex = viewModel.InvitationFilterIndex;
        RenderState();
    }

    /// <summary>Muestra un mensaje en la barra de avisos del panel.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="severity">Gravedad.</param>
    /// <param name="title">Título, o nulo.</param>
    public void ShowFeedback(string message, InfoBarSeverity severity = InfoBarSeverity.Success, string? title = null)
    {
        FeedbackInfoBar.Content = null;
        FeedbackInfoBar.Severity = severity;
        FeedbackInfoBar.Title = title ?? string.Empty;
        FeedbackInfoBar.Message = message;
        FeedbackInfoBar.IsOpen = true;
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UsersViewModel.IsLoadingInvitations)
            or nameof(UsersViewModel.InvitationsFooterText)
            or nameof(UsersViewModel.IsInvitationsEmpty)
            or nameof(UsersViewModel.InvitationsEmptyText))
        {
            RenderState();
        }
    }

    private void RenderState()
    {
        if (_viewModel is null)
        {
            return;
        }

        LoadingRing.IsActive = _viewModel.IsLoadingInvitations;
        LoadingRing.Visibility = _viewModel.IsLoadingInvitations ? Visibility.Visible : Visibility.Collapsed;
        var empty = _viewModel.IsInvitationsEmpty;
        EmptyText.Text = _viewModel.HasInvitationService
            ? _viewModel.InvitationsEmptyText
            : "Las invitaciones solo están disponibles con la base de datos local (no con los datos simulados).";
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        FooterText.Text = _viewModel.InvitationsFooterText;
        FooterText.Visibility = empty || _viewModel.IsLoadingInvitations ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StatusFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is not null && StatusFilterCombo.SelectedIndex >= 0)
        {
            _viewModel.InvitationFilterIndex = StatusFilterCombo.SelectedIndex;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.LoadInvitationsAsync() is { } load && await load is { } error)
        {
            ShowFeedback(error, InfoBarSeverity.Error, "No se pudieron cargar las invitaciones");
        }
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: InvitationRowItem item })
        {
            return;
        }

        if (InvitationLinkActions.TryCopy(item.Link, out var error))
        {
            ShowFeedback($"Enlace de {item.Email} copiado al portapapeles. Caduca el {item.ExpiresText}.", InfoBarSeverity.Success, "Enlace copiado");
            if (sender is Button button)
            {
                _ = FlashCopiedAsync(button);
            }
        }
        else
        {
            ShowFeedback(error, InfoBarSeverity.Error, "No se pudo copiar");
        }
    }

    private async Task ResendAsync(InvitationRowItem item)
    {
        if (_busy || _viewModel is null)
        {
            return;
        }

        _busy = true;
        try
        {
            var result = await _viewModel.ResendInvitationAsync(item.Invitation.Id);
            if (result.Succeeded && result.Value is { } renewed)
            {
                ShowRenewed(renewed);
            }
            else
            {
                ShowFailure(result, "No se pudo reenviar la invitación");
            }
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, InfoBarSeverity.Error, "No se pudo reenviar la invitación");
        }
        finally
        {
            _busy = false;
        }
    }

    private void ConfirmRevoke(InvitationRowItem item, FrameworkElement button)
    {
        // Confirmación con Flyout (no ContentDialog: la página puede tener ya un modal abierto).
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var confirm = new Button { Content = "Revocar invitación", Style = (Style)Application.Current.Resources["RpPrimaryButtonStyle"] };
        var cancel = new Button { Content = "Cancelar", Style = (Style)Application.Current.Resources["RpSubtleButtonStyle"] };
        cancel.Click += (_, _) => flyout.Hide();
        confirm.Click += async (_, _) =>
        {
            flyout.Hide();
            await RevokeAsync(item);
        };
        flyout.Content = new StackPanel
        {
            MaxWidth = 320,
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"¿Revocar la invitación de {item.Email}? El enlace dejará de funcionar inmediatamente.",
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, confirm },
                },
            },
        };
        flyout.ShowAt(button);
    }

    // ===== ORC-255: menú ⋮ / clic derecho por invitación (Reenviar, Revocar) =====

    private IEnumerable<RowAction>? ActionsFor(object tag)
    {
        if (tag is not InvitationRowItem item)
        {
            return null;
        }

        return new[]
        {
            new RowAction("RowAction_Resend", "Reenviar", "", () => ResendAsync(item), item.CanResend),
            new RowAction("RowAction_Revoke", "Revocar / eliminar", "", () => { ConfirmRevoke(item, InvitationsRepeater); return Task.CompletedTask; }, item.CanRevoke, true),
        };
    }

    private void RowMore_Click(object sender, RoutedEventArgs e) => RowActionMenu.ShowAtButton(sender, ActionsFor, FeedbackInfoBar);

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e) => RowActionMenu.ShowAtPointer(sender, e, ActionsFor, FeedbackInfoBar);

    private async Task RevokeAsync(InvitationRowItem item)
    {
        if (_busy || _viewModel is null)
        {
            return;
        }

        _busy = true;
        try
        {
            var result = await _viewModel.RevokeInvitationAsync(item.Invitation.Id);
            if (result.Succeeded)
            {
                ShowFeedback($"Invitación de {item.Email} revocada: su enlace ya no es válido.", InfoBarSeverity.Informational, "Invitación revocada");
            }
            else
            {
                ShowFailure(result, "No se pudo revocar la invitación");
            }
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, InfoBarSeverity.Error, "No se pudo revocar la invitación");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Aviso tras reenviar con acciones «Copiar enlace» y «Abrir correo» sobre el enlace renovado.</summary>
    private void ShowRenewed(UserInvitationDto renewed)
    {
        ShowFeedback(
            $"Invitación de {renewed.Email} renovada hasta el {renewed.ExpiresAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture)} "
            + $"(reenviada {renewed.ResentCount} {(renewed.ResentCount == 1 ? "vez" : "veces")}). Se generó un enlace nuevo: el anterior ya no funciona.",
            InfoBarSeverity.Success,
            "Invitación reenviada");

        var copy = new Button { Content = "Copiar enlace nuevo", Style = (Style)Application.Current.Resources["RpPrimaryButtonStyle"] };
        copy.Click += (_, _) =>
        {
            if (InvitationLinkActions.TryCopy(renewed.Link, out var error))
            {
                copy.Content = "Copiado ✓";
            }
            else
            {
                ShowFeedback(error, InfoBarSeverity.Error, "No se pudo copiar");
            }
        };
        var mail = new Button { Content = "Abrir correo", Style = (Style)Application.Current.Resources["RpSubtleButtonStyle"] };
        mail.Click += async (_, _) => await InvitationLinkActions.OpenMailAsync(renewed);
        FeedbackInfoBar.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            Children = { copy, mail },
        };
    }

    private void ShowFailure(CommandResult result, string title)
    {
        var denied = result.ErrorCode is PermissionErrorCode.Forbidden or PermissionErrorCode.NotAuthenticated;
        ShowFeedback(result.ErrorMessage ?? "No se pudo completar la operación.", InfoBarSeverity.Error, denied ? "Permiso denegado" : title);
    }

    private static async Task FlashCopiedAsync(Button button)
    {
        if (button.Content is not FontIcon icon)
        {
            return;
        }

        var glyph = icon.Glyph;
        icon.Glyph = ""; // marca de verificación
        await Task.Delay(1500);
        icon.Glyph = glyph;
    }
}

/// <summary>Acciones compartidas sobre enlaces de invitación (portapapeles y <c>mailto:</c>).</summary>
internal static class InvitationLinkActions
{
    /// <summary>Copia texto al portapapeles de Windows.</summary>
    /// <param name="text">Texto.</param>
    /// <param name="error">Mensaje de error si falla.</param>
    /// <returns>Verdadero si se copió.</returns>
    public static bool TryCopy(string text, out string error)
    {
        error = string.Empty;
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // conserva el contenido aunque la app se cierre
            return true;
        }
        catch (Exception ex)
        {
            // El portapapeles puede estar bloqueado por otro proceso (CLIPBRD_E_CANT_OPEN).
            error = $"No se pudo acceder al portapapeles: {ex.Message}";
            return false;
        }
    }

    /// <summary>Enlace <c>mailto:</c> con asunto y cuerpo (incluye el enlace y la caducidad).</summary>
    /// <param name="invitation">Invitación.</param>
    /// <returns>URI <c>mailto:</c>.</returns>
    public static Uri BuildMailto(UserInvitationDto invitation)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        var expires = invitation.ExpiresAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);
        var subject = "Invitación a RackPulse";
        var body = "Hola:\r\n\r\n"
            + $"Te han invitado a RackPulse como {PermissionCatalog.RoleLabel(invitation.Role)}.\r\n\r\n"
            + "Abre este enlace en el equipo donde tengas RackPulse instalado para crear tu cuenta:\r\n"
            + $"{invitation.Link}\r\n\r\n"
            + $"El enlace caduca el {expires}.\r\n";
        return new Uri($"mailto:{invitation.Email}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}");
    }

    /// <summary>Abre el cliente de correo predeterminado con la invitación ya redactada.</summary>
    /// <param name="invitation">Invitación.</param>
    /// <returns>Verdadero si se lanzó el cliente.</returns>
    public static async Task<bool> OpenMailAsync(UserInvitationDto invitation)
    {
        try
        {
            return await Windows.System.Launcher.LaunchUriAsync(BuildMailto(invitation));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"InvitationLinkActions: no se pudo abrir el correo: {ex}");
            return false;
        }
    }
}
