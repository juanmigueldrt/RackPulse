using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Users;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Users;

namespace RackPulse.App.Controls.Users;

/// <summary>
/// Modal invitar / editar usuario (ORC-191, D27 / L27): nombre, email, rol con autorrelleno de
/// los permisos <see cref="Permission"/> por defecto y ajuste granular antes de guardar.
/// No llama al servicio: el llamador lee <see cref="Result"/> y usa <c>InviteAsync</c> o
/// <c>UpdateUserAsync</c>. El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// P3 · ORC-225: modo invitación (constructor con <c>createInvitation</c>): email + rol (+ nombre sugerido), crea una
/// invitación real que caduca a los 7 días y, sin cerrar el modal, muestra el enlace <c>rackpulse://invite?token=…</c>
/// con «Copiar enlace» y «Abrir correo (mailto:)». El resultado queda en <see cref="CreatedInvitation"/>.
/// </summary>
public sealed partial class AddUserDialog : ContentDialog
{
    private readonly IReadOnlyList<RoleDto> _roles;
    private readonly UserDto? _existing;
    private readonly Dictionary<Permission, CheckBox> _checks;
    private bool _suppressRoleFill;

    /// <param name="roles">Roles con sus plantillas de permisos.</param>
    /// <param name="existing">Usuario a editar, o nulo para invitar uno nuevo.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (la página).</param>
    public AddUserDialog(IReadOnlyList<RoleDto> roles, UserDto? existing, FrameworkElement themeScope)
    {
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(themeScope);

        _roles = roles;
        _existing = existing;
        InitializeComponent();
        RequestedTheme = themeScope.ActualTheme;

        // P3 · ORC-222: textos de la raíz del diálogo (x:Uid no se aplica al elemento raíz).
        Title = RackPulse.App.Services.UiText.Get("AddUser_Title", "Añadir usuario");
        PrimaryButtonText = Title as string ?? "Añadir usuario";
        CloseButtonText = RackPulse.App.Services.UiText.Get("AddUser_Cancel", "Cancelar");

        _checks = new Dictionary<Permission, CheckBox>
        {
            [Permission.View] = ViewCheck,
            [Permission.EditRacks] = EditRacksCheck,
            [Permission.EditCabling] = EditCablingCheck,
            [Permission.EditNetworks] = EditNetworksCheck,
            [Permission.ManageUsers] = ManageUsersCheck,
            [Permission.ManageBilling] = ManageBillingCheck,
            [Permission.ImportExport] = ImportExportCheck,
        };

        RoleCombo.ItemsSource = PermissionCatalog.Roles.Select(PermissionCatalog.RoleLabel).ToList();

        // P3 · ORC-222: idioma preferido (por defecto el del usuario editado o «es-ES»).
        LanguageCombo.ItemsSource = RackPulse.Contracts.Localization.SupportedLanguages.All
            .Select(RackPulse.App.Services.LocalizationService.SelectorLabelOf).ToList();
        LanguageCombo.SelectedIndex = Math.Max(0, RackPulse.Contracts.Localization.SupportedLanguages.All.ToList()
            .IndexOf(RackPulse.Contracts.Localization.SupportedLanguages.Normalize(existing?.PreferredLanguage)));

        if (existing is not null)
        {
            Title = "Editar permisos";
            PrimaryButtonText = "Guardar cambios";
            SubtitleText.Text = "Ajusta el rol y los permisos granulares del usuario.";
            NameBox.Text = existing.Name;
            EmailBox.Text = existing.Email;
            EmailBox.IsReadOnly = true;
            _suppressRoleFill = true;
            RoleCombo.SelectedIndex = IndexOf(existing.Role);
            _suppressRoleFill = false;
            ApplyPermissions(existing.Permissions);
        }
        else
        {
            RoleCombo.SelectedIndex = IndexOf(UserRole.Technician);
            ApplyPermissions(DefaultsFor(UserRole.Technician));
        }

        InitializeScope(existing);
        PasswordTitle.Text = existing is null ? "Contraseña inicial (opcional)" : "Cambiar contraseña (opcional)";
        NewPasswordBox.PlaceholderText = existing is null ? "Opcional" : "Vacío = no cambiar";
        PasswordHelpText.Text = existing is null
            ? "Mínimo 4 caracteres. Si la dejas vacía, el usuario no tendrá contraseña local hasta que se la asignes."
            : "Mínimo 4 caracteres. Déjala vacía para conservar la contraseña actual.";

        UpdateCustomizedHint();
        Opened += (_, _) => NameBox.Focus(FocusState.Programmatic);
    }

    // =================================================================================================
    // P3 · ORC-225: modo invitación
    // =================================================================================================

    private readonly Func<CreateInvitationRequest, Task<CommandResult<UserInvitationDto>>>? _createInvitation;

    /// <summary>Crea el modal en modo «Invitar usuario» (invitación real con enlace y caducidad de 7 días).</summary>
    /// <param name="roles">Roles con sus plantillas de permisos.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (la página).</param>
    /// <param name="createInvitation">Comando de alta (p. ej. <c>UsersViewModel.CreateInvitationAsync</c>).</param>
    public AddUserDialog(
        IReadOnlyList<RoleDto> roles,
        FrameworkElement themeScope,
        Func<CreateInvitationRequest, Task<CommandResult<UserInvitationDto>>> createInvitation)
        : this(roles, null, themeScope)
    {
        _createInvitation = createInvitation ?? throw new ArgumentNullException(nameof(createInvitation));
        Title = "Invitar usuario";
        PrimaryButtonText = "Crear invitación";
        SubtitleText.Text = "Introduce el correo y el rol. Se generará un enlace de invitación que caduca a los 7 días.";
        NameBox.Header = "Nombre (opcional)";
        NameBox.PlaceholderText = "El invitado podrá cambiarlo al aceptar";
        ScopeSection.Visibility = Visibility.Collapsed;
        PasswordSection.Visibility = Visibility.Collapsed;
        PermissionsSection.Visibility = Visibility.Collapsed;
        LanguageCombo.Visibility = Visibility.Collapsed; // el invitado elige su idioma al aceptar (AcceptInvitationRequest)
        InviteInfoCard.Visibility = Visibility.Visible;
        Opened += (_, _) => EmailBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Verdadero en modo invitación.</summary>
    public bool IsInvitationMode => _createInvitation is not null;

    /// <summary>Invitación creada (modo invitación), o nula si no se llegó a crear.</summary>
    public UserInvitationDto? CreatedInvitation { get; private set; }

    private async Task SubmitInvitationAsync(ContentDialogButtonClickEventArgs args)
    {
        // El modal no se cierra: tras crear la invitación muestra el enlace para copiarlo o enviarlo.
        args.Cancel = true;
        if (CreatedInvitation is not null || _createInvitation is null)
        {
            return;
        }

        var email = EmailBox.Text.Trim();
        var name = NameBox.Text.Trim();
        string? error = null;
        if (email.Length < 3 || !email.Contains('@', StringComparison.Ordinal) || email.StartsWith('@') || email.EndsWith('@')
            || email.Contains(' ', StringComparison.Ordinal))
        {
            error = "Introduce un email válido.";
        }
        else if (name.Length > 128)
        {
            error = "El nombre no puede superar 128 caracteres.";
        }

        if (error is not null)
        {
            ShowError(error);
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        IsPrimaryButtonEnabled = false;
        var deferral = args.GetDeferral();
        try
        {
            var request = new CreateInvitationRequest(email, SelectedRole, null, name.Length == 0 ? null : name);
            var result = await _createInvitation(request).ConfigureAwait(true);
            if (result.Succeeded && result.Value is { } created)
            {
                CreatedInvitation = created;
                ShowInvitationResult(created);
            }
            else
            {
                ShowError(result.ErrorMessage ?? "No se pudo crear la invitación.");
                IsPrimaryButtonEnabled = true;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AddUserDialog: error al crear la invitación: {ex}");
            ShowError($"No se pudo crear la invitación: {ex.Message}");
            IsPrimaryButtonEnabled = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ShowInvitationResult(UserInvitationDto created)
    {
        FormPanel.Visibility = Visibility.Collapsed;
        InviteResultPanel.Visibility = Visibility.Visible;
        Title = "Invitación creada";
        PrimaryButtonText = string.Empty; // oculta el botón principal
        CloseButtonText = "Cerrar";
        DefaultButton = ContentDialogButton.Close;
        InviteResultInfoBar.Message = $"{created.Email} recibirá el rol {PermissionCatalog.RoleLabel(created.Role)}. Envíale el enlace para que cree su cuenta.";
        InviteLinkBox.Text = created.Link;
        InviteExpiresText.Text = $"Caduca el {created.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy HH:mm} (7 días). Si caduca, reenvíala desde «Invitaciones».";
    }

    private void OnCopyInviteLinkClick(object sender, RoutedEventArgs e)
    {
        if (CreatedInvitation is not { } created)
        {
            return;
        }

        if (InvitationLinkActions.TryCopy(created.Link, out var error))
        {
            CopyInviteLinkIcon.Glyph = ""; // marca de verificación
            CopyInviteLinkText.Text = "Enlace copiado";
            ErrorText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ShowError(error);
        }
    }

    private async void OnOpenMailClick(object sender, RoutedEventArgs e)
    {
        if (CreatedInvitation is { } created && !await InvitationLinkActions.OpenMailAsync(created).ConfigureAwait(true))
        {
            ShowError("No se pudo abrir el cliente de correo. Copia el enlace y envíalo manualmente.");
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    /// <summary>Usuario resultante tras pulsar el botón principal, o nulo si se canceló.</summary>
    public UserDto? Result { get; private set; }

    /// <summary>P3 · ORC-222: idioma preferido elegido («es-ES»/«en-US»).</summary>
    private string SelectedLanguage =>
        LanguageCombo.SelectedIndex >= 0 && LanguageCombo.SelectedIndex < RackPulse.Contracts.Localization.SupportedLanguages.All.Count
            ? RackPulse.Contracts.Localization.SupportedLanguages.All[LanguageCombo.SelectedIndex]
            : RackPulse.Contracts.Localization.SupportedLanguages.Default;

    /// <summary>Nueva contraseña escrita en el modal (ya validada), o nulo para no cambiarla.</summary>
    public string? NewPassword { get; private set; }

    private UserRole SelectedRole =>
        RoleCombo.SelectedIndex >= 0 && RoleCombo.SelectedIndex < PermissionCatalog.Roles.Count
            ? PermissionCatalog.Roles[RoleCombo.SelectedIndex]
            : UserRole.Viewer;

    private static int IndexOf(UserRole role)
    {
        for (var i = 0; i < PermissionCatalog.Roles.Count; i++)
        {
            if (PermissionCatalog.Roles[i] == role)
            {
                return i;
            }
        }

        return PermissionCatalog.Roles.Count - 1;
    }

    private Permission DefaultsFor(UserRole role) =>
        _roles.FirstOrDefault(r => r.Role == role)?.Defaults ?? PermissionCatalog.FallbackDefaults(role);

    private Permission CurrentPermissions()
    {
        var result = Permission.None;
        foreach (var (flag, check) in _checks)
        {
            if (check.IsChecked == true)
            {
                result |= flag;
            }
        }

        return result;
    }

    private void ApplyPermissions(Permission permissions)
    {
        foreach (var (flag, check) in _checks)
        {
            check.IsChecked = permissions.HasFlag(flag);
        }
    }

    private void UpdateCustomizedHint()
    {
        CustomizedText.Visibility = CurrentPermissions() != DefaultsFor(SelectedRole)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnRoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_checks is null || _suppressRoleFill)
        {
            return;
        }

        ApplyPermissions(DefaultsFor(SelectedRole));
        UpdateCustomizedHint();
    }

    private void OnPermissionClick(object sender, RoutedEventArgs e) => UpdateCustomizedHint();

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (IsInvitationMode)
        {
            await SubmitInvitationAsync(args).ConfigureAwait(true);
            return;
        }

        var name = NameBox.Text.Trim();
        var email = EmailBox.Text.Trim();
        string? error = null;
        if (name.Length == 0)
        {
            error = "El nombre es obligatorio.";
        }
        else if (email.Length < 3 || !email.Contains('@', StringComparison.Ordinal) || email.StartsWith('@') || email.EndsWith('@'))
        {
            error = "Introduce un email válido.";
        }
        else if (CurrentPermissions() == Permission.None)
        {
            error = "Selecciona al menos un permiso.";
        }
        else if (ScopeError() is { } scopeError)
        {
            error = scopeError;
        }
        else if (PasswordError() is { } passwordError)
        {
            error = passwordError;
        }

        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        var (level, resourceId, scopeText) = CurrentScope();
        Result = _existing is not null
            ? _existing with { Name = name, Role = SelectedRole, Permissions = CurrentPermissions(), ScopeLevel = level, ScopeResourceId = resourceId, Scope = scopeText, PreferredLanguage = SelectedLanguage }
            : new UserDto(new UserId(Guid.Empty), name, email, SelectedRole, CurrentPermissions(), Active: true, LastSeen: null, scopeText, level, resourceId, SelectedLanguage);
        NewPassword = NewPasswordBox.Password.Length > 0 ? NewPasswordBox.Password : null;
    }

    // =================================================================================================
    // P1 · ORC-210: ámbito estructurado (ScopeLevel + ScopeResourceId) y contraseña
    // =================================================================================================

    private static readonly IReadOnlyList<(ScopeLevel Level, string Label)> ScopeLevels = new[]
    {
        (ScopeLevel.Organization, "Organización"),
        (ScopeLevel.Site, "Local"),
        (ScopeLevel.Floor, "Planta"),
        (ScopeLevel.Room, "Habitación"),
        (ScopeLevel.Rack, "Rack"),
        (ScopeLevel.Device, "Equipo"),
    };

    private Guid? _pendingResourceId;
    private bool _suppressScopeText;
    private bool _scopeLoading;
    private int _scopeLoadVersion;

    private ScopeLevel SelectedScopeLevel =>
        ScopeLevelCombo.SelectedIndex >= 0 && ScopeLevelCombo.SelectedIndex < ScopeLevels.Count
            ? ScopeLevels[ScopeLevelCombo.SelectedIndex].Level
            : ScopeLevel.Organization;

    private void InitializeScope(UserDto? existing)
    {
        ScopeLevelCombo.ItemsSource = ScopeLevels.Select(l => l.Label).ToList();
        var level = existing?.ScopeLevel ?? ScopeLevel.Organization;
        if (level == ScopeLevel.Global)
        {
            level = ScopeLevel.Organization;
        }

        _pendingResourceId = existing?.ScopeResourceId;
        ScopeTextBox.Text = existing?.Scope ?? string.Empty;
        // Al abrir se conserva el texto guardado; a partir de ahí se sincroniza con el recurso elegido.
        _suppressScopeText = existing is not null;
        var index = 0;
        for (var i = 0; i < ScopeLevels.Count; i++)
        {
            if (ScopeLevels[i].Level == level)
            {
                index = i;
            }
        }

        ScopeLevelCombo.SelectedIndex = index; // dispara OnScopeLevelChanged → carga de recursos
    }

    private async void OnScopeLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            await LoadScopeResourcesAsync(SelectedScopeLevel).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AddUserDialog: error al cargar el ámbito: {ex}");
            ErrorText.Text = $"No se pudieron cargar los recursos del ámbito: {ex.Message}";
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnScopeResourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressScopeText || ScopeResourceCombo.SelectedItem is not ScopeOption option)
        {
            return;
        }

        ScopeTextBox.Text = option.Label;
    }

    private async Task LoadScopeResourcesAsync(ScopeLevel level)
    {
        var version = ++_scopeLoadVersion;
        ScopeResourceCombo.ItemsSource = null;
        ScopeResourceCombo.SelectedItem = null;

        if (level is ScopeLevel.Global or ScopeLevel.Organization)
        {
            ScopeResourceCombo.IsEnabled = false;
            ScopeResourceCombo.PlaceholderText = "Toda la organización";
            if (!_suppressScopeText)
            {
                ScopeTextBox.Text = "Organización completa";
            }

            _suppressScopeText = false;
            _pendingResourceId = null;
            _scopeLoading = false;
            ScopeProgress.IsActive = false;
            return;
        }

        ScopeResourceCombo.IsEnabled = true;
        ScopeResourceCombo.PlaceholderText = "Selecciona el recurso";
        _scopeLoading = true;
        ScopeProgress.IsActive = true;
        try
        {
            var options = await LoadOptionsAsync(level).ConfigureAwait(true);
            if (version != _scopeLoadVersion)
            {
                return; // el usuario cambió de nivel mientras cargaba
            }

            ScopeResourceCombo.ItemsSource = options;
            var pending = _pendingResourceId;
            _pendingResourceId = null;
            var match = pending is { } id ? options.FirstOrDefault(o => o.Id == id) : null;
            if (match is not null)
            {
                ScopeResourceCombo.SelectedItem = match; // con _suppressScopeText conserva el texto guardado
            }
            else if (!_suppressScopeText)
            {
                ScopeTextBox.Text = string.Empty;
            }
        }
        finally
        {
            if (version == _scopeLoadVersion)
            {
                _scopeLoading = false;
                ScopeProgress.IsActive = false;
                _suppressScopeText = false;
            }
        }
    }

    private static async Task<List<ScopeOption>> LoadOptionsAsync(ScopeLevel level)
    {
        var services = App.Services;
        switch (level)
        {
            case ScopeLevel.Site when services.GetService<ISiteQueryService>() is { } sites:
                return (await sites.GetSitesAsync().ConfigureAwait(true))
                    .Select(s => new ScopeOption(s.Id.Value, s.Name))
                    .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            case ScopeLevel.Floor when services.GetService<IResourceQueryService>() is { } resources:
                return (await resources.GetFloorRowsAsync().ConfigureAwait(true))
                    .OrderBy(f => f.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.Level)
                    .Select(f => new ScopeOption(f.Id.Value, $"{f.SiteName} · {f.Name}")).ToList();
            case ScopeLevel.Room when services.GetService<IResourceQueryService>() is { } resources:
                return (await resources.GetRoomRowsAsync().ConfigureAwait(true))
                    .Select(r => new ScopeOption(r.Id.Value, $"{r.SiteName} · {r.FloorName} · {r.Name}"))
                    .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            case ScopeLevel.Rack when services.GetService<IRackQueryService>() is { } racks:
                return (await racks.GetRacksAsync().ConfigureAwait(true))
                    .Select(r => new ScopeOption(r.Id.Value, string.IsNullOrWhiteSpace(r.Location) ? r.Name : $"{r.Name} · {r.Location}"))
                    .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            case ScopeLevel.Device when services.GetService<IResourceQueryService>() is { } resources:
                return (await resources.GetDeviceRowsAsync().ConfigureAwait(true))
                    .Select(d => new ScopeOption(d.Id.Value, $"{d.RackName} · {d.Name}"))
                    .OrderBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            default:
                return new List<ScopeOption>();
        }
    }

    private (ScopeLevel Level, Guid? ResourceId, string? Text) CurrentScope()
    {
        var level = SelectedScopeLevel;
        var text = ScopeTextBox.Text.Trim();
        if (level is ScopeLevel.Global or ScopeLevel.Organization)
        {
            return (ScopeLevel.Organization, null, text.Length == 0 ? null : text);
        }

        var option = ScopeResourceCombo.SelectedItem as ScopeOption;
        return (level, option?.Id, text.Length == 0 ? option?.Label : text);
    }

    private string? ScopeError()
    {
        var level = SelectedScopeLevel;
        if (level is ScopeLevel.Global or ScopeLevel.Organization)
        {
            return null;
        }

        if (_scopeLoading)
        {
            return "Espera a que terminen de cargarse los recursos del ámbito.";
        }

        return ScopeResourceCombo.SelectedItem is ScopeOption
            ? null
            : $"Selecciona el recurso del ámbito ({ScopeLevels.First(l => l.Level == level).Label.ToLowerInvariant()}) o elige «Organización».";
    }

    private string? PasswordError()
    {
        var password = NewPasswordBox.Password;
        var confirm = ConfirmPasswordBox.Password;
        if (password.Length == 0 && confirm.Length == 0)
        {
            return null;
        }

        if (password.Length < 4)
        {
            return "La contraseña debe tener al menos 4 caracteres.";
        }

        return password == confirm ? null : "Las contraseñas no coinciden.";
    }

    private sealed class ScopeOption
    {
        public ScopeOption(Guid id, string label)
        {
            Id = id;
            Label = label;
        }

        public Guid Id { get; }

        public string Label { get; }

        public override string ToString() => Label;
    }
}
