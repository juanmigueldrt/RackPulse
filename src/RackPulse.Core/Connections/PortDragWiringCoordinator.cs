using System.Globalization;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;

namespace RackPulse.Core.Connections;

/// <summary>Resultado de un intento de cableado por arrastre de puerto a puerto (P2 · ORC-221).</summary>
public enum PortDragWiringOutcome
{
    /// <summary>Conexión creada (puede llevar avisos no bloqueantes).</summary>
    Created,

    /// <summary>Se soltó sobre el mismo puerto: no se hace nada.</summary>
    SamePort,

    /// <summary>El usuario no tiene permiso para cablear en este rack.</summary>
    Denied,

    /// <summary><see cref="ITopologyValidationService"/> devolvió errores bloqueantes: no se crea nada.</summary>
    Invalid,

    /// <summary>El comando de alta falló (permiso en backend, carrera con otro cambio, error de E/S…).</summary>
    Failed,

    /// <summary>No hay servicios de validación/cableado registrados (p. ej. datos simulados).</summary>
    Unavailable,
}

/// <summary>Datos visibles de un extremo para los mensajes («SW-CORE-01 · Puerto 12») y la orientación del latiguillo.</summary>
/// <param name="PortId">Puerto.</param>
/// <param name="DeviceName">Nombre del equipo.</param>
/// <param name="PortNumber">Número del puerto.</param>
/// <param name="DeviceKind">Tipo de equipo.</param>
public sealed record PortDragEndpointInfo(PortId PortId, string DeviceName, int PortNumber, DeviceKind DeviceKind)
{
    /// <summary>«Equipo · Puerto N».</summary>
    public string Label => string.Create(CultureInfo.CurrentCulture, $"{DeviceName} · Puerto {PortNumber}");
}

/// <summary>Resultado de <see cref="PortDragWiringCoordinator.TryConnectAsync"/>.</summary>
/// <param name="Outcome">Resultado.</param>
/// <param name="Message">Mensaje listo para la <c>InfoBar</c> del editor.</param>
/// <param name="Connection">Conexión creada, o nula.</param>
/// <param name="Warnings">Avisos no bloqueantes (validación previa o del comando).</param>
/// <param name="Errors">Errores bloqueantes de la validación o del comando.</param>
public sealed record PortDragWiringResult(
    PortDragWiringOutcome Outcome,
    string Message,
    ConnectionDto? Connection = null,
    IReadOnlyList<TopologyIssue>? Warnings = null,
    IReadOnlyList<TopologyIssue>? Errors = null)
{
    /// <summary>Verdadero si se creó la conexión.</summary>
    public bool Succeeded => Outcome == PortDragWiringOutcome.Created;

    /// <summary>Verdadero si hay avisos no bloqueantes.</summary>
    public bool HasWarnings => Warnings is { Count: > 0 };
}

/// <summary>
/// Lógica pura (sin WinUI) del cableado por arrastre del editor de rack: descarta el mismo puerto, comprueba el permiso,
/// valida con <see cref="ITopologyValidationService.ValidateConnectionAsync"/> y, si no hay errores bloqueantes, crea el
/// latiguillo con <see cref="IConnectionCommandService.CreateConnectionAsync"/> (que vuelve a pasar por
/// <c>PermissionGate</c>, registra la Actividad e invalida el grafo de trazabilidad).
/// </summary>
public sealed class PortDragWiringCoordinator
{
    /// <summary>
    /// Permisos exigidos en el ámbito del rack: <see cref="Permission.EditRacks"/> (edición del rack) y
    /// <see cref="Permission.EditCabling"/> (lo que exige el comando de alta en backend).
    /// </summary>
    public const Permission RequiredPermission = Permission.EditRacks | Permission.EditCabling;

    private readonly ITopologyValidationService? _validation;
    private readonly IConnectionCommandService? _connections;
    private readonly Func<Permission, ResourceScopeTarget?, CancellationToken, Task<bool>>? _canAsync;

    /// <summary>Crea el coordinador.</summary>
    /// <param name="validation">Validación topológica, o nula si no está disponible.</param>
    /// <param name="connections">Comandos de cableado, o nulo si no está disponible.</param>
    /// <param name="canAsync">Comprobación de permisos del usuario actual (nula = sin restricciones de UI).</param>
    public PortDragWiringCoordinator(
        ITopologyValidationService? validation,
        IConnectionCommandService? connections,
        Func<Permission, ResourceScopeTarget?, CancellationToken, Task<bool>>? canAsync = null)
    {
        _validation = validation;
        _connections = connections;
        _canAsync = canAsync;
    }

    /// <summary>Verdadero si hay servicios para validar y crear conexiones.</summary>
    public bool IsAvailable => _validation is not null && _connections is not null;

    /// <summary>
    /// Tipo de conexión para dos puertos del mismo rack: siempre <see cref="TopologyConnectionKind.PatchCable"/> (el cableado
    /// estructurado y la conexión de usuario terminan en rosetas / equipos finales, nunca puerto ↔ puerto).
    /// </summary>
    /// <returns>El tipo inferido.</returns>
    public static TopologyConnectionKind InferKind() => TopologyConnectionKind.PatchCable;

    /// <summary>
    /// Orienta el latiguillo como <see cref="IConnectionCommandService.ConnectSwitchToPatchPanelAsync"/>: equipo activo →
    /// panel. Si solo el origen es patch panel se invierten los extremos; en cualquier otro caso se respeta el arrastre.
    /// </summary>
    /// <param name="source">Puerto donde empezó el arrastre.</param>
    /// <param name="target">Puerto donde se soltó.</param>
    /// <param name="sourceKind">Tipo de equipo del origen, o nulo si se desconoce.</param>
    /// <param name="targetKind">Tipo de equipo del destino, o nulo si se desconoce.</param>
    /// <returns>Extremos (origen, destino) del comando.</returns>
    public static (PortId Source, PortId Target) Orient(PortId source, PortId target, DeviceKind? sourceKind, DeviceKind? targetKind)
        => sourceKind == DeviceKind.PatchPanel && targetKind is { } t && t != DeviceKind.PatchPanel
            ? (target, source)
            : (source, target);

    /// <summary>Intenta conectar <paramref name="sourcePortId"/> con <paramref name="targetPortId"/>.</summary>
    /// <param name="sourcePortId">Puerto origen del arrastre.</param>
    /// <param name="targetPortId">Puerto bajo el puntero al soltar.</param>
    /// <param name="scope">Ámbito de permisos (el rack), o nulo para comprobar solo los flags.</param>
    /// <param name="lookup">Datos visibles de cada puerto (nombre de equipo, número, tipo), o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado con un mensaje listo para mostrar.</returns>
    public async Task<PortDragWiringResult> TryConnectAsync(
        PortId sourcePortId,
        PortId targetPortId,
        ResourceScopeTarget? scope = null,
        Func<PortId, PortDragEndpointInfo?>? lookup = null,
        CancellationToken ct = default)
    {
        // 1) Mismo puerto: ni permisos, ni validación, ni comando.
        if (sourcePortId == targetPortId)
        {
            return new PortDragWiringResult(PortDragWiringOutcome.SamePort, "Suelta el cable sobre otro puerto para conectarlo.");
        }

        if (_validation is null || _connections is null)
        {
            return new PortDragWiringResult(PortDragWiringOutcome.Unavailable, "El cableado por arrastre no está disponible con esta fuente de datos.");
        }

        var sourceInfo = lookup?.Invoke(sourcePortId);
        var targetInfo = lookup?.Invoke(targetPortId);
        var pair = $"{sourceInfo?.Label ?? "Puerto origen"} ↔ {targetInfo?.Label ?? "puerto destino"}";

        // 2) Permiso en el ámbito del rack (el comando vuelve a comprobarlo con PermissionGate).
        if (_canAsync is not null && !await _canAsync(RequiredPermission, scope, ct).ConfigureAwait(false))
        {
            return new PortDragWiringResult(
                PortDragWiringOutcome.Denied,
                "Permiso denegado: tu rol no puede cablear puertos en este rack (requiere editar racks y cableado).");
        }

        // 3) Validación previa: con errores bloqueantes no se crea nada.
        var (from, to) = Orient(sourcePortId, targetPortId, sourceInfo?.DeviceKind, targetInfo?.DeviceKind);
        var kind = InferKind();
        var validation = await _validation.ValidateConnectionAsync(
            new ConnectionValidationRequest(kind, TopologyNodeRef.Port(from), TopologyNodeRef.Port(to)), ct).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            return new PortDragWiringResult(
                PortDragWiringOutcome.Invalid,
                $"No se puede conectar {pair}: {JoinMessages(validation.Errors)}",
                Warnings: validation.Warnings,
                Errors: validation.Errors);
        }

        // 4) Alta (PermissionGate + transacción + Actividad + invalidación del grafo dentro del servicio).
        var result = await _connections.CreateConnectionAsync(
            new CreateConnectionCommand(kind, TopologyNodeRef.Port(from), TopologyNodeRef.Port(to)), ct).ConfigureAwait(false);
        if (result.Failed)
        {
            var reason = result.Errors.Count > 0 ? JoinMessages(result.Errors) : result.ErrorMessage ?? "operación rechazada.";
            return new PortDragWiringResult(
                PortDragWiringOutcome.Failed,
                $"No se pudo crear la conexión {pair}: {reason}",
                Warnings: result.Warnings,
                Errors: result.Errors);
        }

        var warnings = result.HasWarnings ? result.Warnings : validation.Warnings;
        var message = $"Conexión creada: {pair}";
        if (warnings.Count > 0)
        {
            message += $" · Aviso: {JoinMessages(warnings)}";
        }

        return new PortDragWiringResult(PortDragWiringOutcome.Created, message, result.Value, warnings);
    }

    private static string JoinMessages(IReadOnlyList<TopologyIssue> issues)
        => issues.Count == 0 ? "validación rechazada." : string.Join(" ", issues.Select(i => i.Message));
}
