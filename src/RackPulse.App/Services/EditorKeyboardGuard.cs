using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace RackPulse.App.Services;

/// <summary>
/// ORC-238 · Decide si los atajos de lienzo (Espacio, A, Ctrl+Z/Y/D/C/V…) deben suprimirse porque el usuario está
/// escribiendo en un campo o tiene un diálogo / menú / flyout abierto. Lo comparten el editor de planos y
/// <c>InfiniteCanvasKeyboard</c>.
/// </summary>
public static class EditorKeyboardGuard
{
    /// <summary>Profundidad máxima que se inspecciona dentro de un popup abierto.</summary>
    private const int PopupSearchDepth = 4;

    /// <summary>
    /// Verdadero si el elemento con foco es (o desciende de) un control de entrada de texto, o si hay abierto un
    /// <see cref="ContentDialog"/>, <see cref="MenuFlyoutPresenter"/> o <see cref="FlyoutPresenter"/> en <paramref name="root"/>.
    /// </summary>
    /// <param name="root">Raíz XAML de la página.</param>
    /// <returns>Verdadero si los atajos del lienzo no deben ejecutarse.</returns>
    public static bool ShouldSuppress(XamlRoot? root)
    {
        if (root is null)
        {
            return false;
        }

        try
        {
            if (IsTextInputOrInside(FocusManager.GetFocusedElement(root) as DependencyObject))
            {
                return true;
            }

            return HasBlockingPopup(VisualTreeHelper.GetOpenPopupsForXamlRoot(root));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"EditorKeyboardGuard.ShouldSuppress: {ex.Message}");
            return false;
        }
    }

    /// <summary>Verdadero si <paramref name="element"/> o algún ancestro visual es un control de entrada de texto.</summary>
    /// <param name="element">Elemento con foco.</param>
    /// <returns>Verdadero si se está escribiendo.</returns>
    public static bool IsTextInputOrInside(DependencyObject? element)
    {
        var current = element;
        var guard = 0;
        while (current is not null && guard++ < 64)
        {
            if (IsTextInput(current))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    /// <summary>Control que consume el teclado como texto o selección.</summary>
    /// <param name="element">Elemento.</param>
    /// <returns>Verdadero si es un control de entrada.</returns>
    public static bool IsTextInput(DependencyObject? element) => element switch
    {
        TextBox or PasswordBox or NumberBox or AutoSuggestBox or RichEditBox or ComboBoxItem => true,
        ComboBox combo => combo.IsEditable || combo.IsDropDownOpen,
        _ => false,
    };

    /// <summary>Verdadero si alguno de los popups abiertos aloja un diálogo, un menú o un flyout.</summary>
    /// <param name="popups">Popups abiertos.</param>
    /// <returns>Verdadero si hay una superficie modal o transitoria abierta.</returns>
    public static bool HasBlockingPopup(IEnumerable<Popup>? popups)
    {
        if (popups is null)
        {
            return false;
        }

        foreach (var popup in popups)
        {
            if (popup is { IsOpen: true, Child: { } child } && ContainsBlockingSurface(child, PopupSearchDepth))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsBlockingSurface(DependencyObject element, int depth)
    {
        if (element is ContentDialog or MenuFlyoutPresenter or FlyoutPresenter)
        {
            return true;
        }

        if (depth <= 0)
        {
            return false;
        }

        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var i = 0; i < count; i++)
        {
            if (ContainsBlockingSurface(VisualTreeHelper.GetChild(element, i), depth - 1))
            {
                return true;
            }
        }

        return false;
    }
}
