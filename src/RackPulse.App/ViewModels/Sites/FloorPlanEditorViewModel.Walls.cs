using System.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.ViewModels.Sites;

// Editor de planos v2 · Paredes rectas y curvas: comandos y borrador de la siguiente pared.
public sealed partial class FloorPlanEditorViewModel
{
    /// <summary>
    /// Estilo (grosor, altura, tipo y barrido) con el que se crea la siguiente pared. Los extremos son un marcador: solo
    /// cuentan los demás campos. Lo edita el panel de propiedades mientras hay una herramienta de pared activa.
    /// </summary>
    public FloorPlanWallDraft NextWallDraft { get; set; } = new(new PlanPoint(0, 0), new PlanPoint(100, 0));

    /// <summary>Crea una pared en la planta abierta.</summary>
    /// <param name="draft">Datos.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Pared creada, o nulo si falló (<see cref="ErrorText"/>).</returns>
    public async Task<FloorPlanWallDto?> CreateWallAsync(FloorPlanWallDraft draft, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands || _plan is not { } plan)
        {
            ErrorText = "No se pudo crear la pared.";
            return null;
        }

        var result = await RunWallAsync(() => commands.CreateWallAsync(plan.FloorId, draft, ct), "No se pudo crear la pared.").ConfigureAwait(true);
        return result.Succeeded ? result.Value : null;
    }

    /// <summary>Guarda los cambios de una pared.</summary>
    /// <param name="id">Pared.</param>
    /// <param name="draft">Nuevos datos.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Verdadero si se guardó.</returns>
    public async Task<bool> UpdateWallAsync(FloorPlanWallId id, FloorPlanWallDraft draft, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = "No se pudo guardar la pared.";
            return false;
        }

        return (await RunWallAsync(() => commands.UpdateWallAsync(id, draft, ct), "No se pudo guardar la pared.").ConfigureAwait(true)).Succeeded;
    }

    /// <summary>Divide una pared en dos.</summary>
    /// <param name="id">Pared.</param>
    /// <param name="t">Fracción de corte (0,1).</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Verdadero si se dividió.</returns>
    public async Task<bool> SplitWallAsync(FloorPlanWallId id, double t = 0.5, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = "No se pudo dividir la pared.";
            return false;
        }

        return (await RunWallAsync(() => commands.SplitWallAsync(id, t, ct), "No se pudo dividir la pared.").ConfigureAwait(true)).Succeeded;
    }

    /// <summary>Elimina paredes.</summary>
    /// <param name="ids">Paredes.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Verdadero si se eliminaron.</returns>
    public async Task<bool> DeleteWallsAsync(IReadOnlyList<FloorPlanWallId> ids, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = "No se pudo eliminar la pared.";
            return false;
        }

        try
        {
            var result = await commands.DeleteWallsAsync(ids, ct).ConfigureAwait(true);
            if (result.Failed)
            {
                ErrorText = result.ErrorMessage ?? "No se pudo eliminar la pared.";
            }

            return result.Succeeded;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.DeleteWallsAsync: {ex}");
            ErrorText = "No se pudo eliminar la pared.";
            return false;
        }
    }

    private async Task<CommandResult<T>> RunWallAsync<T>(Func<Task<CommandResult<T>>> call, string failure)
    {
        try
        {
            var result = await call().ConfigureAwait(true);
            if (result.Failed)
            {
                ErrorText = result.ErrorMessage ?? failure;
            }

            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"FloorPlanEditorViewModel.RunWallAsync: {ex}");
            ErrorText = failure;
            return CommandResult<T>.Fail(CommandErrorCode.InvalidInput, failure);
        }
    }
}
