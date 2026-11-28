using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Users;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Users;

/// <summary>
/// Modal invitar / editar usuario (ORC-191, D27 / L27): nombre, email, rol con autorrelleno de
/// los permisos <see cref="Permission"/> por defecto y ajuste granular antes de guardar.
/// No llama al servicio: el llamador lee <see cref="Result"/> y usa <c>InviteAsync</c> o
/// <c>UpdateUserAsync</c>. El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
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

        UpdateCustomizedHint();
        Opened += (_, _) => NameBox.Focus(FocusState.Programmatic);
    }

    /// <summary>Usuario resultante tras pulsar el botón principal, o nulo si se canceló.</summary>
    public UserDto? Result { get; private set; }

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

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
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

        if (error is not null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            args.Cancel = true;
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        Result = _existing is not null
            ? _existing with { Name = name, Role = SelectedRole, Permissions = CurrentPermissions() }
            : new UserDto(new UserId(Guid.Empty), name, email, SelectedRole, CurrentPermissions(), Active: true, LastSeen: null);
    }
}
