using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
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
    /// <param name="allowedSiteIds">ORC-253: locales permitidos en el selector (contexto de proyecto), o nulo para todos.</param>
    /// <returns>La planta creada (con su plano si se importó imagen/PDF), o nulo.</returns>
    public static async Task<FloorDto?> CreateFloorAsync(FrameworkElement owner, InfoBar? infoBar, SiteId? siteId, IReadOnlyCollection<SiteId>? allowedSiteIds = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (!TryGetServices(infoBar, out var commands, out var queries))
        {
            return null;
        }

        var dialog = new FloorEditDialog(commands, queries, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeAsync(siteId, allowedSiteIds).ConfigureAwait(true);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Created is not { } floor)
        {
            return null;
        }

        var title = $"Planta «{floor.Name}» creada";
        var message = "Incluye la sala DEFAULT para los elementos sin sala.";
        var severity = InfoBarSeverity.Success;
        if (dialog.SelectedPlanFile is { } file)
        {
            // ORC-253: tras crear en blanco se importa la imagen/PDF; si falla, la planta se conserva en blanco con un aviso.
            try
            {
                var draft = await FloorPlanAssetImporter.PrepareAsync(owner, file, floor.Id, fitPlanToImage: true).ConfigureAwait(true);
                if (draft is not null)
                {
                    var result = await commands.UpdateFloorPlanAsync(floor.Id, draft).ConfigureAwait(true);
                    if (result.Failed || result.Value is null)
                    {
                        throw new InvalidOperationException(CommandFeedback.FormatErrors(result));
                    }

                    floor = result.Value;
                    message = UiText.Get("FloorEdit_ImageImported", "Plano importado desde «{0}».").Replace("{0}", draft.SourceFileName ?? file.Name, StringComparison.Ordinal);
                }
            }
            catch (Exception ex)
            {
                severity = InfoBarSeverity.Warning;
                message = UiText.Get("FloorEdit_ImageFailed", "La planta se creó en blanco, pero no se pudo importar la imagen: {0}").Replace("{0}", ex.Message, StringComparison.Ordinal);
            }
        }

        if (infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, severity, title, message);
        }

        return floor;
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
    /// P3 · ORC-228: edición de un local (datos y persona responsable) con <see cref="SiteEditDialog"/> en modo edición.
    /// Devuelve el local actualizado para que la página refresque su vista. El llamador comprueba antes <c>EditRacks</c>.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="site">Local a editar.</param>
    /// <returns>El local actualizado, o nulo si se canceló.</returns>
    public static async Task<SiteDto?> EditSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteDto site)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(site);
        if (!TryGetServices(infoBar, out var commands, out _, "La edición de locales requiere la base de datos (no está disponible con datos simulados)."))
        {
            return null;
        }

        var dialog = new SiteEditDialog(commands, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        dialog.InitializeForEdit(site);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Updated is { } updated && infoBar is not null)
        {
            infoBar.ActionButton = null;
            CommandFeedback.Show(infoBar, InfoBarSeverity.Success, $"Local «{updated.Name}» actualizado", ResponsibleSummary(updated.ResponsiblePerson, null));
        }

        return dialog.Updated;
    }

    /// <summary>
    /// P3 · ORC-228: edición de una planta (nombre, nivel y persona responsable) con <see cref="FloorEditDialog"/> en modo
    /// edición. El responsable de la planta lo heredan sus salas y los equipos de sus racks sin responsable propio, así
    /// que la página debe recargar plano/recursos al recibir la planta actualizada. El llamador comprueba antes
    /// <c>EditRacks</c>.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="floor">Planta a editar.</param>
    /// <returns>La planta actualizada, o nulo si se canceló.</returns>
    public static async Task<FloorDto?> EditFloorAsync(FrameworkElement owner, InfoBar? infoBar, FloorDto floor)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(floor);
        if (!TryGetServices(infoBar, out var commands, out var queries, "La edición de plantas requiere la base de datos (no está disponible con datos simulados)."))
        {
            return null;
        }

        var dialog = new FloorEditDialog(commands, queries, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeForEditAsync(floor).ConfigureAwait(true);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Updated is { } updated && infoBar is not null)
        {
            infoBar.ActionButton = null;
            var changedResponsible = !string.Equals(
                ResponsiblePersonResolver.Normalize(floor.ResponsiblePerson),
                ResponsiblePersonResolver.Normalize(updated.ResponsiblePerson),
                StringComparison.Ordinal);
            CommandFeedback.Show(
                infoBar,
                InfoBarSeverity.Success,
                $"Planta «{updated.Name}» actualizada",
                changedResponsible
                    ? ResponsibleSummary(updated.ResponsiblePerson, null) + " Las salas y equipos sin responsable propio lo heredan."
                    : string.Empty);
        }

        return dialog.Updated;
    }

    /// <summary>Texto breve del responsable para las InfoBar (P3 · ORC-228).</summary>
    /// <param name="own">Responsable propio.</param>
    /// <param name="effective">Responsable efectivo (heredado), o nulo.</param>
    /// <returns>Texto.</returns>
    public static string ResponsibleSummary(string? own, string? effective)
    {
        if (ResponsiblePersonResolver.Normalize(own) is { } o)
        {
            return $"Responsable: {o}.";
        }

        return ResponsiblePersonResolver.Normalize(effective) is { } e
            ? $"Responsable heredado de planta: {e}."
            : "Sin responsable.";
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

    // ===================== P1 · ORC-231: edición y borrado de salas =====================

    /// <summary>
    /// Edita una sala existente (nombre y categoría) con <see cref="RoomEditDialog"/> en modo edición; el contorno se
    /// conserva. La sala <c>DEFAULT</c> no se edita. El llamador comprueba antes <c>EditRacks</c> sobre la sala.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="room">Sala a editar.</param>
    /// <returns>La sala actualizada, o nulo si se canceló.</returns>
    public static async Task<RoomDto?> EditRoomAsync(FrameworkElement owner, InfoBar? infoBar, RoomDto room)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(room);
        if (room.IsDefault || RoomEditDialog.IsReservedName(room.Name))
        {
            ShowDefaultProtected(infoBar, "editar");
            return null;
        }

        if (!TryGetServices(infoBar, out var commands, out var queries, "La edición de salas requiere la base de datos (no está disponible con datos simulados)."))
        {
            return null;
        }

        var dialog = new RoomEditDialog(commands, queries, owner.ActualTheme) { XamlRoot = owner.XamlRoot };
        await dialog.InitializeForEditAsync(room).ConfigureAwait(true);
        await CommandFeedback.ShowSafeAsync(dialog).ConfigureAwait(true);
        if (dialog.Updated is { } updated && infoBar is not null)
        {
            infoBar.ActionButton = null;
            var renamed = !string.Equals(updated.Name, room.Name, StringComparison.Ordinal);
            var changedResponsible = !string.Equals(
                ResponsiblePersonResolver.Normalize(room.ResponsiblePerson),
                ResponsiblePersonResolver.Normalize(updated.ResponsiblePerson),
                StringComparison.Ordinal);
            var detail = string.IsNullOrWhiteSpace(updated.Category) ? string.Empty : updated.Category;
            if (changedResponsible)
            {
                // P3 · ORC-228: el DTO devuelto puede no traer el efectivo heredado; se usa el de la sala original.
                var inherited = updated.EffectiveResponsiblePerson
                    ?? (room.IsResponsibleInherited ? room.EffectiveResponsiblePerson : null);
                detail = string.Join(" · ", new[] { detail, ResponsibleSummary(updated.ResponsiblePerson, inherited) }.Where(s => s.Length > 0));
            }

            CommandFeedback.Show(
                infoBar,
                InfoBarSeverity.Success,
                renamed ? $"Sala «{room.Name}» renombrada a «{updated.Name}»" : $"Sala «{updated.Name}» actualizada",
                detail);
        }

        return dialog.Updated;
    }

    /// <summary>
    /// Borra una sala con confirmación explícita indicando cuántos racks y rosetas pasarán a la sala <c>DEFAULT</c> de la
    /// planta. La sala <c>DEFAULT</c> no se borra. El llamador comprueba antes <c>EditRacks</c> sobre la sala.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="room">Sala a borrar.</param>
    /// <param name="rackCount">Racks asignados a la sala.</param>
    /// <param name="outletCount">Rosetas asignadas a la sala.</param>
    /// <returns>Verdadero si la sala se eliminó.</returns>
    public static async Task<bool> DeleteRoomAsync(FrameworkElement owner, InfoBar? infoBar, RoomDto room, int rackCount = 0, int outletCount = 0)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(room);
        if (room.IsDefault || RoomEditDialog.IsReservedName(room.Name))
        {
            ShowDefaultProtected(infoBar, "borrar");
            return false;
        }

        if (!TryGetServices(infoBar, out var commands, out _, "El borrado de salas requiere la base de datos (no está disponible con datos simulados)."))
        {
            return false;
        }

        var confirmed = await SafeConfirmAsync(
            owner,
            $"¿Borrar la sala «{room.Name}»?",
            DeleteRoomMessage(rackCount, outletCount),
            "Borrar sala").ConfigureAwait(true);
        if (!confirmed)
        {
            return false;
        }

        try
        {
            var result = await commands.DeleteRoomAsync(room.Id).ConfigureAwait(true);
            if (infoBar is not null)
            {
                infoBar.ActionButton = null;
                CommandFeedback.ShowResult(infoBar, result, $"Sala «{room.Name}» eliminada");
            }

            return result.Succeeded;
        }
        catch (Exception ex)
        {
            if (infoBar is not null)
            {
                infoBar.ActionButton = null;
                CommandFeedback.Show(infoBar, InfoBarSeverity.Error, "No se pudo borrar la sala", ex.Message);
            }

            return false;
        }
    }

    /// <summary>Texto de confirmación del borrado de una sala con el recuento de elementos que pasan a <c>DEFAULT</c>.</summary>
    /// <param name="rackCount">Racks de la sala.</param>
    /// <param name="outletCount">Rosetas de la sala.</param>
    /// <returns>Mensaje.</returns>
    public static string DeleteRoomMessage(int rackCount, int outletCount)
    {
        rackCount = Math.Max(0, rackCount);
        outletCount = Math.Max(0, outletCount);
        if (rackCount + outletCount == 0)
        {
            return "La sala no tiene racks ni rosetas asignados. Si más adelante se coloca algo en esa zona, irá a la sala DEFAULT de la planta. Esta acción no se puede deshacer.";
        }

        var racks = rackCount == 1 ? "1 rack" : $"{rackCount} racks";
        var outlets = outletCount == 1 ? "1 roseta" : $"{outletCount} rosetas";
        return $"Sus {racks} y {outlets} pasarán a la sala DEFAULT de la planta (no se borran ni se mueven en el plano). Esta acción no se puede deshacer.";
    }

    private static void ShowDefaultProtected(InfoBar? infoBar, string verb)
    {
        if (infoBar is null)
        {
            return;
        }

        infoBar.ActionButton = null;
        CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, "Sala protegida",
            $"No se puede {verb} la sala {RoomEditDialog.ReservedDefaultName}: recoge los racks y rosetas sin sala de la planta.");
    }

    // ===================== P3 · ORC-223: mover a otro padre (delegan en HierarchyMovePresenter) =====================

    /// <summary>
    /// Mueve una sala a otra planta (<see cref="MoveToParentDialog"/>). La sala <c>DEFAULT</c> no se mueve. El llamador
    /// comprueba antes <c>EditRacks</c> sobre la sala; el servicio lo comprueba también sobre la planta destino.
    /// </summary>
    /// <param name="owner">Elemento de la página (XamlRoot y tema).</param>
    /// <param name="infoBar">InfoBar de la página para el resultado, o nulo.</param>
    /// <param name="room">Sala a mover.</param>
    /// <returns>El impacto aplicado, o nulo si se canceló o falló.</returns>
    public static async Task<HierarchyMoveResultDto?> MoveRoomAsync(FrameworkElement owner, InfoBar? infoBar, RoomDto room)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(room);
        if (room.IsDefault || RoomEditDialog.IsReservedName(room.Name))
        {
            ShowDefaultProtected(infoBar, "mover");
            return null;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(infoBar);
            return null;
        }

        return await presenter.MoveRoomAsync(owner, infoBar, room).ConfigureAwait(true);
    }

    /// <summary>Elige una sala (no DEFAULT) del local y la mueve a otra planta.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local de origen.</param>
    /// <returns>El impacto aplicado, o nulo.</returns>
    public static async Task<HierarchyMoveResultDto?> MoveRoomFromSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteId siteId)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(infoBar);
            return null;
        }

        return await presenter.MoveRoomFromSiteAsync(owner, infoBar, siteId).ConfigureAwait(true);
    }

    /// <summary>Mueve una planta a otro local. El llamador comprueba antes <c>EditRacks</c> sobre la planta.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="floor">Planta a mover.</param>
    /// <returns>El impacto aplicado, o nulo.</returns>
    public static async Task<HierarchyMoveResultDto?> MoveFloorAsync(FrameworkElement owner, InfoBar? infoBar, FloorDto floor)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(floor);
        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(infoBar);
            return null;
        }

        return await presenter.MoveFloorAsync(owner, infoBar, floor).ConfigureAwait(true);
    }

    /// <summary>Elige una planta del local y la mueve a otro local.</summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="siteId">Local de origen.</param>
    /// <returns>El impacto aplicado, o nulo.</returns>
    public static async Task<HierarchyMoveResultDto?> MoveFloorFromSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteId siteId)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(infoBar);
            return null;
        }

        return await presenter.MoveFloorFromSiteAsync(owner, infoBar, siteId).ConfigureAwait(true);
    }

    /// <summary>
    /// Mueve un local a otra organización. El llamador comprueba antes <c>EditRacks</c> sobre el local y
    /// <c>ManageUsers</c> sobre la organización.
    /// </summary>
    /// <param name="owner">Elemento de la página.</param>
    /// <param name="infoBar">InfoBar de la página, o nulo.</param>
    /// <param name="site">Local a mover.</param>
    /// <returns>El impacto aplicado, o nulo.</returns>
    public static async Task<HierarchyMoveResultDto?> MoveSiteAsync(FrameworkElement owner, InfoBar? infoBar, SiteDto site)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(site);
        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(infoBar);
            return null;
        }

        return await presenter.MoveSiteAsync(owner, infoBar, site).ConfigureAwait(true);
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
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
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
