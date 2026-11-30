using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Users;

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

    /// <summary>P3 · ORC-222: idioma preferido del perfil («Español · es-ES»).</summary>
    public string LanguageCode => RackPulse.Contracts.Localization.SupportedLanguages.Normalize(User.PreferredLanguage);

    /// <summary>Texto del idioma preferido para la tabla.</summary>
    public string LanguageText => $"{RackPulse.Contracts.Localization.SupportedLanguages.DisplayNameOf(LanguageCode)} · {LanguageCode}";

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

/// <summary>Fila de la lista de invitaciones (P3 · ORC-225).</summary>
public sealed class InvitationRowItem
{
    public InvitationRowItem(UserInvitationDto invitation, DateTimeOffset nowUtc, bool canManage)
    {
        Invitation = invitation;
        RoleText = PermissionCatalog.RoleLabel(invitation.Role);
        StatusText = StatusLabel(invitation.Status);
        ExpiresText = invitation.ExpiresAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture);
        RemainingText = RemainingLabel(invitation, nowUtc);
        ResentText = invitation.ResentCount switch
        {
            0 => "No reenviada",
            1 => "1 vez",
            var n => $"{n} veces",
        };
        LastSentText = $"Último envío: {invitation.LastSentAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.CurrentCulture)}";
        InvitedByText = string.IsNullOrWhiteSpace(invitation.InvitedByEmail) ? "Invitado por: sistema" : $"Invitado por: {invitation.InvitedByEmail}";
        var open = invitation.Status is InvitationStatus.Pending or InvitationStatus.Expired;
        CanCopy = canManage && invitation.Status == InvitationStatus.Pending;
        CanResend = canManage && open;
        CanRevoke = canManage && open;
        CopyTip = invitation.Status == InvitationStatus.Pending
            ? "Copiar enlace de invitación"
            : "Solo se puede copiar el enlace de una invitación pendiente (reenvíala si caducó)";
        ResendTip = open
            ? "Reenviar: renueva la caducidad a 7 días y genera un enlace nuevo"
            : "No se puede reenviar una invitación aceptada o revocada";
        RevokeTip = open ? "Revocar invitación: el enlace deja de funcionar" : "La invitación ya está cerrada";
    }

    public UserInvitationDto Invitation { get; }
    public string Email => Invitation.Email;
    public string Link => Invitation.Link;
    public string RoleText { get; }
    public string StatusText { get; }
    public bool IsPending => Invitation.Status == InvitationStatus.Pending;
    public bool IsExpired => Invitation.Status == InvitationStatus.Expired;
    public bool IsAccepted => Invitation.Status == InvitationStatus.Accepted;
    public bool IsRevoked => Invitation.Status == InvitationStatus.Revoked;
    public string ExpiresText { get; }
    public string RemainingText { get; }
    public string ResentText { get; }
    public string LastSentText { get; }
    public string InvitedByText { get; }
    public bool CanCopy { get; }
    public bool CanResend { get; }
    public bool CanRevoke { get; }
    public string CopyTip { get; }
    public string ResendTip { get; }
    public string RevokeTip { get; }

    public static string StatusLabel(InvitationStatus status) => status switch
    {
        InvitationStatus.Pending => "Pendiente",
        InvitationStatus.Expired => "Caducada",
        InvitationStatus.Accepted => "Aceptada",
        InvitationStatus.Revoked => "Revocada",
        _ => status.ToString(),
    };

    /// <summary>Días restantes o tiempo desde la caducidad / cierre.</summary>
    public static string RemainingLabel(UserInvitationDto invitation, DateTimeOffset nowUtc)
    {
        switch (invitation.Status)
        {
            case InvitationStatus.Accepted:
                return invitation.AcceptedAtUtc is { } a ? $"Aceptada el {a.ToLocalTime():dd/MM/yyyy}" : "Aceptada";
            case InvitationStatus.Revoked:
                return invitation.RevokedAtUtc is { } r ? $"Revocada el {r.ToLocalTime():dd/MM/yyyy}" : "Revocada";
            case InvitationStatus.Expired:
                var ago = (int)Math.Floor((nowUtc - invitation.ExpiresAtUtc).TotalDays);
                return ago <= 0 ? "Caducó hoy" : ago == 1 ? "Caducó hace 1 día" : $"Caducó hace {ago} días";
            default:
                var left = invitation.ExpiresAtUtc - nowUtc;
                if (left.TotalHours < 24)
                {
                    var hours = Math.Max(1, (int)Math.Ceiling(left.TotalHours));
                    return hours == 1 ? "Queda menos de 1 hora" : $"Quedan {hours} horas";
                }

                var days = (int)Math.Ceiling(left.TotalDays);
                return days == 1 ? "Queda 1 día" : $"Quedan {days} días";
        }
    }
}

/// <summary>Usuarios, roles y permisos granulares (D26 / L26).</summary>
public sealed partial class UsersViewModel : ObservableObject
{
    /// <summary>Opciones del filtro de rol; el índice 0 es «Todos».</summary>
    public static readonly IReadOnlyList<string> RoleFilters =
        new[] { "Todos los roles" }.Concat(PermissionCatalog.Roles.Select(PermissionCatalog.RoleLabel)).ToList();

    /// <summary>Opciones del filtro de estado de invitaciones; el índice 0 es «Todas».</summary>
    public static readonly IReadOnlyList<(InvitationStatus? Status, string Label)> InvitationFilters = new (InvitationStatus?, string)[]
    {
        (null, "Todas las invitaciones"),
        (InvitationStatus.Pending, "Pendientes"),
        (InvitationStatus.Expired, "Caducadas"),
        (InvitationStatus.Accepted, "Aceptadas"),
        (InvitationStatus.Revoked, "Revocadas"),
    };

    private readonly IUserDirectoryService _directory;
    private readonly IUserInvitationService? _invitations;
    private readonly List<UserDto> _all = new();
    private readonly List<UserInvitationDto> _allInvitations = new();
    private int _loadVersion;
    private int _invitationLoadVersion;

    [ObservableProperty]
    private bool _isLoadingInvitations;

    [ObservableProperty]
    private int _invitationFilterIndex;

    [ObservableProperty]
    private bool _canManageInvitations = true;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _roleFilterIndex;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <param name="directory">Directorio de usuarios.</param>
    /// <param name="invitations">Invitaciones reales (P3 · ORC-225), o nulo si no hay servicio registrado.</param>
    public UsersViewModel(IUserDirectoryService directory, IUserInvitationService? invitations = null)
    {
        _directory = directory;
        _invitations = invitations;
    }

    // =================================================================================================
    // P3 · ORC-225: invitaciones
    // =================================================================================================

    /// <summary>Invitaciones visibles (según el filtro de estado).</summary>
    public ObservableCollection<InvitationRowItem> Invitations { get; } = new();

    /// <summary>Hay servicio de invitaciones (SQLite).</summary>
    public bool HasInvitationService => _invitations is not null;

    /// <summary>Opciones del combo de filtro por estado.</summary>
    public IReadOnlyList<string> InvitationFilterOptions { get; } = InvitationFilters.Select(f => f.Label).ToList();

    /// <summary>Invitaciones pendientes (vigentes) en total.</summary>
    public int PendingInvitationCount => _allInvitations.Count(i => i.Status == InvitationStatus.Pending);

    /// <summary>Texto de la pestaña «Invitaciones» con el número de pendientes.</summary>
    public string InvitationsTabText => PendingInvitationCount > 0 ? $"Invitaciones ({PendingInvitationCount})" : "Invitaciones";

    public string InvitationsFooterText => $"{Invitations.Count} de {_allInvitations.Count} invitaciones · {PendingInvitationCount} pendientes";

    public bool IsInvitationsEmpty => !IsLoadingInvitations && Invitations.Count == 0;

    public string InvitationsEmptyText => _allInvitations.Count == 0
        ? "Todavía no hay invitaciones. Usa «Invitar usuario» para enviar la primera."
        : "No hay invitaciones con este estado.";

    partial void OnInvitationFilterIndexChanged(int value) => ApplyInvitationFilter();

    partial void OnCanManageInvitationsChanged(bool value) => ApplyInvitationFilter();

    partial void OnIsLoadingInvitationsChanged(bool value) => OnPropertyChanged(nameof(IsInvitationsEmpty));

    /// <summary>Recarga las invitaciones (no lanza: devuelve el mensaje de error, o nulo).</summary>
    public async Task<string?> LoadInvitationsAsync()
    {
        if (_invitations is null)
        {
            return null;
        }

        var version = ++_invitationLoadVersion;
        IsLoadingInvitations = true;
        try
        {
            var list = await _invitations.GetInvitationsAsync().ConfigureAwait(true);
            if (version != _invitationLoadVersion)
            {
                return null;
            }

            _allInvitations.Clear();
            _allInvitations.AddRange(list);
            ApplyInvitationFilter();
            return null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UsersViewModel: error al cargar invitaciones: {ex}");
            return $"No se pudieron cargar las invitaciones: {ex.Message}";
        }
        finally
        {
            if (version == _invitationLoadVersion)
            {
                IsLoadingInvitations = false;
            }
        }
    }

    /// <summary>Crea una invitación real (caduca a los 7 días) y recarga la lista.</summary>
    public async Task<CommandResult<UserInvitationDto>> CreateInvitationAsync(CreateInvitationRequest request)
    {
        if (_invitations is null)
        {
            return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.Unexpected, "Las invitaciones no están disponibles con los datos simulados.");
        }

        var result = await _invitations.CreateInvitationAsync(request).ConfigureAwait(true);
        if (result.Succeeded && result.Value is { } created)
        {
            StatusMessage = $"Invitación enviada a {created.Email}; caduca el {created.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy HH:mm}.";
            await LoadInvitationsAsync().ConfigureAwait(true);
        }

        return result;
    }

    /// <summary>Reenvía (renueva +7 días y rota el enlace) y recarga la lista.</summary>
    public async Task<CommandResult<UserInvitationDto>> ResendInvitationAsync(UserInvitationId id)
    {
        if (_invitations is null)
        {
            return CommandResult<UserInvitationDto>.Fail(CommandErrorCode.Unexpected, "Las invitaciones no están disponibles.");
        }

        var result = await _invitations.ResendInvitationAsync(id).ConfigureAwait(true);
        if (result.Succeeded)
        {
            await LoadInvitationsAsync().ConfigureAwait(true);
        }

        return result;
    }

    /// <summary>Revoca una invitación y recarga la lista.</summary>
    public async Task<CommandResult> RevokeInvitationAsync(UserInvitationId id)
    {
        if (_invitations is null)
        {
            return CommandResult.Fail(CommandErrorCode.Unexpected, "Las invitaciones no están disponibles.");
        }

        var result = await _invitations.RevokeInvitationAsync(id).ConfigureAwait(true);
        if (result.Succeeded)
        {
            await LoadInvitationsAsync().ConfigureAwait(true);
        }

        return result;
    }

    private void ApplyInvitationFilter()
    {
        var index = InvitationFilterIndex;
        var status = index > 0 && index < InvitationFilters.Count ? InvitationFilters[index].Status : null;
        var now = DateTimeOffset.UtcNow;
        Invitations.Clear();
        foreach (var invitation in _allInvitations)
        {
            if (status is { } s && invitation.Status != s)
            {
                continue;
            }

            Invitations.Add(new InvitationRowItem(invitation, now, CanManageInvitations));
        }

        OnPropertyChanged(nameof(InvitationsFooterText));
        OnPropertyChanged(nameof(IsInvitationsEmpty));
        OnPropertyChanged(nameof(InvitationsEmptyText));
        OnPropertyChanged(nameof(PendingInvitationCount));
        OnPropertyChanged(nameof(InvitationsTabText));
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
        StatusMessage = $"Usuario {created.Email} añadido.";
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
