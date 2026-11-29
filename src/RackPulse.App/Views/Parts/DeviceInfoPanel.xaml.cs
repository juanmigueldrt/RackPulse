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

    /// <summary>El usuario pulsa «Editar / mover» en la ficha del equipo seleccionado (ORC-198).</summary>
    public event EventHandler? EditDeviceRequested;

    /// <summary>El usuario pulsa «Eliminar» en la ficha del equipo seleccionado (ORC-198).</summary>
    public event EventHandler? DeleteDeviceRequested;

    private void EditDeviceButton_Click(object sender, RoutedEventArgs e) => EditDeviceRequested?.Invoke(this, EventArgs.Empty);

    private void DeleteDeviceButton_Click(object sender, RoutedEventArgs e) => DeleteDeviceRequested?.Invoke(this, EventArgs.Empty);

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DeviceInfoPanel)d).Bindings.Update();
}
