using System.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Security;

namespace RackPulse.Core.CommandPalette;

/// <summary>Resultado de una ejecución fallida (para que la UI lo muestre).</summary>
/// <param name="ActionId">Acción.</param>
/// <param name="Title">Título de la acción (o el id si no se conoce).</param>
/// <param name="Message">Motivo legible.</param>
public sealed record CommandPaletteFailure(string ActionId, string Title, string Message);

/// <summary>
/// P3 · ORC-226 — Agregador de proveedores de la paleta Ctrl+K: reúne las acciones, oculta las que el usuario actual no
/// puede ejecutar (<see cref="IPermissionService"/>), filtra/ordena con <see cref="CommandPaletteQuery"/> y ejecuta
/// la elegida sin propagar excepciones (los errores se informan con <see cref="ActionFailed"/>/<see cref="LastFailure"/>).
/// </summary>
public sealed class CommandPaletteService : ICommandPaletteService
{
    private readonly IReadOnlyList<ICommandPaletteActionProvider> _providers;
    private readonly IPermissionService? _permissions;

    /// <summary>Crea el servicio.</summary>
    /// <param name="providers">Proveedores registrados.</param>
    /// <param name="permissions">Permisos del usuario actual, o nulo (sin control: datos simulados).</param>
    public CommandPaletteService(IEnumerable<ICommandPaletteActionProvider> providers, IPermissionService? permissions = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToList();
        _permissions = permissions;
    }

    /// <summary>Se lanza tras ejecutar con éxito una acción (id).</summary>
    public event EventHandler<string>? ActionExecuted;

    /// <summary>Se lanza cuando una acción no pudo ejecutarse.</summary>
    public event EventHandler<CommandPaletteFailure>? ActionFailed;

    /// <summary>Último fallo, o nulo si la última ejecución fue bien.</summary>
    public CommandPaletteFailure? LastFailure { get; private set; }

    /// <inheritdoc />
    /// <remarks>
    /// Con prefijo «&gt;» devuelve todas las acciones que casen (término vacío = todas). Sin prefijo, solo las que casan
    /// con un término no vacío (para mostrarlas como sección «Acciones» junto a la búsqueda de entidades).
    /// </remarks>
    public async Task<IReadOnlyList<CommandPaletteActionDto>> QueryAsync(string? input, int max = 20, CancellationToken ct = default)
    {
        var parsed = CommandPaletteQuery.Parse(input);
        if (!parsed.ActionsOnly && parsed.Term.Length == 0)
        {
            return Array.Empty<CommandPaletteActionDto>();
        }

        var actions = await GetVisibleActionsAsync(ct).ConfigureAwait(true);
        return CommandPaletteQuery.Filter(actions, parsed.Term, parsed.ActionsOnly && parsed.Term.Length == 0 ? int.MaxValue : max);
    }

    /// <summary>Todas las acciones habilitadas que el usuario actual puede ejecutar.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Acciones.</returns>
    public async Task<IReadOnlyList<CommandPaletteActionDto>> GetVisibleActionsAsync(CancellationToken ct = default)
    {
        var all = new List<CommandPaletteActionDto>();
        foreach (var provider in _providers)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                all.AddRange(await provider.GetActionsAsync(ct).ConfigureAwait(true));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Un proveedor roto no tumba la paleta: se omiten sus acciones.
                Debug.WriteLine($"CommandPaletteService: proveedor {provider.GetType().Name} falló: {ex.Message}");
            }
        }

        var allowed = new Dictionary<Permission, bool>();
        var visible = new List<CommandPaletteActionDto>(all.Count);
        foreach (var action in all.Where(a => a.IsEnabled).DistinctBy(a => a.Id))
        {
            if (await IsAllowedAsync(action, allowed, ct).ConfigureAwait(true))
            {
                visible.Add(action);
            }
        }

        return visible;
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(string actionId, CancellationToken ct = default)
    {
        LastFailure = null;
        if (string.IsNullOrWhiteSpace(actionId))
        {
            return Fail(actionId ?? string.Empty, actionId ?? string.Empty, CommandPaletteStrings.ActionUnavailable);
        }

        var title = actionId;
        try
        {
            var provider = _providers.FirstOrDefault(p => p.CanExecute(actionId));
            if (provider is null)
            {
                return Fail(actionId, title, CommandPaletteStrings.ActionUnavailable);
            }

            var action = (await provider.GetActionsAsync(ct).ConfigureAwait(true)).FirstOrDefault(a => a.Id == actionId);
            if (action is null || !action.IsEnabled)
            {
                return Fail(actionId, title, CommandPaletteStrings.ActionUnavailable);
            }

            title = action.Title;
            if (!await IsAllowedAsync(action, new Dictionary<Permission, bool>(), ct).ConfigureAwait(true))
            {
                return Fail(actionId, title, CommandPaletteStrings.PermissionDenied);
            }

            if (!await provider.ExecuteAsync(actionId, ct).ConfigureAwait(true))
            {
                return Fail(actionId, title, CommandPaletteStrings.ActionUnavailable);
            }

            ActionExecuted?.Invoke(this, actionId);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CommandPaletteService: '{actionId}' falló: {ex}");
            return Fail(actionId, title, ex.Message);
        }
    }

    private async Task<bool> IsAllowedAsync(CommandPaletteActionDto action, Dictionary<Permission, bool> cache, CancellationToken ct)
    {
        if (_permissions is null || action.RequiredPermission is not { } required || required == Permission.None)
        {
            return true;
        }

        if (cache.TryGetValue(required, out var cached))
        {
            return cached;
        }

        bool can;
        try
        {
            can = await _permissions.CanAsync(required, null, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CommandPaletteService: no se pudo evaluar el permiso {required}: {ex.Message}");
            can = false;
        }

        cache[required] = can;
        return can;
    }

    private bool Fail(string actionId, string title, string message)
    {
        LastFailure = new CommandPaletteFailure(actionId, title, message);
        try
        {
            ActionFailed?.Invoke(this, LastFailure);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"CommandPaletteService: manejador de ActionFailed lanzó: {ex.Message}");
        }

        return false;
    }
}
