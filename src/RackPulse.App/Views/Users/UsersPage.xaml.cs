using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Users;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Services.CommandPalette;
using RackPulse.App.ViewModels.Users;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Users;

namespace RackPulse.App.Views.Users;

/// <summary>
/// Usuarios, roles y permisos granulares (D26 / L26), con el modal D27 / L27.
/// P1 · ORC-210: muestra la sesión activa (con «Cambiar usuario / Login» → <see cref="LoginDialog"/> y «Cerrar sesión»),
/// edita el ámbito estructurado y la contraseña de cada usuario, y deshabilita alta/edición/baja si el usuario actual no
/// tiene <see cref="Permission.ManageUsers"/>. Las escrituras pasan por <see cref="IUserCommandService"/> (permisos en
/// cascada, protección de propietarios y del propio usuario) cuando está registrado.
/// P3 · ORC-225: pestañas «Usuarios» / «Invitaciones» (<see cref="InvitationsPanel"/>), «Invitar usuario»
/// (<see cref="AddUserDialog"/> en modo invitación, enlace <c>rackpulse://invite?token=…</c> con caducidad de 7 días) y
/// «Aceptar invitación…» (<see cref="AcceptInvitationDialog"/>). Si se navega con un enlace o token de invitación como
/// parámetro (<c>string</c> con el enlace completo), abre directamente <see cref="AcceptInvitationDialog"/>.
/// </summary>
public sealed partial class UsersPage : Page
{
    private const string ManageUsersAction = "gestionar usuarios";

    private readonly ICurrentUserService? _session;
    private readonly IUserCommandService? _userCommands;
    private PermissionUiHelper? _permissions;
    private bool _dialogOpen;
    private bool _canManageUsers = true;

    public UsersPage()
    {
        ViewModel = App.Services.GetRequiredService<UsersViewModel>();
        _session = App.Services.GetService<ICurrentUserService>();
        _userCommands = App.Services.GetService<IUserCommandService>();
        InitializeComponent();
    }

    public UsersViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _permissions ??= PermissionUiHelper.TryCreate();
        if (_permissions is not null)
        {
            _permissions.Register(AddUserButton, Permission.ManageUsers, () => ResourceScopeTarget.Organization, ManageUsersAction);
            _permissions.Register(InviteUserButton, Permission.ManageUsers, () => ResourceScopeTarget.Organization, "invitar usuarios");
            _permissions.Changed -= OnSessionChanged;
            _permissions.Changed += OnSessionChanged;
        }

        InvitationsPanelControl.Attach(ViewModel);
        var hasInvitations = ViewModel.HasInvitationService;
        InviteUserButton.Visibility = hasInvitations ? Visibility.Visible : Visibility.Collapsed;
        AcceptInvitationButton.Visibility = hasInvitations ? Visibility.Visible : Visibility.Collapsed;

        RenderSession();
        await RefreshPermissionsAsync();
        try
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UsersPage: error al cargar usuarios: {ex}");
            ShowError($"No se pudieron cargar los usuarios: {ex.Message}");
        }

        await LoadInvitationsSafeAsync();

        // P3 · ORC-225: navegación con enlace/token de invitación → aceptar directamente.
        if (e.Parameter is string link && InvitationLinks.TryParseToken(link, out var token))
        {
            await OpenAcceptInvitationAsync(token);
        }

        // P3 · ORC-226: «Invitar usuario» desde la paleta Ctrl+K abre el flujo real (con su control de permisos).
        if (e.Parameter is CommandPaletteIntent { ActionId: CommandPaletteActionIds.InviteUser })
        {
            CommandPaletteIntent.RunWhenLoaded(this, () =>
            {
                InviteUser_Click(this, new RoutedEventArgs());
                return Task.CompletedTask;
            });
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_permissions is not null)
        {
            _permissions.Changed -= OnSessionChanged;
            _permissions.Dispose();
            _permissions = null;
        }
    }

    // =================================================================================================
    // Sesión
    // =================================================================================================

    private async void SwitchUser_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            var dialog = await LoginDialog.ShowForAsync(this);
            if (dialog?.SignedInUser is { } user)
            {
                ErrorInfoBar.IsOpen = false;
                ViewModel.StatusMessage = $"Sesión iniciada como {user.Name} ({PermissionUiHelper.RoleLabel(user.Role)}).";
            }
            else if (dialog is { SessionChanged: true })
            {
                ViewModel.StatusMessage = "Sesión cerrada.";
            }
        }
        finally
        {
            _dialogOpen = false;
        }

        // El evento CurrentUserChanged ya reevalúa; esto cubre el caso sin ayudante de permisos.
        RenderSession();
        await RefreshPermissionsAsync();
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            return;
        }

        try
        {
            var name = _session.CurrentUser?.Name;
            await _session.SignOutAsync();
            ViewModel.StatusMessage = name is null ? "Sesión cerrada." : $"{name} ha cerrado sesión.";
        }
        catch (Exception ex)
        {
            ShowError($"No se pudo cerrar la sesión: {ex.Message}");
        }

        RenderSession();
        await RefreshPermissionsAsync();
    }

    private async void OnSessionChanged(object? sender, CurrentUserChangedEventArgs e)
    {
        RenderSession();
        await RefreshPermissionsAsync();
    }

    private void RenderSession()
    {
        var user = _session?.CurrentUser;
        if (user is null)
        {
            SessionInitialsText.Text = "?";
            SessionNameText.Text = _session is null ? "Sesión no disponible" : "Sin sesión";
            SessionDetailText.Text = _session is null
                ? "Los datos simulados no tienen inicio de sesión."
                : "Inicia sesión para poder modificar datos.";
            SessionRoleBadge.Visibility = Visibility.Collapsed;
            SignOutButton.IsEnabled = false;
            return;
        }

        SessionInitialsText.Text = PermissionCatalog.Initials(user.Name);
        SessionNameText.Text = user.Name;
        SessionDetailText.Text = $"{user.Email} · Ámbito: {PermissionUiHelper.DescribeScope(user)}";
        SessionRoleText.Text = PermissionUiHelper.RoleLabel(user.Role);
        SessionRoleBadge.Visibility = Visibility.Visible;
        SignOutButton.IsEnabled = true;
    }

    // =================================================================================================
    // Gating por permisos
    // =================================================================================================

    private async Task RefreshPermissionsAsync()
    {
        if (_permissions is null)
        {
            _canManageUsers = true; // sin servicio de permisos (mock) no se restringe la UI
        }
        else
        {
            _canManageUsers = await _permissions.CanAsync(Permission.ManageUsers, ResourceScopeTarget.Organization);
            await _permissions.RefreshAsync();
        }

        ViewModel.CanManageInvitations = _canManageUsers;
        PermissionInfoBar.IsOpen = !_canManageUsers;
        if (!_canManageUsers)
        {
            PermissionInfoBar.Message = PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, "invitar, editar ni desactivar usuarios")
                + " Puedes consultar la lista; usa «Cambiar usuario / Login» para entrar con un administrador.";
        }

        for (var i = 0; i < ViewModel.Users.Count; i++)
        {
            if (UsersRepeater.TryGetElement(i) is FrameworkElement row)
            {
                ApplyRowGating(row);
            }
        }
    }

    private void OnUserRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is FrameworkElement row)
        {
            ApplyRowGating(row);
        }
    }

    private void ApplyRowGating(FrameworkElement row)
    {
        var denied = _canManageUsers ? null : PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, ManageUsersAction);
        if (row.FindName("EditButton") is Button edit)
        {
            edit.IsEnabled = _canManageUsers;
            ToolTipService.SetToolTip(edit, denied ?? "Editar rol, ámbito, permisos y contraseña");
        }

        if (row.FindName("ToggleButton") is Button toggle)
        {
            toggle.IsEnabled = _canManageUsers;
            ToolTipService.SetToolTip(toggle, denied ?? (toggle.Tag is UserRowItem item ? item.ToggleActiveLabel : null));
        }
    }

    // =================================================================================================
    // P3 · ORC-225: invitaciones (pestaña, «Invitar usuario» y «Aceptar invitación…»)
    // =================================================================================================

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        => ShowTab(ReferenceEquals(sender.SelectedItem, InvitationsTab));

    private async void ShowTab(bool invitations)
    {
        UsersTabPanel.Visibility = invitations ? Visibility.Collapsed : Visibility.Visible;
        InvitationsPanelControl.Visibility = invitations ? Visibility.Visible : Visibility.Collapsed;
        if (invitations)
        {
            // Recalcula «Caducada» al entrar en la pestaña.
            await LoadInvitationsSafeAsync();
        }
    }

    /// <summary>Selecciona la pestaña «Invitaciones».</summary>
    internal void SelectInvitationsTab()
    {
        if (!ReferenceEquals(Tabs.SelectedItem, InvitationsTab))
        {
            Tabs.SelectedItem = InvitationsTab; // dispara Tabs_SelectionChanged
        }
    }

    private async Task LoadInvitationsSafeAsync()
    {
        if (await ViewModel.LoadInvitationsAsync() is { } error)
        {
            InvitationsPanelControl.ShowFeedback(error, InfoBarSeverity.Error, "No se pudieron cargar las invitaciones");
        }
    }

    private async void InviteUser_Click(object sender, RoutedEventArgs e)
    {
        if (!_canManageUsers)
        {
            ShowError(PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, "invitar usuarios"));
            return;
        }

        if (!ViewModel.HasInvitationService)
        {
            ShowError("Las invitaciones solo están disponibles con la base de datos local.");
            return;
        }

        if (_dialogOpen || XamlRoot is null)
        {
            return;
        }

        _dialogOpen = true;
        UserInvitationDto? created = null;
        try
        {
            var dialog = new AddUserDialog(ViewModel.RoleTemplates, this, ViewModel.CreateInvitationAsync) { XamlRoot = XamlRoot };
            await dialog.ShowAsync();
            created = dialog.CreatedInvitation;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UsersPage: error en el modal de invitación: {ex}");
            ShowError($"No se pudo crear la invitación: {ex.Message}");
        }
        finally
        {
            _dialogOpen = false;
        }

        if (created is not null)
        {
            ErrorInfoBar.IsOpen = false;
            SelectInvitationsTab();
        }
    }

    private async void AcceptInvitation_Click(object sender, RoutedEventArgs e) => await OpenAcceptInvitationAsync(null);

    /// <summary>
    /// Abre <see cref="AcceptInvitationDialog"/> (vacío para pegar el enlace, o con <paramref name="token"/>) y, si se crea
    /// la cuenta, recarga usuarios e invitaciones.
    /// </summary>
    /// <param name="token">Token o enlace <c>rackpulse://invite?token=…</c>, o nulo.</param>
    /// <returns>Tarea de la operación.</returns>
    internal async Task OpenAcceptInvitationAsync(string? token)
    {
        if (_dialogOpen || !ViewModel.HasInvitationService)
        {
            return;
        }

        _dialogOpen = true;
        AcceptInvitationDialog? dialog;
        try
        {
            dialog = await AcceptInvitationDialog.ShowForAsync(this, token);
        }
        finally
        {
            _dialogOpen = false;
        }

        if (dialog?.Result is { } accepted)
        {
            ErrorInfoBar.IsOpen = false;
            ViewModel.StatusMessage = $"{accepted.User.Name} ({accepted.User.Email}) aceptó la invitación"
                + (accepted.CreatedNewUser ? " y su cuenta se creó." : " y su cuenta se reactivó.")
                + (dialog.SignedIn ? " Sesión iniciada con la nueva cuenta." : string.Empty);
            await ViewModel.LoadCommand.ExecuteAsync(null);
            await LoadInvitationsSafeAsync();
            RenderSession();
            await RefreshPermissionsAsync();
        }
    }

    // =================================================================================================
    // Alta, edición y baja
    // =================================================================================================

    /// <summary>Exporta todos los usuarios a CSV (ORC-213; nunca incluye contraseñas ni hashes).</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, CsvExportEntityKind.Users);

    private async void AddUser_Click(object sender, RoutedEventArgs e)
    {
        if (!_canManageUsers)
        {
            ShowError(PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, "invitar usuarios"));
            return;
        }

        var result = await ShowUserDialogAsync(null);
        if (result is { } outcome)
        {
            await RunSafeAsync(() => InviteAsync(outcome.User, outcome.Password));
        }
    }

    private async void EditUser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: UserRowItem item })
        {
            await EditUserAsync(item);
        }
    }

    private async Task EditUserAsync(UserRowItem item)
    {
        if (!_canManageUsers)
        {
            ShowError(PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, "editar usuarios"));
            return;
        }

        var result = await ShowUserDialogAsync(item.User);
        if (result is { } outcome)
        {
            await RunSafeAsync(() => UpdateAsync(outcome.User, outcome.Password));
        }
    }

    private async void ToggleActive_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: UserRowItem item })
        {
            await ToggleActiveRowAsync(item);
        }
    }

    private async Task ToggleActiveRowAsync(UserRowItem item)
    {
        if (!_canManageUsers)
        {
            ShowError(PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, "activar o desactivar usuarios"));
            return;
        }

        await RunSafeAsync(() => ToggleActiveAsync(item));
    }

    // ===== ORC-254/255: cabecera (Exportar JSON) y menú ⋮ / clic derecho por usuario =====

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ErrorInfoBar, RackPulse.Contracts.Export.JsonExportKind.Users);

    private IEnumerable<RowAction>? ActionsFor(object tag)
    {
        if (tag is not UserRowItem item)
        {
            return null;
        }

        var active = item.User.Active;
        return new[]
        {
            new RowAction("RowAction_Edit", "Editar…", "", () => EditUserAsync(item), _canManageUsers),
            new RowAction("RowAction_ExportJson", "Exportar JSON…", "", () => JsonExportUiHelper.ExportAsync(this, ErrorInfoBar, RackPulse.Contracts.Export.JsonExportKind.Users, item.User.Id.Value)),
            new RowAction(active ? "RowAction_Deactivate" : "RowAction_Activate", active ? "Desactivar" : "Activar", active ? "" : "", () => ToggleActiveRowAsync(item), _canManageUsers, true),
            new RowAction("RowAction_Delete", "Eliminar", "", () => DeleteUserAsync(item), _canManageUsers),
        };
    }

    private async Task DeleteUserAsync(UserRowItem item)
    {
        if (!_canManageUsers || _userCommands is null || XamlRoot is null)
        {
            ShowError(PermissionUiHelper.DeniedReason(_session?.CurrentUser, Permission.ManageUsers, "eliminar usuarios"));
            return;
        }

        var confirmed = await RackPulse.App.Dialogs.CommandFeedback.ConfirmAsync(
            XamlRoot,
            ActualTheme,
            RackPulse.App.Services.UiText.Get("Users_DeleteConfirmTitle", "Eliminar usuario"),
            string.Format(System.Globalization.CultureInfo.CurrentCulture, RackPulse.App.Services.UiText.Get("Users_DeleteConfirmBody", "¿Eliminar a «{0}»? Su actividad se conserva. Esta acción no se puede deshacer."), item.Name),
            RackPulse.App.Services.UiText.Get("Common_Delete", "Eliminar"));
        if (!confirmed)
        {
            return;
        }

        // El servicio protege siempre al último propietario/administrador activo y devuelve el motivo.
        await RunSafeAsync(async () =>
        {
            if (Ensure(await _userCommands.DeleteUserAsync(item.User.Id)))
            {
                ViewModel.StatusMessage = $"{item.Name} eliminado.";
                await ViewModel.LoadCommand.ExecuteAsync(null);
            }
        });
    }

    private void RowMore_Click(object sender, RoutedEventArgs e) => RowActionMenu.ShowAtButton(sender, ActionsFor, ErrorInfoBar);

    private void Row_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e) => RowActionMenu.ShowAtPointer(sender, e, ActionsFor, ErrorInfoBar);

    private async Task InviteAsync(UserDto user, string? password)
    {
        UserDto created;
        if (_userCommands is not null)
        {
            var result = await _userCommands.InviteUserAsync(user);
            if (!Ensure(result))
            {
                return;
            }

            created = result.Value!;
            ViewModel.StatusMessage = $"Usuario {created.Email} añadido.";
        }
        else
        {
            await ViewModel.InviteAsync(user);
            created = user;
        }

        await SetPasswordIfRequestedAsync(created, password);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async Task UpdateAsync(UserDto user, string? password)
    {
        if (_userCommands is not null)
        {
            if (!Ensure(await _userCommands.UpdateUserAsync(user)))
            {
                return;
            }

            ViewModel.StatusMessage = $"Rol, ámbito y permisos de {user.Name} actualizados.";
        }
        else
        {
            await ViewModel.UpdateAsync(user);
        }

        await SetPasswordIfRequestedAsync(user, password);

        // La sesión guarda una copia del usuario: si se edita a sí mismo, se recarga para aplicar ya rol/ámbito/permisos.
        if (_session?.CurrentUser is { } me && me.Id == user.Id && user.Active)
        {
            var refreshed = await _session.SwitchUserAsync(user.Id);
            if (refreshed.Failed)
            {
                System.Diagnostics.Debug.WriteLine($"UsersPage: no se pudo recargar la sesión: {refreshed}");
            }
        }

        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async Task ToggleActiveAsync(UserRowItem item)
    {
        if (_userCommands is null)
        {
            await ViewModel.ToggleActiveCommand.ExecuteAsync(item);
            return;
        }

        var result = item.User.Active
            ? await _userCommands.DeactivateUserAsync(item.User.Id)
            : await _userCommands.UpdateUserAsync(item.User with { Active = true });
        if (!Ensure(result))
        {
            return;
        }

        ViewModel.StatusMessage = item.User.Active ? $"{item.Name} desactivado." : $"{item.Name} activado.";
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async Task SetPasswordIfRequestedAsync(UserDto user, string? password)
    {
        if (string.IsNullOrEmpty(password) || _session is null || user.Id.Value == Guid.Empty)
        {
            return;
        }

        // ICurrentUserService.SetPasswordAsync no comprueba permisos: se exige ManageUsers aquí (ya validado al abrir el modal).
        if (_permissions is not null && !await _permissions.CanAsync(Permission.ManageUsers, ResourceScopeTarget.Organization))
        {
            ShowError(PermissionUiHelper.DeniedReason(_session.CurrentUser, Permission.ManageUsers, "cambiar contraseñas"));
            return;
        }

        var result = await _session.SetPasswordAsync(user.Id, password);
        if (Ensure(result))
        {
            ViewModel.StatusMessage = $"{ViewModel.StatusMessage} Contraseña de {user.Name} actualizada.".Trim();
        }
    }

    /// <summary>Muestra el error del comando (p. ej. permiso denegado) y devuelve si tuvo éxito.</summary>
    private bool Ensure(CommandResult result)
    {
        if (result.Succeeded)
        {
            ErrorInfoBar.IsOpen = false;
            return true;
        }

        ShowError(result.ErrorMessage ?? "No se pudo completar la operación.",
            result.ErrorCode is PermissionErrorCode.Forbidden or PermissionErrorCode.NotAuthenticated ? "Permiso denegado" : null);
        return false;
    }

    private void ShowError(string message, string? title = null)
    {
        ErrorInfoBar.Title = title ?? "No se pudo completar la operación";
        ErrorInfoBar.Message = message;
        ErrorInfoBar.IsOpen = true;
    }

    private async Task<(UserDto User, string? Password)?> ShowUserDialogAsync(UserDto? existing)
    {
        // Solo un ContentDialog abierto a la vez por XamlRoot.
        if (_dialogOpen || XamlRoot is null)
        {
            return null;
        }

        _dialogOpen = true;
        try
        {
            var dialog = new AddUserDialog(ViewModel.RoleTemplates, existing, this) { XamlRoot = XamlRoot };
            var outcome = await dialog.ShowAsync();
            return outcome == ContentDialogResult.Primary && dialog.Result is { } user ? (user, dialog.NewPassword) : null;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    /// <summary>
    /// AutoVerify (ORC-230A): abre <see cref="AddUserDialog"/> en modo alta sin esperar a que se cierre
    /// (no bloquea sobre <c>ShowAsync</c>). Devuelve el diálogo para inspeccionarlo y cerrarlo con <c>Hide()</c>.
    /// </summary>
    internal AddUserDialog? OpenAddUserDialogForVerification()
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return null;
        }

        _dialogOpen = true;
        var dialog = new AddUserDialog(ViewModel.RoleTemplates, null, this) { XamlRoot = XamlRoot };
        dialog.Closed += (_, _) => _dialogOpen = false;
        _ = dialog.ShowAsync();
        return dialog;
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            // Los servicios clásicos lanzan PermissionDeniedException (UnauthorizedAccessException) al denegar.
            System.Diagnostics.Debug.WriteLine($"UsersPage: error en la operación: {ex}");
            ShowError(ex.Message, ex is UnauthorizedAccessException ? "Permiso denegado" : null);
        }
    }
}
