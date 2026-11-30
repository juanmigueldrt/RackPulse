using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.ViewModels.Users;
using RackPulse.Contracts;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Users;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Aceptar una invitación de usuario (P3 · ORC-225), abierta por el enlace <c>rackpulse://invite?token=…</c>
/// (<c>DeepLinkRouter</c> / <c>MainWindow</c>) o a mano desde <c>UsersPage</c> («Aceptar invitación…», pegando el enlace).
/// <list type="bullet">
/// <item>Al abrirse valida el token con <see cref="IUserInvitationService.ValidateTokenAsync"/>: si es inválido, caducado,
/// revocado o ya aceptado muestra el motivo y deja deshabilitado «Crear cuenta» (se puede pegar otro enlace).</item>
/// <item>Si es válido muestra email, rol, organización y caducidad, y pide nombre completo, contraseña y confirmación;
/// «Crear cuenta» llama a <see cref="IUserInvitationService.AcceptInvitationAsync"/> y confirma la creación sin cerrar el
/// modal. Opcionalmente inicia sesión con la cuenta nueva (<see cref="ICurrentUserService.SignInAsync"/>).</item>
/// </list>
/// Uso: <c>await AcceptInvitationDialog.ShowForAsync(owner, token)</c>; el resultado queda en <see cref="Result"/>.
/// </summary>
public sealed partial class AcceptInvitationDialog : ContentDialog
{
    /// <summary>Longitud mínima de contraseña (igual que <c>SqliteUserInvitationService.MinPasswordLength</c> y <c>SetPasswordAsync</c>).</summary>
    public const int MinPasswordLength = 4;

    private static bool s_open;

    private readonly IUserInvitationService _invitations;
    private readonly IOrganizationService? _organizations;
    private readonly ICurrentUserService? _session;
    private UserInvitationDto? _validated;
    private int _validationVersion;
    private bool _busy;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="invitations">Servicio de invitaciones.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (página o contenido de la ventana).</param>
    /// <param name="token">Token o enlace completo recibido, o nulo para pedirlo.</param>
    /// <param name="organizations">Organizaciones (para mostrar el nombre), o nulo.</param>
    /// <param name="session">Sesión (para iniciar sesión al terminar), o nula.</param>
    public AcceptInvitationDialog(
        IUserInvitationService invitations,
        FrameworkElement themeScope,
        string? token,
        IOrganizationService? organizations = null,
        ICurrentUserService? session = null)
    {
        ArgumentNullException.ThrowIfNull(themeScope);
        _invitations = invitations ?? throw new ArgumentNullException(nameof(invitations));
        _organizations = organizations;
        _session = session;
        InitializeComponent();
        RequestedTheme = themeScope.ActualTheme;
        SignInCheck.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        PasswordHelpText.Text = $"Mínimo {MinPasswordLength} caracteres. La usarás para iniciar sesión con tu correo.";

        var initial = token?.Trim() ?? string.Empty;
        TokenBox.Text = initial;
        Opened += async (_, _) =>
        {
            if (initial.Length > 0)
            {
                await ValidateAsync(initial).ConfigureAwait(true);
            }
            else
            {
                TokenSection.Visibility = Visibility.Visible;
                TokenBox.Focus(FocusState.Programmatic);
            }
        };
    }

    /// <summary>Resultado de la aceptación, o nulo si no se completó.</summary>
    public AcceptInvitationResult? Result { get; private set; }

    /// <summary>Verdadero si se inició sesión con la cuenta creada.</summary>
    public bool SignedIn { get; private set; }

    /// <summary>
    /// Abre el diálogo sobre <paramref name="owner"/> (necesita <see cref="UIElement.XamlRoot"/>) y espera a que se cierre.
    /// Devuelve nulo si no hay servicio de invitaciones, si no hay XamlRoot o si ya hay otro diálogo de aceptación abierto.
    /// Si hay otro <see cref="ContentDialog"/> abierto en la misma ventana, WinUI lanza al mostrarlo: se captura y devuelve nulo.
    /// </summary>
    /// <param name="owner">Página o contenido de la ventana.</param>
    /// <param name="token">Token o enlace completo, o nulo para pedirlo.</param>
    /// <returns>El diálogo ya cerrado, o nulo.</returns>
    public static async Task<AcceptInvitationDialog?> ShowForAsync(FrameworkElement owner, string? token)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (s_open || owner.XamlRoot is null || App.Services?.GetService<IUserInvitationService>() is not { } invitations)
        {
            return null;
        }

        var dialog = new AcceptInvitationDialog(
            invitations,
            owner,
            token,
            App.Services.GetService<IOrganizationService>(),
            App.Services.GetService<ICurrentUserService>())
        {
            XamlRoot = owner.XamlRoot,
        };

        s_open = true;
        try
        {
            await dialog.ShowAsync();
            return dialog;
        }
        catch (Exception ex)
        {
            // Solo puede haber un ContentDialog abierto por ventana.
            System.Diagnostics.Debug.WriteLine($"AcceptInvitationDialog: no se pudo mostrar: {ex}");
            return null;
        }
        finally
        {
            s_open = false;
        }
    }

    // =================================================================================================
    // Validación del token
    // =================================================================================================

    private async void OnCheckTokenClick(object sender, RoutedEventArgs e) => await ValidateAsync(TokenBox.Text).ConfigureAwait(true);

    private async void OnTokenBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            await ValidateAsync(TokenBox.Text).ConfigureAwait(true);
        }
    }

    private async Task ValidateAsync(string? tokenOrLink)
    {
        var text = tokenOrLink?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            ShowInvalid("Pega el enlace rackpulse://invite?token=… que has recibido.", "Falta el enlace");
            return;
        }

        var token = InvitationLinks.TryParseToken(text, out var parsed) ? parsed : text;
        var version = ++_validationVersion;
        _validated = null;
        IsPrimaryButtonEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        StatusInfoBar.IsOpen = false;
        DetailsCard.Visibility = Visibility.Collapsed;
        FormSection.Visibility = Visibility.Collapsed;
        CheckTokenButton.IsEnabled = false;
        SetLoading(true);
        try
        {
            var result = await _invitations.ValidateTokenAsync(token).ConfigureAwait(true);
            if (version != _validationVersion)
            {
                return;
            }

            if (result.Succeeded && result.Value is { } invitation)
            {
                await ShowValidAsync(invitation).ConfigureAwait(true);
            }
            else
            {
                ShowInvalid(result.ErrorMessage ?? "El enlace de invitación no es válido.", TitleFor(result.ErrorCode));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcceptInvitationDialog: error al validar: {ex}");
            ShowInvalid($"No se pudo comprobar la invitación: {ex.Message}", "Error al comprobar");
        }
        finally
        {
            if (version == _validationVersion)
            {
                SetLoading(false);
                CheckTokenButton.IsEnabled = true;
            }
        }
    }

    private static string TitleFor(string? code) => code switch
    {
        InvitationErrorCode.Expired => "Invitación caducada",
        InvitationErrorCode.Revoked => "Invitación revocada",
        InvitationErrorCode.AlreadyAccepted => "Invitación ya aceptada",
        _ => "Enlace no válido",
    };

    private void ShowInvalid(string message, string title)
    {
        _validated = null;
        IsPrimaryButtonEnabled = false;
        StatusInfoBar.Severity = InfoBarSeverity.Error;
        StatusInfoBar.Title = title;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = true;
        DetailsCard.Visibility = Visibility.Collapsed;
        FormSection.Visibility = Visibility.Collapsed;
        TokenSection.Visibility = Visibility.Visible; // permite pegar otro enlace
    }

    private async Task ShowValidAsync(UserInvitationDto invitation)
    {
        _validated = invitation;
        TokenSection.Visibility = Visibility.Collapsed;
        EmailText.Text = invitation.Email;
        RoleText.Text = PermissionCatalog.RoleLabel(invitation.Role);
        OrganizationText.Text = await OrganizationNameAsync(invitation.OrganizationId).ConfigureAwait(true);
        var remaining = InvitationRowItem.RemainingLabel(invitation, DateTimeOffset.UtcNow);
        ExpiresText.Text = $"{invitation.ExpiresAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture)} · {remaining}";
        InvitedByText.Text = string.IsNullOrWhiteSpace(invitation.InvitedByEmail) ? "Administrador" : invitation.InvitedByEmail;
        DetailsCard.Visibility = Visibility.Visible;
        FormSection.Visibility = Visibility.Visible;
        StatusInfoBar.Severity = InfoBarSeverity.Informational;
        StatusInfoBar.Title = "Invitación válida";
        StatusInfoBar.Message = "Completa tus datos para crear la cuenta.";
        StatusInfoBar.IsOpen = true;
        IsPrimaryButtonEnabled = true;
        NameBox.Focus(FocusState.Programmatic);
    }

    private async Task<string> OrganizationNameAsync(OrganizationId? id)
    {
        if (id is not { } orgId)
        {
            return "Todas (global)";
        }

        if (_organizations is null)
        {
            return OrganizationDefaults.DefaultOrganizationGuid == orgId.Value ? OrganizationDefaults.DefaultName : "—";
        }

        try
        {
            return (await _organizations.GetOrganizationAsync(orgId).ConfigureAwait(true))?.Name ?? "—";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcceptInvitationDialog: no se pudo leer la organización: {ex}");
            return "—";
        }
    }

    private void SetLoading(bool loading)
    {
        LoadingRing.IsActive = loading;
        LoadingPanel.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    // =================================================================================================
    // Aceptación
    // =================================================================================================

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // El modal no se cierra al crear la cuenta: muestra la confirmación (o el error).
        args.Cancel = true;
        if (_busy || Result is not null || _validated is not { } invitation)
        {
            return;
        }

        var name = NameBox.Text.Trim();
        var password = NewPasswordBox.Password;
        string? error = null;
        if (name.Length == 0)
        {
            error = "Introduce tu nombre completo.";
        }
        else if (password.Length < MinPasswordLength)
        {
            error = $"La contraseña debe tener al menos {MinPasswordLength} caracteres.";
        }
        else if (password != ConfirmPasswordBox.Password)
        {
            error = "Las contraseñas no coinciden.";
        }

        if (error is not null)
        {
            ShowError(error);
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        _busy = true;
        IsPrimaryButtonEnabled = false;
        var deferral = args.GetDeferral();
        try
        {
            var result = await _invitations.AcceptInvitationAsync(new AcceptInvitationRequest(invitation.Token, name, password)).ConfigureAwait(true);
            if (!result.Succeeded || result.Value is not { } accepted)
            {
                ShowError(result.ErrorMessage ?? "No se pudo crear la cuenta.");
                if (result.ErrorCode is InvitationErrorCode.Expired or InvitationErrorCode.Revoked
                    or InvitationErrorCode.AlreadyAccepted or InvitationErrorCode.InvalidToken)
                {
                    ShowInvalid(result.ErrorMessage ?? "La invitación ya no es válida.", TitleFor(result.ErrorCode));
                }
                else
                {
                    IsPrimaryButtonEnabled = true;
                }

                return;
            }

            Result = accepted;
            if (SignInCheck.IsChecked == true && _session is not null)
            {
                var signIn = await _session.SignInAsync(accepted.User.Email, password).ConfigureAwait(true);
                SignedIn = signIn.Succeeded;
                if (signIn.Failed)
                {
                    System.Diagnostics.Debug.WriteLine($"AcceptInvitationDialog: no se pudo iniciar sesión: {signIn.ErrorMessage}");
                }
            }

            ShowSuccess(accepted);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcceptInvitationDialog: error al aceptar: {ex}");
            ShowError($"No se pudo crear la cuenta: {ex.Message}");
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            _busy = false;
            deferral.Complete();
        }
    }

    private void ShowSuccess(AcceptInvitationResult accepted)
    {
        Title = accepted.CreatedNewUser ? "Cuenta creada" : "Cuenta reactivada";
        StatusInfoBar.IsOpen = false;
        TokenSection.Visibility = Visibility.Collapsed;
        FormSection.Visibility = Visibility.Collapsed;
        SuccessInfoBar.Title = accepted.CreatedNewUser ? "Cuenta creada" : "Cuenta reactivada";
        SuccessInfoBar.Message = $"Bienvenido/a, {accepted.User.Name}. Tu cuenta {accepted.User.Email} tiene el rol "
            + $"{PermissionCatalog.RoleLabel(accepted.User.Role)}."
            + (SignedIn ? " Ya has iniciado sesión." : " Inicia sesión con tu correo y contraseña.");
        SuccessInfoBar.IsOpen = true;
        PrimaryButtonText = string.Empty; // oculta el botón principal
        CloseButtonText = "Cerrar";
        DefaultButton = ContentDialogButton.Close;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
