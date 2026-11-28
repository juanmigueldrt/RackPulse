using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels;

namespace RackPulse.App.Views.Parts;

/// <summary>
/// Panel lateral del detalle de rack: resumen de estadísticas y ficha del equipo seleccionado
/// (o un estado vacío discreto). Solo lectura; todos los colores salen de los tokens <c>Rp*</c>.
/// </summary>
public sealed partial class DeviceInfoPanel : UserControl
{
    /// <summary>ViewModel del detalle de rack que alimenta el panel.</summary>
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(RackDetailViewModel),
        typeof(DeviceInfoPanel),
        new PropertyMetadata(null, OnViewModelChanged));

    public DeviceInfoPanel()
    {
        InitializeComponent();
    }

    /// <summary>ViewModel del detalle de rack, o nulo mientras no se asigne.</summary>
    public RackDetailViewModel? ViewModel
    {
        get => (RackDetailViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DeviceInfoPanel)d).Bindings.Update();
}
