using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// OPT-A1 · Flujos comunes de operaciones de sala: solape (RoomOverlap) y gestión de errores.
public sealed partial class FloorPlanEditorPage
{
    /// <summary>Código de error de solape de <c>UpdateRoomGeometryAsync</c>.</summary>
    private const string RoomOverlapCode = RoomOverlapLabels.OverlapErrorCode;

    /// <summary>
    /// OPT-A1 · Flujo común «guardar → si <c>RoomOverlap</c> pedir confirmación → reintentar con <c>allowOverlap: true</c>»
    /// de editar vértices, girar, duplicar/pegar y redimensionar salas.
    /// </summary>
    /// <typeparam name="T">Tipo del resultado del comando.</typeparam>
    /// <param name="confirmPredicted">
    /// Pregunta por el solape ya previsto en cliente (vista previa), o nulo si no se prevé ninguno. Si se acepta, el primer
    /// guardado ya permite el solape.
    /// </param>
    /// <param name="save">Guardado; recibe <c>allowOverlap</c>.</param>
    /// <param name="confirmBackendOverlap">
    /// Pregunta por el solape que detectó el backend y la vista previa no vio (otra sesión); recibe los mensajes
    /// <c>RoomOverlap</c>.
    /// </param>
    /// <param name="onCanceled">Acción al rechazar cualquiera de las dos preguntas (revertir, informar…).</param>
    /// <returns>Resultado final del guardado, o nulo si el usuario canceló.</returns>
    private static async Task<CommandResult<T>?> SaveWithOverlapConfirmationAsync<T>(
        Func<Task<bool>>? confirmPredicted,
        Func<bool, Task<CommandResult<T>>> save,
        Func<IReadOnlyList<string>, Task<bool>> confirmBackendOverlap,
        Action? onCanceled = null)
    {
        var allowOverlap = false;
        if (confirmPredicted is not null)
        {
            if (!await confirmPredicted())
            {
                onCanceled?.Invoke();
                return null;
            }

            allowOverlap = true;
        }

        var result = await save(allowOverlap);
        if (allowOverlap || !result.Failed || !RoomOverlapLabels.HasOverlap(result.Errors))
        {
            return result;
        }

        if (!await confirmBackendOverlap(RoomOverlapLabels.OverlapMessages(result.Errors)))
        {
            onCanceled?.Invoke();
            return null;
        }

        return await save(true);
    }

    /// <summary>
    /// OPT-A1 · Ejecuta una operación de sala con el patrón común: marca <c>_roomBusy</c>, captura cualquier excepción
    /// (traza + InfoBar de error) y, al terminar, libera <c>_roomBusy</c>, limpia y (opcionalmente) devuelve el foco al plano.
    /// </summary>
    /// <param name="operation">Operación.</param>
    /// <param name="errorContext">Contexto de la traza de depuración («error al girar las salas»).</param>
    /// <param name="failedTitle">Título de la InfoBar de error.</param>
    /// <param name="onError">Acción adicional ante una excepción (antes de mostrar el error), o nula.</param>
    /// <param name="cleanup">Limpieza tras liberar <c>_roomBusy</c>, o nula.</param>
    /// <param name="focusPlan">Devuelve el foco al plano al terminar.</param>
    /// <returns>Tarea.</returns>
    private async Task RunRoomOperationAsync(
        Func<Task> operation,
        string errorContext,
        string failedTitle,
        Action? onError = null,
        Action? cleanup = null,
        bool focusPlan = true)
    {
        _roomBusy = true;
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage: {errorContext}: {ex}");
            onError?.Invoke();
            ShowStructure(InfoBarSeverity.Error, failedTitle, ex.Message);
        }
        finally
        {
            _roomBusy = false;
            cleanup?.Invoke();
            if (focusPlan)
            {
                PlanFocusHost.Focus(FocusState.Programmatic);
            }
        }
    }

    /// <summary>OPT-A1 · Restablece la selección de salas <paramref name="ids"/> tras recargar y refresca lista e inspector.</summary>
    /// <param name="ids">Salas a seleccionar.</param>
    private void ReselectRooms(IEnumerable<RoomId> ids)
    {
        _roomSelectionModel.Set(ids);
        SyncRoomListFromSelection();
        UpdateRotatePanel();
    }

    /// <summary>Diálogo de solape: «Revertir cambio» (por defecto) o «Guardar permitiendo solape».</summary>
    private async Task<bool> ConfirmOverlapAsync(string roomName, IReadOnlyList<string> others, bool namesAreMessages = false)
    {
        var list = namesAreMessages ? string.Join(Environment.NewLine, others) : string.Join(", ", others.Select(n => $"«{n}»"));
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            Text = namesAreMessages
                ? $"El nuevo contorno de «{roomName}» se solapa con otras salas:"
                : $"El nuevo contorno de «{roomName}» se solapa con {(others.Count == 1 ? "la sala" : "las salas")}:",
            TextWrapping = TextWrapping.WrapWholeWords,
            Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
        });
        body.Children.Add(new TextBlock
        {
            Text = list,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["RpLinkDownBrush"],
            TextWrapping = TextWrapping.WrapWholeWords,
        });
        body.Children.Add(new TextBlock
        {
            Text = "Los racks y rosetas de la zona común podrán quedar asignados a cualquiera de ellas. ¿Revertir el cambio o guardarlo permitiendo el solape?",
            TextWrapping = TextWrapping.WrapWholeWords,
            Style = (Style)Application.Current.Resources["RpCaptionTextStyle"],
        });

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Solape de salas (RoomOverlap)",
            Content = body,
            PrimaryButtonText = "Guardar permitiendo solape",
            CloseButtonText = "Revertir cambio",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpSubtleButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
        };

        return await Dialogs.CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>Diálogo de solape de ORC-237: «Guardar con solape» o «Cancelar» (por defecto).</summary>
    private async Task<bool> ConfirmSaveWithOverlapAsync(string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = UiText.Get("FloorPlanEditor_OverlapDialogTitle", "Solape de salas"),
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
            },
            PrimaryButtonText = UiText.Get("FloorPlanEditor_SaveWithOverlap", "Guardar con solape"),
            CloseButtonText = UiText.Get("FloorPlanEditor_CancelOverlap", "Cancelar"),
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpSubtleButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
        };

        return await Dialogs.CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }
}
