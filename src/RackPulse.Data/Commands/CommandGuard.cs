using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Validation;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>
/// Envoltorio común de los comandos: convierte excepciones de negocio y de persistencia en <see cref="CommandResult"/>
/// (los comandos no lanzan salvo por cancelación) y ofrece utilidades de Actividad compartidas.
/// </summary>
internal static class CommandGuard
{
    /// <summary>Ejecuta un comando con valor capturando los errores.</summary>
    public static async Task<CommandResult<T>> RunAsync<T>(Func<Task<CommandResult<T>>> body)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CommandResult<T>.Fail(Map(ex));
        }
    }

    /// <summary>Ejecuta un comando sin valor capturando los errores.</summary>
    public static async Task<CommandResult> RunAsync(Func<Task<CommandResult>> body)
    {
        try
        {
            return await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CommandResult.Fail(Map(ex));
        }
    }

    /// <summary>Delegación en un servicio existente que lanza: éxito sin avisos o fallo mapeado.</summary>
    public static Task<CommandResult<T>> DelegateAsync<T>(Func<Task<T>> call)
        => RunAsync(async () => CommandResult<T>.Ok(await call().ConfigureAwait(false)));

    /// <summary>Delegación sin valor en un servicio existente que lanza.</summary>
    public static Task<CommandResult> DelegateAsync(Func<Task> call)
        => RunAsync(async () =>
        {
            await call().ConfigureAwait(false);
            return CommandResult.Ok();
        });

    /// <summary>Traduce una excepción a una validación con un error de código estable.</summary>
    public static TopologyValidationResult Map(Exception ex)
    {
        var issue = ex switch
        {
            PermissionDeniedException pd => TopologyIssue.Error(pd.Code, pd.Message),
            KeyNotFoundException => TopologyIssue.Error(CommandErrorCode.NotFound, ex.Message),
            ArgumentException ae => TopologyIssue.Error(CommandErrorCode.InvalidInput, StripParam(ae)),
            InvalidOperationException => TopologyIssue.Error(CommandErrorCode.Conflict, ex.Message),
            DbUpdateException => TopologyIssue.Error(CommandErrorCode.Conflict,
                "El cambio choca con datos existentes (valor duplicado o referencia no válida). " + (ex.InnerException?.Message ?? ex.Message)),
            _ => TopologyIssue.Error(CommandErrorCode.Unexpected, $"Error inesperado: {ex.Message}"),
        };
        return new TopologyValidationResult(new[] { issue });
    }

    /// <summary>Error de campo obligatorio vacío.</summary>
    public static CommandResult<T> Required<T>(string field)
        => CommandResult<T>.Fail(TopologyRuleCode.RequiredFieldMissing, $"{field} es obligatorio.");

    /// <summary>Error de dato no válido.</summary>
    public static CommandResult<T> Invalid<T>(string message, Guid? id = null)
        => CommandResult<T>.Fail(CommandErrorCode.InvalidInput, message, id);

    /// <summary>Error de duplicado.</summary>
    public static CommandResult<T> Conflict<T>(string message, Guid? id = null)
        => CommandResult<T>.Fail(CommandErrorCode.Conflict, message, id);

    /// <summary>
    /// Añade la entrada de Actividad del cambio (mismo <c>SaveChanges</c>). Si la validación trae avisos, la entrada sale
    /// como <see cref="ActivitySeverity.Warning"/> y cita el primero.
    /// </summary>
    public static Task AddActivityAsync(
        RackPulseDbContext db,
        ActivitySeverity severity,
        ActivityCategory category,
        string message,
        string? target,
        TopologyValidationResult? validation,
        CancellationToken ct)
    {
        if (validation is { HasWarnings: true })
        {
            severity = severity == ActivitySeverity.Error ? severity : ActivitySeverity.Warning;
            var extra = validation.Warnings.Count > 1 ? $" (+{validation.Warnings.Count - 1})" : string.Empty;
            message = $"{message} · Aviso: {validation.Warnings[0].Message}{extra}";
        }
        return ActivityRecorder.Add(db, severity, category, message, target, ct: ct);
    }

    /// <summary>Recorta y normaliza un texto opcional (vacío → nulo).</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string StripParam(ArgumentException ae)
        => ae.ParamName is { } p ? ae.Message.Replace($" (Parameter '{p}')", string.Empty, StringComparison.Ordinal) : ae.Message;
}
