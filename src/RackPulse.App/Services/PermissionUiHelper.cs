using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Services;

/// <summary>
/// Ayudante ligero de permisos para la UI (P1 · ORC-210). Evalúa <see cref="IPermissionService.CanAsync"/> y aplica
/// <see cref="Control.IsEnabled"/> + <see cref="ToolTipService"/> explicativo a los controles; escucha
/// <see cref="ICurrentUserService.CurrentUserChanged"/> (que puede llegar desde cualquier hilo), lo reenvía al hilo de UI
/// como <see cref="Changed"/> y reevalúa automáticamente los controles registrados con <see cref="Register"/>.
/// </summary>
/// <remarks>
/// Uso típico en una página:
/// <code>
/// _permissions = PermissionUiHelper.TryCreate();
/// _permissions?.Register(AddButton, Permission.EditRacks, () => ResourceScopeTarget.Of(_rackId), "editar este rack");
/// await _permissions?.RefreshAsync();
/// // OnNavigatedFrom: _permissions?.Dispose();
/// </code>
/// La seguridad real está en los servicios de comando (devuelven <see cref="PermissionErrorCode.Forbidden"/>): esto solo
/// evita que el usuario pulse botones que le van a ser rechazados y le explica por qué.
/// </remarks>
public sealed class PermissionUiHelper : IDisposable
{
    private static readonly ConditionalWeakTable<Control, OriginalState> Originals = new();

    private readonly IPermissionService _permissions;
    private readonly ICurrentUserService _session;
    private readonly DispatcherQueue? _dispatcher;
    private readonly List<Registration> _registrations = new();
    private int _refreshVersion;
    private bool _disposed;

    /// <summary>Crea el ayudante. Debe crearse en el hilo de UI (captura su <see cref="DispatcherQueue"/>).</summary>
    /// <param name="permissions">Servicio de permisos.</param>
    /// <param name="session">Sesión actual.</param>
    public PermissionUiHelper(IPermissionService permissions, ICurrentUserService session)
    {
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _session.CurrentUserChanged += OnCurrentUserChanged;
    }

    /// <summary>Se lanza en el hilo de UI tras iniciar/cerrar sesión o cambiar de usuario (después de reevaluar los registros).</summary>
    public event EventHandler<CurrentUserChangedEventArgs>? Changed;

    /// <summary>Usuario con la sesión abierta, o nulo.</summary>
    public UserDto? CurrentUser => _session.CurrentUser;

    /// <summary>Servicio de sesión subyacente (para iniciar/cerrar sesión).</summary>
    public ICurrentUserService Session => _session;

    /// <summary>
    /// Crea el ayudante desde <see cref="App.Services"/>, o nulo si los servicios de sesión/permisos no están registrados
    /// (p. ej. con los datos simulados de la Fase 1): en ese caso la UI no se restringe.
    /// </summary>
    /// <returns>El ayudante o nulo.</returns>
    public static PermissionUiHelper? TryCreate()
    {
        var services = App.Services;
        if (services?.GetService<IPermissionService>() is not { } permissions || services.GetService<ICurrentUserService>() is not { } session)
        {
            return null;
        }

        return new PermissionUiHelper(permissions, session);
    }

    /// <summary>Indica si el usuario actual tiene <paramref name="required"/> sobre <paramref name="target"/> (falso ante error).</summary>
    /// <param name="required">Permisos requeridos (todos).</param>
    /// <param name="target">Recurso, o nulo para comprobar solo los flags.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si puede.</returns>
    public async Task<bool> CanAsync(Permission required, ResourceScopeTarget? target = null, CancellationToken ct = default)
    {
        try
        {
            return await _permissions.CanAsync(required, target, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"PermissionUiHelper: error al evaluar permisos: {ex}");
            return false;
        }
    }

    /// <summary>
    /// Evalúa el permiso y lo aplica a <paramref name="control"/>: habilitado con su tooltip original si puede; deshabilitado
    /// con un tooltip que explica el motivo si no.
    /// </summary>
    /// <param name="control">Control (botón, menú…).</param>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="target">Recurso afectado, o nulo.</param>
    /// <param name="action">Acción en infinitivo para el tooltip ("editar este rack"), o nulo para un texto genérico.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si el control queda habilitado.</returns>
    public async Task<bool> ApplyAsync(Control control, Permission required, ResourceScopeTarget? target = null, string? action = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(control);
        var allowed = await CanAsync(required, target, ct).ConfigureAwait(true);
        SetState(control, allowed, allowed ? null : DeniedReason(CurrentUser, required, action));
        return allowed;
    }

    /// <summary>
    /// Registra un control para reevaluarlo en cada <see cref="RefreshAsync"/> y en cada cambio de usuario. El objetivo se
    /// calcula de forma perezosa (puede depender de la selección actual). Se guarda una referencia débil al control.
    /// </summary>
    /// <param name="control">Control.</param>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="target">Calcula el recurso afectado en cada evaluación, o nulo para solo flags.</param>
    /// <param name="action">Acción en infinitivo para el tooltip.</param>
    public void Register(Control control, Permission required, Func<ResourceScopeTarget?>? target = null, string? action = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        _registrations.RemoveAll(r => !r.Control.TryGetTarget(out var c) || ReferenceEquals(c, control));
        _registrations.Add(new Registration(new WeakReference<Control>(control), required, target, action));
    }

    /// <summary>Deja de gestionar un control y le devuelve su estado original.</summary>
    /// <param name="control">Control.</param>
    public void Unregister(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        _registrations.RemoveAll(r => !r.Control.TryGetTarget(out var c) || ReferenceEquals(c, control));
        SetState(control, true, null);
    }

    /// <summary>Reevalúa todos los controles registrados (llamar tras cargar la página o cambiar la selección).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var version = ++_refreshVersion;
        foreach (var registration in _registrations.ToList())
        {
            if (!registration.Control.TryGetTarget(out var control))
            {
                _registrations.Remove(registration);
                continue;
            }

            ResourceScopeTarget? target = null;
            try
            {
                target = registration.Target?.Invoke();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PermissionUiHelper: error al calcular el objetivo: {ex}");
            }

            var allowed = await CanAsync(registration.Required, target, ct).ConfigureAwait(true);
            if (version != _refreshVersion || _disposed)
            {
                return; // otra evaluación más reciente manda
            }

            SetState(control, allowed, allowed ? null : DeniedReason(CurrentUser, registration.Required, registration.Action));
        }
    }

    /// <summary>Deja de escuchar la sesión y restaura los controles registrados.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.CurrentUserChanged -= OnCurrentUserChanged;
        _registrations.Clear();
    }

    /// <summary>Texto explicativo de un permiso denegado.</summary>
    /// <param name="user">Usuario actual, o nulo.</param>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="action">Acción en infinitivo, o nulo.</param>
    /// <returns>Texto para el tooltip.</returns>
    public static string DeniedReason(UserDto? user, Permission required, string? action = null)
    {
        var what = string.IsNullOrWhiteSpace(action) ? "realizar esta acción" : action;
        if (user is null)
        {
            return $"Inicia sesión para {what}.";
        }

        if (!user.Active)
        {
            return $"El usuario {user.Name} está desactivado.";
        }

        var missing = required & ~user.Permissions;
        if (user.Role != UserRole.Owner && missing != Permission.None)
        {
            return $"{user.Name} ({RoleLabel(user.Role)}) no tiene permiso para {what}: falta «{PermissionLabels(missing)}».";
        }

        return $"Fuera del ámbito de {user.Name} ({DescribeScope(user)}): no puede {what}.";
    }

    /// <summary>Etiqueta en español de un rol.</summary>
    /// <param name="role">Rol.</param>
    /// <returns>Etiqueta.</returns>
    public static string RoleLabel(UserRole role) => role switch
    {
        UserRole.Owner => "Propietario",
        UserRole.Admin => "Administrador",
        UserRole.Technician => "Técnico",
        UserRole.Viewer => "Lector",
        _ => role.ToString(),
    };

    /// <summary>Etiqueta en español de un nivel de ámbito.</summary>
    /// <param name="level">Nivel.</param>
    /// <returns>Etiqueta.</returns>
    public static string ScopeLevelLabel(ScopeLevel level) => level switch
    {
        ScopeLevel.Global or ScopeLevel.Organization => "Organización",
        ScopeLevel.Site => "Local",
        ScopeLevel.Floor => "Planta",
        ScopeLevel.Room => "Habitación",
        ScopeLevel.Rack => "Rack",
        ScopeLevel.Device => "Equipo",
        _ => level.ToString(),
    };

    /// <summary>Ámbito legible de un usuario ("Organización completa", "Planta · HQ P1"…).</summary>
    /// <param name="user">Usuario.</param>
    /// <returns>Texto.</returns>
    public static string DescribeScope(UserDto user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var level = user.ScopeLevel ?? ScopeLevel.Global;
        if (level is ScopeLevel.Global or ScopeLevel.Organization)
        {
            return "Organización completa";
        }

        return string.IsNullOrWhiteSpace(user.Scope) ? ScopeLevelLabel(level) : $"{ScopeLevelLabel(level)} · {user.Scope}";
    }

    /// <summary>Etiquetas en español de un conjunto de permisos.</summary>
    /// <param name="permissions">Permisos.</param>
    /// <returns>Texto separado por comas.</returns>
    public static string PermissionLabels(Permission permissions)
    {
        var labels = new List<string>();
        if (permissions.HasFlag(Permission.View)) labels.Add("Ver");
        if (permissions.HasFlag(Permission.EditRacks)) labels.Add("Editar racks");
        if (permissions.HasFlag(Permission.EditCabling)) labels.Add("Editar cableado");
        if (permissions.HasFlag(Permission.EditNetworks)) labels.Add("Editar redes");
        if (permissions.HasFlag(Permission.ManageUsers)) labels.Add("Gestionar usuarios");
        if (permissions.HasFlag(Permission.ManageBilling)) labels.Add("Gestionar pagos");
        if (permissions.HasFlag(Permission.ImportExport)) labels.Add("Importar/Exportar");
        return labels.Count == 0 ? "ninguno" : string.Join(", ", labels);
    }

    private static void SetState(Control control, bool allowed, string? reason)
    {
        var original = Originals.GetValue(control, c => new OriginalState(ToolTipService.GetToolTip(c)));
        control.IsEnabled = allowed;
        ToolTipService.SetToolTip(control, allowed ? original.ToolTip : reason);
    }

    private void OnCurrentUserChanged(object? sender, CurrentUserChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            _ = RaiseAsync(e);
        }
        else
        {
            _dispatcher.TryEnqueue(() => _ = RaiseAsync(e));
        }
    }

    private async Task RaiseAsync(CurrentUserChangedEventArgs e)
    {
        try
        {
            await RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"PermissionUiHelper: error al reevaluar permisos: {ex}");
        }

        if (!_disposed)
        {
            Changed?.Invoke(this, e);
        }
    }

    private sealed record Registration(WeakReference<Control> Control, Permission Required, Func<ResourceScopeTarget?>? Target, string? Action);

    private sealed class OriginalState
    {
        public OriginalState(object? toolTip) => ToolTip = toolTip;

        public object? ToolTip { get; }
    }
}
