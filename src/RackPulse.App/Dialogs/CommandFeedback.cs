using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Presentación común de un <see cref="CommandResult"/> (ORC-198): los <c>Errors</c> son bloqueantes (InfoBar roja,
/// el diálogo no se cierra) y los <c>Warnings</c> PoE / IP / MAC son avisos no bloqueantes (InfoBar ámbar en la página).
/// </summary>
public static class CommandFeedback
{
    /// <summary>Texto de los errores bloqueantes (una línea por error).</summary>
    public static string FormatErrors(CommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Errors.Count > 0)
        {
            return string.Join(Environment.NewLine, result.Errors.Select(e => "• " + e.Message));
        }

        return result.ErrorMessage ?? "No se pudo completar la operación.";
    }

    /// <summary>Texto de los avisos no bloqueantes, o nulo si no hay.</summary>
    public static string? FormatWarnings(CommandResult? result) =>
        result is { HasWarnings: true } ? FormatIssues(result.Warnings) : null;

    /// <summary>Texto de una lista de incidencias.</summary>
    public static string FormatIssues(IEnumerable<TopologyIssue> issues) =>
        string.Join(Environment.NewLine, issues.Select(w => "• " + w.Message));

    /// <summary>Muestra en una InfoBar de diálogo los errores bloqueantes del resultado.</summary>
    public static void ShowErrors(InfoBar bar, CommandResult result) => ShowError(bar, FormatErrors(result));

    /// <summary>Muestra un error bloqueante en una InfoBar de diálogo.</summary>
    public static void ShowError(InfoBar bar, string message)
    {
        ArgumentNullException.ThrowIfNull(bar);
        bar.Severity = InfoBarSeverity.Error;
        bar.Title = "No se puede guardar";
        bar.Message = message;
        bar.IsOpen = true;
    }

    /// <summary>Cierra la InfoBar de errores de un diálogo.</summary>
    public static void Clear(InfoBar bar)
    {
        ArgumentNullException.ThrowIfNull(bar);
        bar.IsOpen = false;
        bar.Message = string.Empty;
    }

    /// <summary>
    /// Muestra el resultado de un comando en la InfoBar no intrusiva de una página: éxito (verde), éxito con avisos
    /// PoE / IP / MAC (ámbar) o fallo (rojo).
    /// </summary>
    public static void ShowResult(InfoBar bar, CommandResult result, string successMessage, IEnumerable<TopologyIssue>? extraWarnings = null)
    {
        ArgumentNullException.ThrowIfNull(bar);
        ArgumentNullException.ThrowIfNull(result);
        var warnings = result.Warnings.Concat(extraWarnings ?? Array.Empty<TopologyIssue>()).Distinct().ToList();
        if (result.Failed)
        {
            Show(bar, InfoBarSeverity.Error, "Operación rechazada", FormatErrors(result));
        }
        else if (warnings.Count > 0)
        {
            Show(bar, InfoBarSeverity.Warning, successMessage, "Avisos:" + Environment.NewLine + FormatIssues(warnings));
        }
        else
        {
            Show(bar, InfoBarSeverity.Success, successMessage, string.Empty);
        }
    }

    /// <summary>Muestra un mensaje en la InfoBar de una página.</summary>
    public static void Show(InfoBar bar, InfoBarSeverity severity, string title, string message)
    {
        ArgumentNullException.ThrowIfNull(bar);
        bar.Severity = severity;
        bar.Title = title;
        bar.Message = message;
        bar.IsOpen = true;
    }

    /// <summary>
    /// Pide confirmación con un <see cref="ContentDialog"/> con el estilo UniFi (botón primario de acento).
    /// </summary>
    public static async Task<bool> ConfirmAsync(XamlRoot root, ElementTheme theme, string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
            },
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["RpSubtleButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
        };

        return await ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>Muestra un diálogo de forma segura (solo uno a la vez en WinUI).</summary>
    public static async Task<ContentDialogResult> ShowSafeAsync(ContentDialog dialog)
    {
        // La página pudo descargarse (navegación, Ctrl+K) mientras se esperaba un servicio: sin XamlRoot,
        // ShowAsync lanza E_INVALIDARG y, desde un manejador async void, cerraba la aplicación.
        if (dialog.XamlRoot is null)
        {
            return ContentDialogResult.None;
        }

        try
        {
            return await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // Ya hay otro ContentDialog abierto, o la ventana dejó de ser válida.
            System.Diagnostics.Debug.WriteLine($"CommandFeedback.ShowSafeAsync: {ex.Message}");
            return ContentDialogResult.None;
        }
    }

    /// <summary>Texto con formato de etiqueta de tipo de equipo.</summary>
    public static string DeviceKindLabel(RackPulse.Contracts.DeviceKind kind) => kind switch
    {
        RackPulse.Contracts.DeviceKind.Switch => "Switch",
        RackPulse.Contracts.DeviceKind.PatchPanel => "Patch panel",
        RackPulse.Contracts.DeviceKind.Router => "Router",
        RackPulse.Contracts.DeviceKind.Server => "Servidor",
        RackPulse.Contracts.DeviceKind.Ups => "SAI / UPS",
        RackPulse.Contracts.DeviceKind.Firewall => "Firewall",
        _ => "Accesorio",
    };
}
