using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Activity;

namespace RackPulse.App.Controls.Activity;

/// <summary>
/// Barra de filtros combinables de Actividad / Logs (ORC-189, D21): texto libre, chips de severidad,
/// categoría, rango temporal rápido y «Limpiar filtros». Todo el estado vive en <see cref="ActivityViewModel"/>.
/// </summary>
public sealed partial class ActivityFilterBar : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(ActivityViewModel),
        typeof(ActivityFilterBar),
        new PropertyMetadata(null, (d, _) => ((ActivityFilterBar)d).Bindings.Update()));

    public ActivityFilterBar()
    {
        InitializeComponent();
    }

    /// <summary>ViewModel de la página que la contiene.</summary>
    public ActivityViewModel? ViewModel
    {
        get => (ActivityViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
}
