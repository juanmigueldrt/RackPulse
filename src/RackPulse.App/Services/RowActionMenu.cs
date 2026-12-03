using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace RackPulse.App.Services;

/// <summary>Acción de un menú ⋮ / clic derecho de fila (ORC-255).</summary>
/// <param name="Key">Clave .resw (sin sufijo) del texto.</param>
/// <param name="Fallback">Texto de respaldo en español.</param>
/// <param name="Glyph">Glifo de Segoe Fluent Icons.</param>
/// <param name="Run">Acción asíncrona.</param>
/// <param name="Enabled">Si está habilitada.</param>
/// <param name="SeparatorBefore">Separador previo.</param>
public sealed record RowAction(string Key, string Fallback, string Glyph, Func<Task> Run, bool Enabled = true, bool SeparatorBefore = false);

/// <summary>Construye y muestra el menú de acciones de una fila (⋮ y clic derecho comparten definición).</summary>
public static class RowActionMenu
{
    /// <summary>Crea el menú; los fallos se notifican en <paramref name="infoBar"/>.</summary>
    public static MenuFlyout Build(IEnumerable<RowAction> actions, InfoBar? infoBar)
    {
        var flyout = new MenuFlyout();
        foreach (var action in actions)
        {
            if (action.SeparatorBefore && flyout.Items.Count > 0)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
            }

            var item = new MenuFlyoutItem
            {
                Text = UiText.Get(action.Key, action.Fallback),
                Icon = new FontIcon { Glyph = action.Glyph },
                IsEnabled = action.Enabled,
            };
            item.Click += async (_, _) =>
            {
                try
                {
                    await action.Run();
                }
                catch (Exception ex)
                {
                    if (infoBar is not null)
                    {
                        infoBar.Severity = InfoBarSeverity.Error;
                        infoBar.Message = ex.Message;
                        infoBar.IsOpen = true;
                    }
                }
            };
            flyout.Items.Add(item);
        }

        return flyout;
    }

    /// <summary>Muestra el menú bajo el botón ⋮.</summary>
    public static void ShowAtButton(object sender, Func<object, IEnumerable<RowAction>?> actionsFor, InfoBar? infoBar)
    {
        if (sender is FrameworkElement { Tag: { } tag } element && actionsFor(tag) is { } actions)
        {
            Build(actions, infoBar).ShowAt(element);
        }
    }

    /// <summary>Muestra el menú en la posición del clic derecho.</summary>
    public static void ShowAtPointer(object sender, RightTappedRoutedEventArgs e, Func<object, IEnumerable<RowAction>?> actionsFor, InfoBar? infoBar)
    {
        if (sender is FrameworkElement { Tag: { } tag } element && actionsFor(tag) is { } actions)
        {
            Build(actions, infoBar).ShowAt(element, e.GetPosition(element));
            e.Handled = true;
        }
    }
}
