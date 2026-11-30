using RackPulse.Contracts;
using RackPulse.Contracts.CommandPalette;

namespace RackPulse.Core.CommandPalette;

// P3 · ORC-226 — Bloques reutilizables de la paleta Ctrl+K. Viven en Core (sin WinUI) para poder probarlos en
// RackPulse.Tests; la App solo aporta los delegados que navegan, abren diálogos o cambian el tema.

/// <summary>Acción de la paleta junto con su ejecución.</summary>
/// <param name="Action">Descripción visible (id, título, sección, permiso…).</param>
/// <param name="Execute">Ejecución (en el hilo de UI); devuelve verdadero si se completó.</param>
public sealed record CommandPaletteCommand(CommandPaletteActionDto Action, Func<CancellationToken, Task<bool>> Execute)
{
    /// <summary>Crea un comando cuya ejecución es síncrona.</summary>
    /// <param name="action">Acción.</param>
    /// <param name="execute">Ejecución.</param>
    /// <returns>Comando.</returns>
    public static CommandPaletteCommand Sync(CommandPaletteActionDto action, Func<bool> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new CommandPaletteCommand(action, _ => Task.FromResult(execute()));
    }
}

/// <summary>Error legible de una acción de la paleta (el servicio lo muestra sin propagar la excepción).</summary>
public sealed class CommandPaletteException : Exception
{
    /// <summary>Crea el error.</summary>
    /// <param name="message">Mensaje para el usuario.</param>
    public CommandPaletteException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Base de los proveedores: cada uno reconoce los ids que empiezan por su <see cref="IdPrefix"/> y construye sus
/// comandos bajo demanda (así las acciones dinámicas, como las organizaciones, siempre están al día).
/// </summary>
public abstract class CommandPaletteProviderBase : ICommandPaletteActionProvider
{
    /// <summary>Prefijo de los ids de este proveedor («nav.», «theme.»…).</summary>
    public abstract string IdPrefix { get; }

    /// <summary>Construye los comandos disponibles ahora.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Comandos.</returns>
    protected abstract Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<CommandPaletteActionDto>> GetActionsAsync(CancellationToken ct = default)
        => (await BuildAsync(ct).ConfigureAwait(true)).Select(c => c.Action).ToList();

    /// <inheritdoc />
    public bool CanExecute(string actionId)
        => !string.IsNullOrEmpty(actionId) && actionId.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(string actionId, CancellationToken ct = default)
    {
        if (!CanExecute(actionId))
        {
            return false;
        }

        var command = (await BuildAsync(ct).ConfigureAwait(true)).FirstOrDefault(c => c.Action.Id == actionId);
        if (command is null || !command.Action.IsEnabled)
        {
            return false;
        }

        return await command.Execute(ct).ConfigureAwait(true);
    }
}

/// <summary>Proveedor de una lista fija de comandos (altas rápidas, exportaciones…).</summary>
public class StaticCommandPaletteProvider : CommandPaletteProviderBase
{
    private readonly IReadOnlyList<CommandPaletteCommand> _commands;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="idPrefix">Prefijo común de los ids.</param>
    /// <param name="commands">Comandos (todos sus ids deben empezar por el prefijo).</param>
    public StaticCommandPaletteProvider(string idPrefix, IEnumerable<CommandPaletteCommand> commands)
    {
        ArgumentException.ThrowIfNullOrEmpty(idPrefix);
        ArgumentNullException.ThrowIfNull(commands);
        IdPrefix = idPrefix;
        _commands = commands.ToList();
        var foreign = _commands.FirstOrDefault(c => !c.Action.Id.StartsWith(idPrefix, StringComparison.Ordinal));
        if (foreign is not null)
        {
            throw new ArgumentException($"La acción '{foreign.Action.Id}' no empieza por '{idPrefix}'.", nameof(commands));
        }
    }

    /// <inheritdoc />
    public override string IdPrefix { get; }

    /// <inheritdoc />
    protected override Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct) => Task.FromResult(_commands);
}

/// <summary>Destino de navegación de la paleta.</summary>
/// <param name="PageKey">Clave de página (<c>PageKeys</c> de la App).</param>
/// <param name="Title">Nombre del módulo («Racks»).</param>
/// <param name="IconKey">Icono, o nulo.</param>
/// <param name="Keywords">Palabras clave extra.</param>
/// <param name="RequiredPermission">Permiso necesario para verla (por defecto <see cref="Permission.View"/>).</param>
public sealed record CommandPaletteNavigationTarget(
    string PageKey,
    string Title,
    string? IconKey = null,
    IReadOnlyList<string>? Keywords = null,
    Permission? RequiredPermission = Permission.View);
