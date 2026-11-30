using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Search;

namespace RackPulse.App.Controls.Search;

/// <summary>Plantilla por tipo de fila del desplegable de <c>Ctrl+K</c> (ORC-201): encabezado, resultado, acción (ORC-226) o mensaje.</summary>
public sealed partial class GlobalSearchTemplateSelector : DataTemplateSelector
{
    /// <summary>Encabezado de grupo.</summary>
    public DataTemplate? HeaderTemplate { get; set; }

    /// <summary>Resultado navegable.</summary>
    public DataTemplate? ResultTemplate { get; set; }

    /// <summary>Mensaje informativo.</summary>
    public DataTemplate? MessageTemplate { get; set; }

    /// <summary>Acción ejecutable de la paleta (P3 · ORC-226).</summary>
    public DataTemplate? ActionTemplate { get; set; }

    /// <inheritdoc />
    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        GlobalSearchHeaderSuggestion => HeaderTemplate,
        GlobalSearchMessageSuggestion => MessageTemplate,
        GlobalSearchActionSuggestion => ActionTemplate ?? ResultTemplate,
        _ => ResultTemplate,
    };

    /// <inheritdoc />
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
