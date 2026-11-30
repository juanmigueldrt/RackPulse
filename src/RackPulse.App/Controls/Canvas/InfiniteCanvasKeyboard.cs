using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace RackPulse.App.Controls.InfiniteCanvas;

/// <summary>
/// Pan temporal con Espacio para un <see cref="InfiniteCanvasHost"/> (ORC-230B). <see cref="InfiniteCanvasHost"/> es un
/// <see cref="Grid"/> y no recibe foco; las páginas lo envuelven en un control enfocable (p. ej. un
/// <see cref="ContentControl"/> con <c>IsTabStop="True"</c>) y conectan aquí su teclado.
/// </summary>
public static class InfiniteCanvasKeyboard
{
    /// <summary>
    /// Verdadero si el elemento con foco es un control de entrada de texto (Espacio debe escribir, no desplazar).
    /// </summary>
    public static bool IsTextInputFocused(XamlRoot? root)
    {
        if (root is null)
            return false;
        var focused = FocusManager.GetFocusedElement(root);
        return focused is TextBox or PasswordBox or RichEditBox or NumberBox or AutoSuggestBox or ComboBox;
    }

    /// <summary>
    /// Conecta Espacio (mantener) → <see cref="InfiniteCanvasHost.IsSpacePanActive"/> sobre <paramref name="focusHost"/>,
    /// que además toma el foco al pulsar sobre el lienzo. Desactiva el Espacio interno del host.
    /// </summary>
    public static void AttachSpacePan(Control focusHost, InfiniteCanvasHost host)
    {
        host.EnableSpaceKeyPan = false;
        focusHost.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) => focusHost.Focus(FocusState.Pointer)), handledEventsToo: true);
        focusHost.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Space || e.Handled || IsTextInputFocused(focusHost.XamlRoot))
                return;
            host.IsSpacePanActive = true;
            e.Handled = true;
        };
        focusHost.KeyUp += (_, e) =>
        {
            if (e.Key != VirtualKey.Space || !host.IsSpacePanActive)
                return;
            host.IsSpacePanActive = false;
            e.Handled = true;
        };
        focusHost.LostFocus += (_, _) => host.IsSpacePanActive = false;
    }
}
