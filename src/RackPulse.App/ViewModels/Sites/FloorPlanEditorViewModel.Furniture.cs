using System.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.ViewModels.Sites;

// ORC-268 · Mobiliario y elementos arquitectónicos del plano: comandos y portapapeles.
public sealed partial class FloorPlanEditorViewModel
{
    /// <summary>Desplazamiento (px) de las copias al duplicar / pegar en la misma planta.</summary>
    public const double FurniturePasteOffsetPx = 20;

    /// <summary>Mobiliario copiado con Ctrl+C (vacío = nada copiado).</summary>
    public IReadOnlyList<FurnitureDraft> FurnitureClipboard { get; private set; } = Array.Empty<FurnitureDraft>();

    /// <summary>Copia mobiliario al portapapeles interno (reemplaza el contenido anterior).</summary>
    /// <param name="items">Elementos.</param>
    public void CopyFurniture(IEnumerable<FurnitureDto> items) =>
        FurnitureClipboard = items.Select(FurnitureDraft.From).ToArray();

    /// <summary>Sustituye el contenido del portapapeles de mobiliario.</summary>
    /// <param name="drafts">Borradores.</param>
    public void SetFurnitureClipboard(IReadOnlyList<FurnitureDraft> drafts) => FurnitureClipboard = drafts;

    /// <summary>Borrador de un elemento nuevo del tipo indicado, centrado en un punto y con el tamaño por defecto de la escala.</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="center">Centro en px de plano.</param>
    /// <returns>Borrador.</returns>
    public FurnitureDraft NewFurnitureDraft(FurnitureKind kind, PlanPoint center)
    {
        var (w, d) = FurnitureCatalog.DefaultSizePx(kind, _plan?.PxPerMeter ?? 0);
        return new FurnitureDraft(kind, string.Empty, center, w, d);
    }

    /// <summary>Coloca un elemento del catálogo en un punto (permiso y Actividad los aplica el comando).</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="center">Centro.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Elemento creado, o nulo si falló (<see cref="ErrorText"/>).</returns>
    public async Task<FurnitureDto?> PlaceFurnitureAsync(FurnitureKind kind, PlanPoint center, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands || _plan is not { } plan)
        {
            ErrorText = "No se pudo colocar el mueble.";
            return null;
        }

        var result = await RunFurnitureAsync(() => commands.CreateFurnitureAsync(plan.FloorId, NewFurnitureDraft(kind, center), ct), "No se pudo colocar el mueble.").ConfigureAwait(true);
        return result.Succeeded ? result.Value : null;
    }

    /// <summary>Crea varios elementos (duplicar / pegar) en una sola transacción.</summary>
    /// <param name="drafts">Datos.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Elementos creados, o nulo si falló.</returns>
    public async Task<IReadOnlyList<FurnitureDto>?> CreateFurnitureBatchAsync(IReadOnlyList<FurnitureDraft> drafts, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands || _plan is not { } plan)
        {
            ErrorText = "No se pudo colocar el mueble.";
            return null;
        }

        var result = await RunFurnitureAsync(() => commands.CreateFurnitureBatchAsync(plan.FloorId, drafts, ct), "No se pudo colocar el mueble.").ConfigureAwait(true);
        return result.Succeeded ? result.Value : null;
    }

    /// <summary>Guarda los cambios de un elemento.</summary>
    /// <param name="id">Elemento.</param>
    /// <param name="draft">Nuevos datos.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Verdadero si se guardó.</returns>
    public async Task<bool> UpdateFurnitureAsync(FurnitureId id, FurnitureDraft draft, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = "No se pudo guardar el mueble.";
            return false;
        }

        return (await RunFurnitureAsync(() => commands.UpdateFurnitureAsync(id, draft, ct), "No se pudo guardar el mueble.").ConfigureAwait(true)).Succeeded;
    }

    /// <summary>Elimina elementos.</summary>
    /// <param name="ids">Elementos.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Verdadero si se eliminaron.</returns>
    public async Task<bool> DeleteFurnitureAsync(IReadOnlyList<FurnitureId> ids, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = "No se pudo eliminar el mueble.";
            return false;
        }

        return (await RunFurnitureAsync(async () => ToFurnitureResult(await commands.DeleteFurnitureAsync(ids, ct).ConfigureAwait(true)), "No se pudo eliminar el mueble.").ConfigureAwait(true)).Succeeded;
    }

    /// <summary>Trae al frente o envía atrás un elemento.</summary>
    /// <param name="id">Elemento.</param>
    /// <param name="move">Movimiento.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Verdadero si se aplicó.</returns>
    public async Task<bool> ReorderFurnitureAsync(FurnitureId id, FurnitureZMove move, CancellationToken ct = default)
    {
        if (_siteCommands is not { } commands)
        {
            ErrorText = "No se pudo reordenar el mueble.";
            return false;
        }

        return (await RunFurnitureAsync(() => commands.ReorderFurnitureAsync(id, move, ct), "No se pudo reordenar el mueble.").ConfigureAwait(true)).Succeeded;
    }

    private static CommandResult<FurnitureDto> ToFurnitureResult(CommandResult plain) =>
        plain.Succeeded ? CommandResult<FurnitureDto>.Ok(null!) : CommandResult<FurnitureDto>.FromFailure(plain);

    private async Task<CommandResult<T>> RunFurnitureAsync<T>(Func<Task<CommandResult<T>>> call, string failure)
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
            Debug.WriteLine($"FloorPlanEditorViewModel.RunFurnitureAsync: {ex}");
            ErrorText = failure;
            return CommandResult<T>.Fail(CommandErrorCode.InvalidInput, failure);
        }
    }
}
