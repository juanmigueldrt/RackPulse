using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>Cuenta del selector rápido de <see cref="LoginDialog"/>.</summary>
public sealed class LoginAccountItem
{
    /// <summary>Crea el elemento.</summary>
    /// <param name="user">Usuario.</param>
    /// <param name="isCurrent">Si es el usuario con la sesión abierta.</param>
    public LoginAccountItem(UserDto user, bool isCurrent)
    {
        User = user ?? throw new ArgumentNullException(nameof(user));
        Initials = LoginDialog.InitialsOf(user.Name);
        RoleText = PermissionUiHelper.RoleLabel(user.Role);
        Detail = $"{PermissionUiHelper.DescribeScope(user)} · {user.Email}{(isCurrent ? " · sesión actual" : string.Empty)}";
    }

    /// <summary>Usuario.</summary>
    public UserDto User { get; }

    /// <summary>Nombre visible.</summary>
    public string Name => User.Name;

    /// <summary>Iniciales del avatar.</summary>
    public string Initials { get; }

    /// <summary>Rol en español.</summary>
    public string RoleText { get; }

    /// <summary>Ámbito y correo.</summary>
    public string Detail { get; }
}

/// <summary>
/// Diálogo de sesión (P1 · ORC-210): muestra la sesión actual (nombre, rol, ámbito y correo) con «Cerrar sesión», permite
/// iniciar sesión con usuario (correo, nombre o alias) + contraseña mediante <see cref="ICurrentUserService.SignInAsync"/>
/// y ofrece un selector rápido de cuentas (<see cref="ICurrentUserService.GetAvailableUsersAsync"/>) con la pista de las
/// contraseñas demo. El botón principal inicia sesión; si falla, el diálogo sigue abierto y muestra el error en un
/// <see cref="InfoBar"/>.
/// </summary>
/// <remarks>
/// Uso: <c>await LoginDialog.ShowForAsync(this)</c> desde cualquier página o control con <see cref="XamlRoot"/>.
/// El resultado queda en <see cref="SignedInUser"/> / <see cref="SessionChanged"/>; la sesión la publica
/// <see cref="ICurrentUserService.CurrentUserChanged"/> para el resto de la app.
/// </remarks>
public sealed partial class LoginDialog : ContentDialog
{
    private readonly ICurrentUserService _session;
    private readonly IUserDirectoryService? _directory;
    private bool _busy;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="session">Sesión actual.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (la página o la ventana).</param>
    /// <param name="directory">Directorio de usuarios (opcional: detecta cuentas desactivadas para un error más claro).</param>
    public LoginDialog(ICurrentUserService session, FrameworkElement themeScope, IUserDirectoryService? directory = null)
    {
        ArgumentNullException.ThrowIfNull(themeScope);
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _directory = directory;
        InitializeComponent();
        RequestedTheme = themeScope.ActualTheme;

        // P3 · ORC-222: textos de la raíz del diálogo (x:Uid no se aplica al elemento raíz).
        Title = RackPulse.App.Services.UiText.Get("Login_Title", "Sesión y cambio de usuario");
        PrimaryButtonText = RackPulse.App.Services.UiText.Get("Shell_SignIn", "Iniciar sesión");
        CloseButtonText = RackPulse.App.Services.UiText.Get("Login_Close", "Cerrar");
        RenderCurrent();
        UpdatePrimaryButton();
        Opened += async (_, _) =>
        {
            LoginBox.Focus(FocusState.Programmatic);
            await LoadAccountsAsync().ConfigureAwait(true);
        };
    }

    /// <summary>Usuario que inició sesión desde este diálogo, o nulo.</summary>
    public UserDto? SignedInUser { get; private set; }

    /// <summary>Verdadero si la sesión cambió (inicio o cierre) mientras el diálogo estuvo abierto.</summary>
    public bool SessionChanged { get; private set; }

    /// <summary>
    /// Abre el diálogo sobre <paramref name="owner"/> resolviendo los servicios de <see cref="App.Services"/>.
    /// </summary>
    /// <param name="owner">Elemento con <see cref="XamlRoot"/> (página, control o contenido de la ventana).</param>
    /// <returns>El diálogo cerrado (consulta <see cref="SignedInUser"/> y <see cref="SessionChanged"/>), o nulo si no se pudo abrir.</returns>
    public static async Task<LoginDialog?> ShowForAsync(FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (owner.XamlRoot is null || App.Services?.GetService<ICurrentUserService>() is not { } session)
        {
            return null;
        }

        var dialog = new LoginDialog(session, owner, App.Services.GetService<IUserDirectoryService>()) { XamlRoot = owner.XamlRoot };
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            // Solo un ContentDialog abierto a la vez por XamlRoot.
            System.Diagnostics.Debug.WriteLine($"LoginDialog: no se pudo abrir: {ex}");
            return null;
        }

        return dialog;
    }

    /// <summary>Iniciales de un nombre ("Laura Gómez" → "LG").</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Iniciales en mayúsculas.</returns>
    internal static string InitialsOf(string name)
    {
        var parts = (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => string.Concat(parts[0][..1], parts[^1][..1]).ToUpperInvariant(),
        };
    }

    private void RenderCurrent()
    {
        var user = _session.CurrentUser;
        if (user is null)
        {
            CurrentInitialsText.Text = "?";
            CurrentNameText.Text = "Sin sesión";
            CurrentRoleText.Text = "Ningún usuario ha iniciado sesión";
            CurrentEmailText.Text = string.Empty;
            SignOutButton.IsEnabled = false;
            NoSessionHint.Visibility = Visibility.Visible;
            return;
        }

        CurrentInitialsText.Text = InitialsOf(user.Name);
        CurrentNameText.Text = user.Name;
        CurrentRoleText.Text = $"{PermissionUiHelper.RoleLabel(user.Role)} · Ámbito: {PermissionUiHelper.DescribeScope(user)}";
        CurrentEmailText.Text = user.Email;
        SignOutButton.IsEnabled = true;
        NoSessionHint.Visibility = Visibility.Collapsed;
    }

    private async Task LoadAccountsAsync()
    {
        AccountsProgress.IsActive = true;
        try
        {
            var users = await _session.GetAvailableUsersAsync().ConfigureAwait(true);
            var current = _session.CurrentUser?.Id;
            AccountsList.ItemsSource = users.Select(u => new LoginAccountItem(u, u.Id == current)).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LoginDialog: error al cargar cuentas: {ex}");
            ShowError("No se pudieron cargar las cuentas disponibles.");
        }
        finally
        {
            AccountsProgress.IsActive = false;
        }
    }

    private void OnAccountClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LoginAccountItem item)
        {
            return;
        }

        // Alias (parte local del correo): lo más cómodo de teclear y lo que acepta SignInAsync.
        var at = item.User.Email.IndexOf('@', StringComparison.Ordinal);
        LoginBox.Text = at > 0 ? item.User.Email[..at] : item.User.Email;
        PasswordInput.Password = string.Empty;
        ErrorInfoBar.IsOpen = false;
        SuccessInfoBar.IsOpen = false;
        PasswordInput.Focus(FocusState.Programmatic);
    }

    private async void OnSignOutClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        try
        {
            var name = _session.CurrentUser?.Name;
            await _session.SignOutAsync().ConfigureAwait(true);
            SessionChanged = true;
            SignedInUser = null;
            RenderCurrent();
            ErrorInfoBar.IsOpen = false;
            SuccessInfoBar.Title = "Sesión cerrada";
            SuccessInfoBar.Message = name is null ? "Se ha cerrado la sesión." : $"{name} ha cerrado sesión. Inicia sesión con otra cuenta.";
            SuccessInfoBar.IsOpen = true;
            await LoadAccountsAsync().ConfigureAwait(true);
            LoginBox.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LoginDialog: error al cerrar sesión: {ex}");
            ShowError($"No se pudo cerrar la sesión: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var login = LoginBox.Text.Trim();
        var password = PasswordInput.Password;
        if (login.Length == 0 || password.Length == 0)
        {
            ShowError("Escribe el usuario y la contraseña.");
            args.Cancel = true;
            return;
        }

        if (_busy)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        _busy = true;
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _session.SignInAsync(login, password).ConfigureAwait(true);
            if (result.Succeeded && result.Value is { } user)
            {
                SignedInUser = user;
                SessionChanged = true;
                return; // se cierra el diálogo
            }

            args.Cancel = true;
            ShowError(await ExplainFailureAsync(login, result).ConfigureAwait(true));
            PasswordInput.Password = string.Empty;
            PasswordInput.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            System.Diagnostics.Debug.WriteLine($"LoginDialog: error al iniciar sesión: {ex}");
            ShowError($"Error inesperado al iniciar sesión: {ex.Message}");
        }
        finally
        {
            _busy = false;
            UpdatePrimaryButton();
            deferral.Complete();
        }
    }

    /// <summary>Mensaje claro: cuenta desactivada si el usuario existe pero está inactivo; si no, el del servicio.</summary>
    private async Task<string> ExplainFailureAsync(string login, CommandResult result)
    {
        if (_directory is not null)
        {
            try
            {
                var all = await _directory.GetUsersAsync().ConfigureAwait(true);
                var match = all.FirstOrDefault(u => string.Equals(u.Email, login, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(u.Name, login, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Alias(u.Email), login, StringComparison.OrdinalIgnoreCase));
                if (match is { Active: false })
                {
                    return $"La cuenta de {match.Name} está desactivada. Pide a un administrador que la reactive en Usuarios y permisos.";
                }

                if (match is null)
                {
                    return $"No existe ningún usuario «{login}». Usa el correo, el nombre completo o el alias (parte antes de la @).";
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoginDialog: no se pudo consultar el directorio: {ex}");
            }
        }

        return string.IsNullOrWhiteSpace(result.ErrorMessage) ? "Usuario o contraseña incorrectos." : result.ErrorMessage;
    }

    private static string Alias(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? email[..at] : email;
    }

    private void ShowError(string message)
    {
        SuccessInfoBar.IsOpen = false;
        ErrorInfoBar.Message = message;
        ErrorInfoBar.IsOpen = true;
    }

    private void OnCredentialsChanged(object sender, RoutedEventArgs e)
    {
        if (ErrorInfoBar is not null)
        {
            ErrorInfoBar.IsOpen = false;
        }

        UpdatePrimaryButton();
    }

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter ya dispara el botón por defecto (Primary); aquí solo se limpia el error visible.
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            ErrorInfoBar.IsOpen = false;
        }
    }

    private void UpdatePrimaryButton()
    {
        if (LoginBox is null || PasswordInput is null)
        {
            return;
        }

        IsPrimaryButtonEnabled = !_busy && LoginBox.Text.Trim().Length > 0 && PasswordInput.Password.Length > 0;
    }
}
