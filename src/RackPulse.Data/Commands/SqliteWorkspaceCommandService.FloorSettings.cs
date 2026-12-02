using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Security;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// ORC-252: ajustes de planta (ID, notas) y apariencia del plano (opacidad y contraste).
public sealed partial class SqliteWorkspaceCommandService
{
    /// <summary>Longitud máxima del ID de planta.</summary>
    public const int FloorCodeMaxLength = 32;

    /// <summary>Longitud máxima de las notas de planta.</summary>
    public const int FloorNotesMaxLength = 4000;

    /// <inheritdoc />
    public Task<CommandResult<FloorDto>> UpdateFloorSettingsAsync(FloorId floorId, FloorSettingsDraft draft, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<FloorDto>(Permission.EditRacks, "cambiar los ajustes de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;

            var name = CommandGuard.Clean(draft.Name);
            if (name is null) return CommandGuard.Required<FloorDto>("El nombre de la planta");
            if (name.Length > 128) return CommandGuard.Invalid<FloorDto>("El nombre de la planta no puede superar 128 caracteres.");
            var code = CommandGuard.Clean(draft.Code);
            if (code is { Length: > FloorCodeMaxLength })
                return CommandGuard.Invalid<FloorDto>($"El ID de la planta no puede superar {FloorCodeMaxLength} caracteres.");
            var notes = CommandGuard.Clean(draft.Notes);
            if (notes is { Length: > FloorNotesMaxLength })
                return CommandGuard.Invalid<FloorDto>($"Las notas no pueden superar {FloorNotesMaxLength} caracteres.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.Include(f => f.Site).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<FloorDto>.NotFound("La planta no existe.", floorId.Value);
                if (code is not null)
                {
                    var siblings = await db.Floors.Where(f => f.SiteId == floor.SiteId && f.Id != floor.Id && f.Code != null)
                        .Select(f => f.Code!).ToListAsync(token).ConfigureAwait(false);
                    if (siblings.Any(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase)))
                        return CommandGuard.Conflict<FloorDto>($"Ya existe una planta con el ID '{code}' en este local.");
                }
                if (floor.Level != draft.Level
                    && await db.Floors.AnyAsync(f => f.Id != floor.Id && f.SiteId == floor.SiteId && f.Level == draft.Level, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<FloorDto>($"El local ya tiene una planta en el nivel {draft.Level}.");

                var previousResponsible = floor.ResponsiblePerson;
                floor.Code = code;
                floor.Name = name;
                floor.Level = draft.Level;
                floor.Notes = notes;
                floor.ResponsiblePerson = ResponsiblePersonResolver.ApplyEdit(floor.ResponsiblePerson, draft.ResponsiblePerson);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    WithResponsibleNote($"Ajustes de planta editados: {name}", previousResponsible, floor.ResponsiblePerson),
                    floor.Site?.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<FloorDto>.Ok(ToDto(floor));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> SetFloorPlanAppearanceAsync(FloorId floorId, double? opacity, double? contrast, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "cambiar la apariencia del plano", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            if (opacity is { } o && !(o >= 0 && o <= 1))
                return CommandResult.Fail(CommandErrorCode.InvalidInput, "La opacidad del plano debe estar entre 0 y 1.", floorId.Value);
            if (contrast is { } c && !(c >= 0 && c <= 2))
                return CommandResult.Fail(CommandErrorCode.InvalidInput, "El contraste del plano debe estar entre 0 y 2.", floorId.Value);

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult.NotFound("La planta no existe.", floorId.Value);
                if (floor.PlanOpacity == opacity && floor.PlanContrast == contrast) return CommandResult.Ok();
                floor.PlanOpacity = opacity;
                floor.PlanContrast = contrast;
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            // Solo presentación: ni grafo ni historial.
            if (result.Succeeded) NotifyDataChanged();
            return result;
        });
}
