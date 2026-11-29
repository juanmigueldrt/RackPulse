using System.Runtime.CompilerServices;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;

namespace RackPulse.Data.Commands;

/// <summary>
/// Excepción de permiso denegado que lanzan los servicios de escritura "clásicos" (<c>Sqlite*Service</c>, que comunican
/// los errores con excepciones). <see cref="CommandGuard"/> la traduce a un <see cref="CommandResult"/> fallido con
/// <see cref="Code"/> (<see cref="PermissionErrorCode.Forbidden"/> o <see cref="PermissionErrorCode.NotAuthenticated"/>).
/// </summary>
public sealed class PermissionDeniedException : UnauthorizedAccessException
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="code">Código de <see cref="PermissionErrorCode"/>.</param>
    /// <param name="message">Mensaje legible en español.</param>
    public PermissionDeniedException(string code, string message)
        : base(message)
        => Code = code;

    /// <summary>Código de <see cref="PermissionErrorCode"/>.</summary>
    public string Code { get; }
}

/// <summary>
/// Puerta de permisos común de los servicios de escritura (P1 · ORC-210). Se comprueba al inicio de cada operación,
/// antes de abrir ninguna unidad de trabajo, así un rechazo nunca escribe en SQLite.
/// <list type="bullet">
/// <item>Sin <see cref="IPermissionService"/> (servicio construido a mano) no aplica restricciones.</item>
/// <item>Si la sesión <b>nunca</b> se ha abierto en este proceso (tests o herramientas que no pasan por
/// <c>InitializeRackPulseDatabase</c>), abre la sesión por defecto igual que el arranque de la app. Tras un
/// <c>SignOutAsync</c> explícito no la reabre: las escrituras fallan con <see cref="PermissionErrorCode.NotAuthenticated"/>.</item>
/// <item>Si el recurso no existe (cadena de ancestros vacía) solo se comprueban los flags y el comando devuelve su NotFound.</item>
/// <item>Un equipo final sin roseta no cuelga de ninguna planta: solo se comprueban los flags.</item>
/// </list>
/// </summary>
internal sealed class PermissionGate
{
    private static readonly ConditionalWeakTable<ICurrentUserService, SessionTracker> Trackers = new();

    private readonly IPermissionService? _permissions;
    private readonly ICurrentUserService? _session;
    private readonly SessionTracker? _tracker;

    /// <summary>Crea la puerta.</summary>
    /// <param name="permissions">Servicio de permisos, o nulo para no restringir.</param>
    /// <param name="session">Sesión actual, o nulo.</param>
    public PermissionGate(IPermissionService? permissions, ICurrentUserService? session)
    {
        _permissions = permissions;
        _session = session;
        if (session is not null) _tracker = Trackers.GetValue(session, s => new SessionTracker(s));
    }

    /// <summary>Puerta sin restricciones.</summary>
    public static PermissionGate None { get; } = new(null, null);

    /// <summary>Comprueba el permiso sobre todos los objetivos (sin objetivos: solo flags).</summary>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="action">Acción en infinitivo para el mensaje ("editar este rack").</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <param name="targets">Recursos afectados (los nulos se ignoran).</param>
    /// <returns>Nulo si puede; si no, el fallo a devolver.</returns>
    public async Task<CommandResult?> CheckAsync(Permission required, string action, CancellationToken ct, params ResourceScopeTarget?[] targets)
    {
        if (_permissions is null) return null;
        if (await BootstrapAsync(ct).ConfigureAwait(false)) return null; // instalación sin usuarios

        var list = targets.Where(t => t is not null).Distinct().ToList();
        if (list.Count == 0) list.Add(null);
        foreach (var target in list)
        {
            var effective = await EffectiveTargetAsync(target, ct).ConfigureAwait(false);
            var result = await _permissions.EnsureAsync(required, effective, ct).ConfigureAwait(false);
            if (result.Failed)
            {
                var code = result.ErrorCode ?? PermissionErrorCode.Forbidden;
                var reason = result.Errors.FirstOrDefault()?.Message ?? result.ErrorMessage ?? string.Empty;
                var message = code == PermissionErrorCode.NotAuthenticated
                    ? $"Inicia sesión para {action}. {reason}".TrimEnd()
                    : $"Permiso denegado: no puedes {action}. {reason}".TrimEnd();
                return CommandResult.Fail(code, message, target?.Id is { } id && id != Guid.Empty ? id : null);
            }
        }
        return null;
    }

    /// <summary>Como <see cref="CheckAsync"/> pero con el fallo tipado.</summary>
    public async Task<CommandResult<T>?> CheckAsync<T>(Permission required, string action, CancellationToken ct, params ResourceScopeTarget?[] targets)
        => await CheckAsync(required, action, ct, targets).ConfigureAwait(false) is { } failure ? CommandResult<T>.FromFailure(failure) : null;

    /// <summary>Para los servicios que comunican errores con excepciones: lanza <see cref="PermissionDeniedException"/>.</summary>
    public async Task ThrowIfDeniedAsync(Permission required, string action, CancellationToken ct, params ResourceScopeTarget?[] targets)
    {
        if (await CheckAsync(required, action, ct, targets).ConfigureAwait(false) is { } failure)
            throw new PermissionDeniedException(failure.ErrorCode ?? PermissionErrorCode.Forbidden, failure.ErrorMessage ?? "Permiso denegado.");
    }

    /// <summary>Usuario de la sesión actual (tras el arranque por defecto si procede).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El usuario o nulo.</returns>
    public async Task<UserDto?> CurrentUserAsync(CancellationToken ct)
    {
        if (_session is null) return null;
        if (_permissions is not null) await BootstrapAsync(ct).ConfigureAwait(false);
        return _session.CurrentUser;
    }

    /// <summary>Indica si la puerta aplica restricciones.</summary>
    public bool Enforced => _permissions is not null;

    /// <summary>
    /// Abre la sesión por defecto si la sesión nunca se abrió. Devuelve verdadero (sin restricciones) solo si, además, la
    /// base no tiene ningún usuario activo (instalación recién creada o base de pruebas sin sembrar): no hay a quién
    /// pedir credenciales y la Actividad se firma como <see cref="Services.ActivityRecorder.SystemUserName"/>.
    /// </summary>
    private async Task<bool> BootstrapAsync(CancellationToken ct)
    {
        if (_session is null || _tracker is null) return false;
        if (_session.CurrentUser is not null)
        {
            _tracker.Observed = true;
            return false;
        }
        if (_tracker.Observed) return false; // cierre de sesión explícito: no se reabre
        return await _session.EnsureDefaultSessionAsync(ct).ConfigureAwait(false) is null;
    }

    private async Task<ResourceScopeTarget?> EffectiveTargetAsync(ResourceScopeTarget? target, CancellationToken ct)
    {
        if (target is null || target.Kind == ResourceScopeKind.Organization || _permissions is null) return target;
        var user = _session?.CurrentUser;
        if (user is null || user.Role == UserRole.Owner) return target;
        if ((user.ScopeLevel ?? ScopeLevel.Global) is ScopeLevel.Global or ScopeLevel.Organization) return target;

        var ancestry = await _permissions.ResolveAncestryAsync(target, ct).ConfigureAwait(false);
        if (ancestry.Count == 0) return null; // no existe: que el comando devuelva NotFound
        if (target.Kind == ResourceScopeKind.Endpoint
            && !ancestry.Any(a => a.Kind is ResourceScopeKind.Outlet or ResourceScopeKind.Room or ResourceScopeKind.Floor or ResourceScopeKind.Site))
        {
            return null; // equipo final suelto: no cuelga de ningún ámbito estructural
        }
        return target;
    }

    /// <summary>Recuerda si la sesión de un <see cref="ICurrentUserService"/> se abrió o cambió alguna vez.</summary>
    private sealed class SessionTracker
    {
        public SessionTracker(ICurrentUserService session)
        {
            Observed = session.CurrentUser is not null;
            session.CurrentUserChanged += (_, _) => Observed = true;
        }

        public volatile bool Observed;
    }
}

/// <summary>Atajos de objetivos de permisos.</summary>
internal static class PermissionTargets
{
    /// <summary>Objetivo de un nodo de topología (puerto, roseta o equipo final).</summary>
    public static ResourceScopeTarget Of(TopologyNodeRef node) => node.Kind switch
    {
        TopologyNodeKind.Port => new ResourceScopeTarget(ResourceScopeKind.Port, node.Id),
        TopologyNodeKind.Outlet => new ResourceScopeTarget(ResourceScopeKind.Outlet, node.Id),
        _ => new ResourceScopeTarget(ResourceScopeKind.Endpoint, node.Id),
    };

    /// <summary>Planta opcional.</summary>
    public static ResourceScopeTarget? Of(FloorId? id) => id is { } f ? ResourceScopeTarget.Of(f) : null;

    /// <summary>Habitación opcional.</summary>
    public static ResourceScopeTarget? Of(RoomId? id) => id is { } r ? ResourceScopeTarget.Of(r) : null;

    /// <summary>Rack opcional.</summary>
    public static ResourceScopeTarget? Of(RackId? id) => id is { } r ? ResourceScopeTarget.Of(r) : null;

    /// <summary>Roseta opcional.</summary>
    public static ResourceScopeTarget? Of(OutletId? id) => id is { } o ? ResourceScopeTarget.Of(o) : null;

    /// <summary>Puerto opcional.</summary>
    public static ResourceScopeTarget? Of(PortId? id) => id is { } p ? ResourceScopeTarget.Of(p) : null;
}
