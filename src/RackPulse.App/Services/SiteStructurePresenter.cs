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

    private static bool TryGetServices(InfoBar? infoBar, out ISiteCommandService commands, out ISiteQueryService queries)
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
            CommandFeedback.Show(infoBar, InfoBarSeverity.Warning, "No disponible", "La creación de locales, plantas y salas requiere la base de datos (no está disponible con datos simulados).");
        }

        return false;
    }
}
