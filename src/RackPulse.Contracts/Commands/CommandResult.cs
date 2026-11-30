using RackPulse.Contracts.Validation;

namespace RackPulse.Contracts.Commands;

/// <summary>
/// Códigos estables de error de los comandos que no proceden del motor topológico. Los errores topológicos usan
/// <see cref="TopologyRuleCode"/>; ambos aparecen igual en <see cref="CommandResult.Errors"/>.
/// </summary>
public static class CommandErrorCode
{
    /// <summary>La entidad indicada no existe (mismo código que <see cref="TopologyRuleCode.NodeNotFound"/>).</summary>
    public const string NotFound = TopologyRuleCode.NodeNotFound;

    /// <summary>Choca con otro registro (nombre, código, correo o VLAN duplicados…).</summary>
    public const string Conflict = nameof(Conflict);

    /// <summary>Datos de entrada no válidos (campo vacío, rango fuera de límites, geometría no ortogonal…).</summary>
    public const string InvalidInput = nameof(InvalidInput);

    /// <summary>La entidad tiene dependencias y no se puede borrar sin forzar la cascada.</summary>
    public const string InUse = nameof(InUse);

    /// <summary>Error inesperado de persistencia.</summary>
    public const string Unexpected = nameof(Unexpected);

    /// <summary>
    /// Operación declarada en el contrato pero aún sin implementar (stubs base de la Ola P3-0; cada worker de P3-A/B/C
    /// los sustituye por la implementación real).
    /// </summary>
    public const string NotImplemented = nameof(NotImplemented);
}

/// <summary>
/// Resultado estructurado de un comando de escritura.
/// <list type="bullet">
/// <item><see cref="Succeeded"/> falso: no se ha persistido nada; <see cref="Errors"/> trae los motivos bloqueantes
/// (diálogo de error) y <see cref="ErrorMessage"/> el texto ya unido.</item>
/// <item><see cref="Succeeded"/> verdadero: el cambio está en SQLite; si <see cref="HasWarnings"/>, la UI debe mostrar
/// <see cref="Warnings"/> (PoE, IP/MAC duplicada…) como aviso no bloqueante (InfoBar).</item>
/// </list>
/// </summary>
public class CommandResult
{
    /// <summary>Crea un resultado.</summary>
    /// <param name="succeeded">Indica si se persistió el cambio.</param>
    /// <param name="validation">Validación (errores y avisos).</param>
    /// <param name="errorMessage">Mensaje de error legible, o nulo si tuvo éxito.</param>
    protected CommandResult(bool succeeded, TopologyValidationResult? validation, string? errorMessage)
    {
        Succeeded = succeeded;
        Validation = validation ?? TopologyValidationResult.Valid;
        ErrorMessage = errorMessage;
    }

    /// <summary>Indica si el cambio se ha persistido.</summary>
    public bool Succeeded { get; }

    /// <summary>Indica si el comando fue rechazado (nada persistido).</summary>
    public bool Failed => !Succeeded;

    /// <summary>Validación completa: <see cref="TopologyValidationResult.Errors"/> bloqueantes y <see cref="TopologyValidationResult.Warnings"/> no bloqueantes.</summary>
    public TopologyValidationResult Validation { get; }

    /// <summary>Mensaje de error legible (errores unidos por saltos de línea), o nulo si tuvo éxito.</summary>
    public string? ErrorMessage { get; }

    /// <summary>Errores bloqueantes.</summary>
    public IReadOnlyList<TopologyIssue> Errors => Validation.Errors;

    /// <summary>Avisos no bloqueantes (se conservan también en los éxitos).</summary>
    public IReadOnlyList<TopologyIssue> Warnings => Validation.Warnings;

    /// <summary>Indica si hay avisos que mostrar.</summary>
    public bool HasWarnings => Validation.HasWarnings;

    /// <summary>Código del primer error, o nulo.</summary>
    public string? ErrorCode => Errors.Count > 0 ? Errors[0].Code : null;

    /// <summary>Avisos unidos por saltos de línea, o nulo si no hay.</summary>
    public string? WarningMessage => HasWarnings ? string.Join(Environment.NewLine, Warnings.Select(w => w.Message)) : null;

    /// <summary>Éxito sin valor.</summary>
    /// <param name="validation">Validación con los avisos a conservar, o nulo.</param>
    /// <returns>El resultado.</returns>
    public static CommandResult Ok(TopologyValidationResult? validation = null) => new(true, validation, null);

    /// <summary>Éxito con valor.</summary>
    /// <typeparam name="T">Tipo del valor.</typeparam>
    /// <param name="value">Valor resultante.</param>
    /// <param name="validation">Validación con los avisos a conservar, o nulo.</param>
    /// <returns>El resultado.</returns>
    public static CommandResult<T> Ok<T>(T value, TopologyValidationResult? validation = null) => CommandResult<T>.Ok(value, validation);

    /// <summary>Fallo por validación topológica (no se persiste nada).</summary>
    /// <param name="validation">Validación con al menos un error.</param>
    /// <returns>El resultado.</returns>
    public static CommandResult Fail(TopologyValidationResult validation)
    {
        var v = EnsureErrors(validation);
        return new CommandResult(false, v, JoinErrors(v));
    }

    /// <summary>Fallo con un error propio.</summary>
    /// <param name="code">Código (<see cref="CommandErrorCode"/> o <see cref="TopologyRuleCode"/>).</param>
    /// <param name="message">Mensaje legible.</param>
    /// <param name="entityId">Entidad afectada, o nulo.</param>
    /// <returns>El resultado.</returns>
    public static CommandResult Fail(string code, string message, Guid? entityId = null)
        => Fail(new TopologyValidationResult(new[] { TopologyIssue.Error(code, message, entityId) }));

    /// <summary>Fallo porque la entidad no existe.</summary>
    /// <param name="message">Mensaje legible.</param>
    /// <param name="entityId">Entidad buscada.</param>
    /// <returns>El resultado.</returns>
    public static CommandResult NotFound(string message, Guid? entityId = null) => Fail(CommandErrorCode.NotFound, message, entityId);

    /// <summary>Garantiza que un resultado de fallo tenga al menos un error.</summary>
    /// <param name="validation">Validación.</param>
    /// <returns>La validación con errores.</returns>
    protected static TopologyValidationResult EnsureErrors(TopologyValidationResult? validation)
    {
        if (validation is { IsValid: false }) return validation;
        var unexpected = TopologyIssue.Error(CommandErrorCode.Unexpected, "No se pudo completar la operación.");
        return validation is null ? new TopologyValidationResult(new[] { unexpected }) : validation.Merge(new TopologyValidationResult(new[] { unexpected }));
    }

    /// <summary>Une los mensajes de error.</summary>
    /// <param name="validation">Validación.</param>
    /// <returns>Texto.</returns>
    protected static string JoinErrors(TopologyValidationResult validation)
        => string.Join(Environment.NewLine, validation.Errors.Select(e => e.Message));

    /// <inheritdoc />
    public override string ToString() => Succeeded
        ? HasWarnings ? $"OK ({Warnings.Count} aviso/s)" : "OK"
        : $"Fail: {ErrorMessage}";
}

/// <summary>Resultado estructurado de un comando que devuelve un valor (DTO actualizado o creado).</summary>
/// <typeparam name="T">Tipo del valor.</typeparam>
public sealed class CommandResult<T> : CommandResult
{
    private CommandResult(bool succeeded, T? value, TopologyValidationResult? validation, string? errorMessage)
        : base(succeeded, validation, errorMessage)
        => Value = value;

    /// <summary>Valor resultante (solo si <see cref="CommandResult.Succeeded"/>).</summary>
    public T? Value { get; }

    /// <summary>Éxito con valor.</summary>
    /// <param name="value">Valor.</param>
    /// <param name="validation">Validación con avisos, o nulo.</param>
    /// <returns>El resultado.</returns>
    public static CommandResult<T> Ok(T value, TopologyValidationResult? validation = null) => new(true, value, validation, null);

    /// <summary>Fallo por validación topológica.</summary>
    /// <param name="validation">Validación con al menos un error.</param>
    /// <returns>El resultado.</returns>
    public static new CommandResult<T> Fail(TopologyValidationResult validation)
    {
        var v = EnsureErrors(validation);
        return new CommandResult<T>(false, default, v, JoinErrors(v));
    }

    /// <summary>Fallo con un error propio.</summary>
    /// <param name="code">Código.</param>
    /// <param name="message">Mensaje.</param>
    /// <param name="entityId">Entidad afectada, o nulo.</param>
    /// <returns>El resultado.</returns>
    public static new CommandResult<T> Fail(string code, string message, Guid? entityId = null)
        => Fail(new TopologyValidationResult(new[] { TopologyIssue.Error(code, message, entityId) }));

    /// <summary>Fallo porque la entidad no existe.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="entityId">Entidad buscada.</param>
    /// <returns>El resultado.</returns>
    public static new CommandResult<T> NotFound(string message, Guid? entityId = null) => Fail(CommandErrorCode.NotFound, message, entityId);

    /// <summary>Propaga un fallo sin valor como fallo tipado.</summary>
    /// <param name="failure">Resultado fallido.</param>
    /// <returns>El resultado tipado.</returns>
    public static CommandResult<T> FromFailure(CommandResult failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (failure.Succeeded) throw new ArgumentException("El resultado no es un fallo.", nameof(failure));
        return Fail(failure.Validation);
    }

    /// <summary>Obtiene el valor si el comando tuvo éxito.</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Verdadero si hay valor.</returns>
    public bool TryGetValue(out T value)
    {
        value = Value!;
        return Succeeded;
    }
}
