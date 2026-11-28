using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Users;

/// <summary>Textos y catálogo de permisos y roles compartidos por la página y el diálogo.</summary>
public static class PermissionCatalog
{
    /// <summary>Permisos granulares en el orden de la matriz.</summary>
    public static readonly IReadOnlyList<(Permission Flag, string Label)> All = new[]
    {
        (Permission.View, "Ver"),
        (Permission.EditRacks, "Racks"),
        (Permission.EditCabling, "Cableado"),
        (Permission.EditNetworks, "Redes"),
        (Permission.ManageUsers, "Usuarios"),
        (Permission.ManageBilling, "Pagos"),
        (Permission.ImportExport, "Importar/Exportar"),
    };

    /// <summary>Todos los permisos combinados.</summary>
    public static Permission Full => All.Aggregate(Permission.None, (acc, p) => acc | p.Flag);

    /// <summary>Roles en orden de mayor a menor privilegio.</summary>
    public static readonly IReadOnlyList<UserRole> Roles = new[] { UserRole.Owner, UserRole.Admin, UserRole.Technician, UserRole.Viewer };

    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Owner => "Propietario",
        UserRole.Admin => "Administrador",
        UserRole.Technician => "Técnico",
        UserRole.Viewer => "Lector",
        _ => role.ToString(),
    };

    /// <summary>Plantilla de respaldo cuando el servicio no devuelve el rol.</summary>
    public static Permission FallbackDefaults(UserRole role) => role switch
    {
        UserRole.Owner => Full,
        UserRole.Admin => Full & ~Permission.ManageBilling,
        UserRole.Technician => Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks,
        _ => Permission.View,
    };

    public static IReadOnlyList<string> Labels(Permission permissions)
    {
        if ((permissions & Full) == Full)
        {
            return new[] { "Acceso total" };
        }

        var list = All.Where(p => permissions.HasFlag(p.Flag)).Select(p => p.Label).ToList();
        if (list.Count == 0)
        {
            list.Add("Sin permisos");
        }

        return list;
    }

    public static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpper(CultureInfo.CurrentCulture),
            _ => string.Concat(parts[0][..1], parts[^1][..1]).ToUpper(CultureInfo.CurrentCulture),
        };
    }
}

/// <summary>Celda de la matriz de permisos de un rol.</summary>
public sealed class PermissionCell
{
    public PermissionCell(string label, bool granted)
    {
        Label = label;
        Granted = granted;
    }

    public string Label { get; }
    public bool Granted { get; }
    public bool NotGranted => !Granted;
}

/// <summary>Fila de la sección de roles con su plantilla de permisos.</summary>
public sealed class RoleItem
{
    public RoleItem(RoleDto role)
    {
        Role = role;
        RoleText = PermissionCatalog.RoleLabel(role.Role);
        Cells = PermissionCatalog.All.Select(p => new PermissionCell(p.Label, role.Defaults.HasFlag(p.Flag))).ToList();
    }

    public RoleDto Role { get; }
    public string DisplayName => string.IsNullOrWhiteSpace(Role.DisplayName) ? RoleText : Role.DisplayName;
    public string RoleText { get; }
    public IReadOnlyList<PermissionCell> Cells { get; }
}

/// <summary>Fila de la tabla de usuarios (D26 / L26).</summary>
public sealed class UserRowItem
{
    public UserRowItem(UserDto user)
    {
        User = user;
        Initials = PermissionCatalog.Initials(user.Name);
        RoleText = PermissionCatalog.RoleLabel(user.Role);
        IsPrivileged = user.Role is UserRole.Owner or UserRole.Admin;
        PermissionLabels = PermissionCatalog.Labels(user.Permissions);
        LastSeenText = user.LastSeen is { } seen
            ? seen.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture)
            : "Nunca";
    }

    public UserDto User { get; }
    public string Initials { get; }
    public string Name => User.Name;
    public string Email => User.Email;
    public string RoleText { get; }
    public bool IsPrivileged { get; }
    public bool IsStandard => !IsPrivileged;
    public IReadOnlyList<string> PermissionLabels { get; }
    public string ScopeText => User.Scope ?? string.Empty;
    public bool HasScope => !string.IsNullOrWhiteSpace(User.Scope);
    public bool IsActive => User.Active;
    public bool IsInactive => !User.Active;
    public string StatusText => User.Active ? "Activo" : "Inactivo";
    public string LastSeenText { get; }
    public string ToggleActiveLabel => User.Active ? "Desactivar usuario" : "Activar usuario";

    /// <summary>Glifo de Segoe Fluent Icons: bloquear (desactivar) o desbloquear (activar).</summary>
    public string ToggleActiveGlyph => User.Active ? "" : "";
}

/// <summary>Usuarios, roles y permisos granulares (D26 / L26).</summary>
public sealed partial class UsersViewModel : ObservableObject
{
    /// <summary>Opciones del filtro de rol; el índice 0 es «Todos».</summary>
    public static readonly IReadOnlyList<string> RoleFilters =
        new[] { "Todos los roles" }.Concat(PermissionCatalog.Roles.Select(PermissionCatalog.RoleLabel)).ToList();

    private readonly IUserDirectoryService _directory;
    private readonly List<UserDto> _all = new();
    private int _loadVersion;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _roleFilterIndex;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public UsersViewModel(IUserDirectoryService directory)
    {
        _directory = directory;
    }

    public ObservableCollection<UserRowItem> Users { get; } = new();

    public ObservableCollection<RoleItem> Roles { get; } = new();

    /// <summary>Roles cargados, para la plantilla del diálogo.</summary>
    public IReadOnlyList<RoleDto> RoleTemplates => Roles.Select(r => r.Role).ToList();

    public IReadOnlyList<string> RoleFilterOptions => RoleFilters;

    /// <summary>Cabeceras de columna de la matriz de roles.</summary>
    public IReadOnlyList<string> PermissionHeaders { get; } = PermissionCatalog.All.Select(p => p.Label).ToList();

    public string CountText => _all.Count == 1 ? "1 usuario" : $"{_all.Count} usuarios";

    public string FooterText => $"{Users.Count} de {_all.Count} usuarios";

    public bool HasStatusMessage => StatusMessage.Length > 0;

    public bool IsEmpty => !IsLoading && Users.Count == 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnRoleFilterIndexChanged(int value) => ApplyFilter();

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasStatusMessage));

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var usersTask = _directory.GetUsersAsync();
            var rolesTask = _directory.GetRolesAsync();
            await Task.WhenAll(usersTask, rolesTask).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _all.Clear();
            _all.AddRange(usersTask.Result.OrderBy(u => u.Role).ThenBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase));

            Roles.Clear();
            foreach (var role in rolesTask.Result.OrderBy(r => r.Role))
            {
                Roles.Add(new RoleItem(role));
            }

            ApplyFilter();
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(CountText));
                OnPropertyChanged(nameof(RoleTemplates));
            }
        }
    }

    /// <summary>Invita a un usuario (resultado del diálogo D27).</summary>
    public async Task InviteAsync(UserDto user)
    {
        var created = await _directory.InviteAsync(user).ConfigureAwait(true);
        StatusMessage = $"Invitación enviada a {created.Email} (simulada, en memoria).";
        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>Guarda los cambios de rol y permisos de un usuario existente.</summary>
    public async Task UpdateAsync(UserDto user)
    {
        await _directory.UpdateUserAsync(user).ConfigureAwait(true);
        StatusMessage = $"Permisos de {user.Name} actualizados.";
        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ToggleActiveAsync(UserRowItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.User.Active)
        {
            await _directory.DeactivateAsync(item.User.Id).ConfigureAwait(true);
            StatusMessage = $"{item.Name} desactivado.";
        }
        else
        {
            await _directory.UpdateUserAsync(item.User with { Active = true }).ConfigureAwait(true);
            StatusMessage = $"{item.Name} activado.";
        }

        await LoadAsync().ConfigureAwait(true);
    }

    private void ApplyFilter()
    {
        var text = SearchText.Trim();
        UserRole? role = RoleFilterIndex > 0 && RoleFilterIndex <= PermissionCatalog.Roles.Count
            ? PermissionCatalog.Roles[RoleFilterIndex - 1]
            : null;

        Users.Clear();
        foreach (var u in _all)
        {
            if (role is { } r && u.Role != r)
            {
                continue;
            }

            if (text.Length > 0
                && !u.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                && !u.Email.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            Users.Add(new UserRowItem(u));
        }

        OnPropertyChanged(nameof(FooterText));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
