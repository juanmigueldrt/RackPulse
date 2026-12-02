using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Services;

/// <summary>Resultado del diálogo de calibración.</summary>
public enum ScaleCalibrationOutcome
{
    /// <summary>Escala aplicada y guardada.</summary>
    Applied,

    /// <summary>El usuario quiere volver a medir.</summary>
    Retry,

    /// <summary>Cancelado o rechazado por el comando.</summary>
    Canceled,
}

/// <summary>
/// Acciones del plano de fondo y la escala (P1 · ORC-208) compartidas por el visor (retirado en ORC-252) y
/// <c>FloorPlanEditorPage</c>: subir (imagen / PDF), quitar y calibrar. Publican el resultado en la InfoBar de la
/// página; la recarga del plano la hace la página con lo devuelto.
/// </summary>
public static class FloorPlanBackgroundPresenter
{
    /// <summary>Elige, prepara y guarda el plano de fondo. Devuelve la planta actualizada, o nulo.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="plan">Plano activo.</param>
    /// <returns>Planta actualizada, o nulo si se canceló o falló.</returns>
    public static async Task<FloorDto?> UploadAsync(FrameworkElement owner, InfoBar infoBar, FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!TryGetCommands(infoBar, out var commands))
        {
            return null;
        }

        FloorPlanImageDraft? draft;
        try
        {
            // Sin racks, rosetas ni cables el plano adopta el tamaño de la imagen (1 px imagen = 1 px plano).
            var fit = plan.Racks.Count == 0 && plan.Outlets.Count == 0 && plan.CableRuns.Count == 0;
            draft = await FloorPlanAssetImporter.PickAndPrepareAsync(owner, plan.FloorId, fit).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Error, "No se pudo importar el plano", ex.Message);
            return null;
        }

        if (draft is null)
        {
            return null;
        }

        var result = await commands.UpdateFloorPlanAsync(plan.FloorId, draft).ConfigureAwait(true);
        infoBar.ActionButton = null;
        if (result.Failed || result.Value is null)
        {
            CommandFeedback.ShowResult(infoBar, result, "Plano de fondo");
            return null;
        }

        var size = draft.WidthPx is { } w && draft.HeightPx is { } h
            ? string.Create(CultureInfo.CurrentCulture, $"{w:0} × {h:0} px")
            : string.Empty;
        var kind = draft.MediaType == "application/pdf" ? "PDF rasterizado" : "imagen";
        CommandFeedback.Show(
            infoBar,
            InfoBarSeverity.Success,
            $"Plano «{draft.SourceFileName}» cargado",
            $"{kind} · {size}. Usa «Calibrar escala» para fijar los px/m con una distancia conocida.");
        return result.Value;
    }

    /// <summary>Quita el plano de fondo tras confirmar. Devuelve la planta actualizada, o nulo.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="plan">Plano activo.</param>
    /// <returns>Planta actualizada, o nulo.</returns>
    public static async Task<FloorDto?> RemoveAsync(FrameworkElement owner, InfoBar infoBar, FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.PlanImage is null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Informational, "Sin plano de fondo", "Esta planta no tiene plano subido.");
            return null;
        }

        if (!TryGetCommands(infoBar, out var commands) || owner.XamlRoot is null)
        {
            return null;
        }

        bool confirmed;
        try
        {
            confirmed = await CommandFeedback.ConfirmAsync(
                owner.XamlRoot,
                owner.ActualTheme,
                "Quitar plano de fondo",
                $"Se quitará el plano «{plan.PlanImage.SourceFileName ?? Path.GetFileName(plan.PlanImage.ImagePath)}» de {plan.FloorName}. Salas, racks, rosetas, cables y escala no cambian.",
                "Quitar plano").ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }

        if (!confirmed)
        {
            return null;
        }

        var result = await commands.UpdateFloorPlanAsync(plan.FloorId, null).ConfigureAwait(true);
        infoBar.ActionButton = null;
        CommandFeedback.ShowResult(infoBar, result, "Plano de fondo quitado");
        return result.Succeeded ? result.Value : null;
    }

    /// <summary>Abre el diálogo de calibración para <paramref name="measurement"/> y guarda la nueva escala.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página.</param>
    /// <param name="plan">Plano activo.</param>
    /// <param name="measurement">Distancia medida.</param>
    /// <returns>Resultado y planta actualizada (si se aplicó).</returns>
    public static async Task<(ScaleCalibrationOutcome Outcome, FloorDto? Floor)> CalibrateAsync(
        FrameworkElement owner, InfoBar infoBar, FloorPlanDto plan, ScaleMeasurement measurement)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(measurement);
        if (!TryGetCommands(infoBar, out var commands))
        {
            return (ScaleCalibrationOutcome.Canceled, null);
        }

        var dialog = new ScaleCalibrationDialog(measurement.DistancePx, plan.PxPerMeter, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        var choice = await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (choice == ContentDialogResult.Secondary)
        {
            return (ScaleCalibrationOutcome.Retry, null);
        }

        if (choice != ContentDialogResult.Primary || dialog.NewPxPerMeter is not { } scale)
        {
            return (ScaleCalibrationOutcome.Canceled, null);
        }

        var result = await commands.UpdateFloorScaleAsync(plan.FloorId, scale).ConfigureAwait(true);
        infoBar.ActionButton = null;
        if (result.Failed || result.Value is null)
        {
            CommandFeedback.ShowResult(infoBar, result, "Escala");
            return (ScaleCalibrationOutcome.Canceled, null);
        }

        var before = plan.PxPerMeter;
        CommandFeedback.Show(
            infoBar,
            InfoBarSeverity.Success,
            string.Create(CultureInfo.CurrentCulture, $"Escala calibrada: {result.Value.PxPerMeter:0.00} px/m"),
            before > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Antes {before:0.00} px/m. Las longitudes de cable se recalculan con la nueva escala.")
                : "Las longitudes de cable se recalculan con la nueva escala.");
        return (ScaleCalibrationOutcome.Applied, result.Value);
    }

    /// <summary>Texto corto del plano de fondo para los paneles (nombre · tamaño, o aviso si falta el archivo).</summary>
    /// <param name="image">Plano de fondo, o nulo.</param>
    /// <returns>Texto.</returns>
    public static string Describe(FloorPlanImageDto? image)
    {
        if (image is null)
        {
            return "Sin plano de fondo";
        }

        if (!File.Exists(image.ImagePath))
        {
            return "Archivo del plano no encontrado — vuelve a subirlo";
        }

        var name = image.SourceFileName ?? Path.GetFileName(image.ImagePath);
        return image.WidthPx is { } w && image.HeightPx is { } h
            ? string.Create(CultureInfo.CurrentCulture, $"{name} · {w:0} × {h:0} px")
            : name;
    }

    private static bool TryGetCommands(InfoBar infoBar, out ISiteCommandService commands)
    {
        commands = App.Services.GetService<ISiteCommandService>()!;
        if (commands is not null)
        {
            return true;
        }

        infoBar.ActionButton = null;
        CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, "No disponible", "El plano de fondo y la escala requieren la base de datos (no está disponible con datos simulados).");
        return false;
    }
}
