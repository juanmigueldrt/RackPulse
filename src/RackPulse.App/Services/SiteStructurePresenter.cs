using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Services;

/// <summary>
/// Abre los diálogos de alta de local, planta y sala (P1 · ORC-207) desde cualquier página (Locales, Plano, Editor de
/// plano) y publica el resultado en la InfoBar de la página. Devuelve lo creado para que la página refresque y lo
/// seleccione; nulo si se canceló o si no hay servicio de comandos (datos simulados).
/// </summary>
public static class SiteStructurePresenter
{
    /// <summary>Alta de local.</summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <returns>El local creado, o nulo.</returns>
    public static async Task<SiteDto?> CreateSiteAsync(FrameworkElement owner, InfoBar? infoBar)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!TryGetServices(infoBar, out var commands, out _))
        {
            return null;
        }

        var dialog = new SiteEditDialog(commands, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Created is { } site && infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Success, $"Local «{site.Name}» creado", "Añádele plantas y salas desde «+ Nueva planta».");
        }

        return dialog.Created;
    }

    /// <summary>Alta de planta.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local preseleccionado, o nulo.</param>
    /// <returns>La planta creada, o nulo.</returns>
    public static async Task<FloorDto?> CreateFloorAsync(FrameworkElement owner, InfoBar? infoBar, SiteId? siteId)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!TryGetServices(infoBar, out var commands, out var queries))
        {
            return null;
        }

        var dialog = new FloorEditDialog(commands, queries, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeAsync(siteId).ConfigureAwait(true);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Created is { } floor && infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Success, $"Planta «{floor.Name}» creada", "Incluye la sala DEFAULT para los elementos sin sala.");
        }

        return dialog.Created;
    }

    /// <summary>Alta de sala.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local preseleccionado, o nulo.</param>
    /// <param name="floorId">Planta preseleccionada, o nulo.</param>
    /// <returns>La sala creada, o nulo.</returns>
    public static async Task<RoomDto?> CreateRoomAsync(FrameworkElement owner, InfoBar? infoBar, SiteId? siteId, FloorId? floorId)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!TryGetServices(infoBar, out var commands, out var queries))
        {
            return null;
        }

        var dialog = new RoomEditDialog(commands, queries, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeAsync(siteId, floorId).ConfigureAwait(true);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Created is { } room && infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Success, $"Sala «{room.Name}» creada", string.IsNullOrWhiteSpace(room.Category) ? string.Empty : room.Category);
        }

        return dialog.Created;
    }

    /// <summary>
    /// P1 · ORC-212: alta de una sala dibujada en el plano (rectángulo o polígono). Abre <see cref="RoomEditDialog"/>
    /// pre-rellenado con la forma; el resultado se publica en la InfoBar.
    /// </summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local.</param>
    /// <param name="floorId">Planta del plano.</param>
    /// <param name="kind">Forma dibujada.</param>
    /// <param name="outline">Contorno (px de plano).</param>
    /// <param name="pxPerMeter">Escala de la planta.</param>
    /// <param name="otherRooms">Salas existentes (para el aviso de solape).</param>
    /// <returns>La sala creada, o nulo.</returns>
    public static async Task<RoomDto?> CreateDrawnRoomAsync(
        FrameworkElement owner,
        InfoBar? infoBar,
        SiteId? siteId,
        FloorId floorId,
        RoomShapeKind kind,
        IReadOnlyList<PlanPoint> outline,
        double pxPerMeter,
        IReadOnlyList<RoomDto> otherRooms)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!TryGetServices(infoBar, out var commands, out var queries))
        {
            return null;
        }

        var dialog = new RoomEditDialog(commands, queries, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeAsync(siteId, floorId).ConfigureAwait(true);
        dialog.PresetGeometry(kind, outline, pxPerMeter, otherRooms);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        return dialog.Created;
    }

    // ===================== P2 · ORC-216: notas y borrado de local desde su tarjeta =====================

    /// <summary>
    /// Edita las notas del local con <see cref="SiteNotesDialog"/> (el resto de campos se reenvía intacto a
    /// <see cref="ISiteCommandService.UpdateSiteAsync"/>). El llamador comprueba antes <c>EditRacks</c> sobre el local.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="site">Local actual.</param>
    /// <returns>El local actualizado, o nulo si se canceló o no hubo cambios.</returns>
    public static async Task<SiteDto?> EditSiteNotesAsync(FrameworkElement owner, InfoBar? infoBar, SiteDto site)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(site);
        if (!TryGetServices(infoBar, out var commands, out _, "La edición de notas del local requiere la base de datos (no está disponible con datos simulados)."))
        {
            return null;
        }

        var dialog = new SiteNotesDialog(commands, site, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Updated is { } updated && infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(
                infoBar,
                InfoBarSeverity.Success,
                $"Notas de «{updated.Name}» guardadas",
                string.IsNullOrWhiteSpace(updated.Notes) ? "El local ya no tiene notas." : string.Empty);
        }

        return dialog.Updated;
    }

    /// <summary>
    /// Elimina un local con confirmación explícita. Si el servicio responde <see cref="CommandErrorCode.InUse"/> (hay racks
    /// o rosetas colocados) pide una segunda confirmación —siempre después de cerrar la primera: WinUI solo admite un
    /// <see cref="ContentDialog"/> abierto— y reintenta con <c>force: true</c>. El llamador comprueba antes
    /// <c>EditRacks</c> sobre el local.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="site">Local a eliminar.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si el local se eliminó.</returns>
    public static async Task<bool> DeleteSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteDto site, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(site);
        if (!TryGetServices(infoBar, out var commands, out _, "La eliminación de locales requiere la base de datos (no está disponible con datos simulados)."))
        {
            return false;
        }

        var floors = site.FloorCount == 1 ? "su planta" : $"sus {site.FloorCount} plantas";
        var first = await SafeConfirmAsync(
            owner,
            $"¿Eliminar el local «{site.Name}»?",
            $"Se eliminarán también {floors} con todas sus salas, tendidos y asignaciones. Esta acción no se puede deshacer.",
            "Eliminar local").ConfigureAwait(true);
        if (!first)
        {
            return false;
        }

        try
        {
            var result = await commands.DeleteSiteAsync(site.Id, force: false, ct).ConfigureAwait(true);
            if (result.Failed && result.ErrorCode == CommandErrorCode.InUse)
            {
                // El primer diálogo ya está cerrado: la segunda confirmación es secuencial.
                var racks = site.RackCount == 1 ? "1 rack" : $"{site.RackCount} racks";
                var outlets = site.OutletCount == 1 ? "1 roseta" : $"{site.OutletCount} rosetas";
                var detail = site.RackCount + site.OutletCount > 0
                    ? $"El local contiene elementos colocados en sus planos ({racks} y {outlets})."
                    : "El local contiene elementos colocados en sus planos.";
                var forced = await SafeConfirmAsync(
                    owner,
                    "El local no está vacío",
                    detail + " Si continúas, el local y su estructura se eliminarán y esos elementos quedarán sin colocar en ningún plano.",
                    "Eliminar de todos modos").ConfigureAwait(true);
                if (!forced)
                {
                    if (infoBar is not null)
                    {
                        infoBar.ActionButton = null;
                        CommandFeedback.Show(infoBar, InfoBarSeverity.Informational, "Eliminación cancelada", $"El local «{site.Name}» no se ha modificado.");
                    }

                    return false;
                }

                result = await commands.DeleteSiteAsync(site.Id, force: true, ct).ConfigureAwait(true);
            }

            if (infoBar is not null)
            {
                infoBar.ActionButton = null;
                CommandFeedback.ShowResult(infoBar, result, $"Local «{site.Name}» eliminado");
            }

            return result.Succeeded;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            if (infoBar is not null)
            {
                infoBar.ActionButton = null;
                CommandFeedback.Show(infoBar, InfoBarSeverity.Error, "No se pudo eliminar el local", ex.Message);
            }

            return false;
        }
    }

    /// <summary>Confirmación que no lanza si ya hay otro <see cref="ContentDialog"/> abierto (devuelve falso).</summary>
    private static async Task<bool> SafeConfirmAsync(FrameworkElement owner, string title, string message, string confirmText)
    {
        try
        {
            return await CommandFeedback.ConfirmAsync(owner.XamlRoot, owner.ActualTheme, title, message, confirmText).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Debug.WriteLine($"SiteStructurePresenter.SafeConfirmAsync: {ex.Message}");
            return false;
        }
    }

    private static bool TryGetServices(
        InfoBar? infoBar,
        out ISiteCommandService commands,
        out ISiteQueryService queries,
        string unavailableMessage = "La creación de locales, plantas y salas requiere la base de datos (no está disponible con datos simulados).")
    {
        commands = App.Services.GetService<ISiteCommandService>()!;
        queries = App.Services.GetService<ISiteQueryService>()!;
        if (commands is not null && queries is not null)
        {
            return true;
        }

        if (infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, "No disponible", unavailableMessage);
        }

        return false;
    }
}
