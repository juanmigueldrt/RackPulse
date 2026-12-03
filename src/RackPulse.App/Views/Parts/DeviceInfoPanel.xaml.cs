using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels;
using RackPulse.Contracts.Dtos;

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

    /// <summary>El usuario pulsa «Mover a otro rack / U» (ORC-255).</summary>
    public event EventHandler? MoveDeviceRequested;

    /// <summary>El usuario exporta el equipo: <c>true</c> = JSON, <c>false</c> = CSV (ORC-255).</summary>
    public event EventHandler<bool>? ExportDeviceRequested;

    /// <summary>Responsable efectivo del equipo (P3 · ORC-228), o «Sin responsable».</summary>
    /// <param name="device">Equipo seleccionado.</param>
    /// <returns>Texto.</returns>
    public static string ResponsibleText(RackDeviceDto? device)
        => device is null ? string.Empty
            : string.IsNullOrWhiteSpace(device.EffectiveResponsiblePerson) ? "Sin responsable" : device.EffectiveResponsiblePerson.Trim();

    /// <summary>Marca « (heredado de planta)» si el responsable efectivo viene de la planta del rack (P3 · ORC-228).</summary>
    /// <param name="device">Equipo seleccionado.</param>
    /// <returns>Marca o vacío.</returns>
    public static string ResponsibleInheritedMark(RackDeviceDto? device)
        => device is { IsResponsibleInherited: true } ? " (heredado de planta)" : string.Empty;

    /// <summary>Texto completo para el tooltip y la accesibilidad (P3 · ORC-228).</summary>
    /// <param name="device">Equipo seleccionado.</param>
    /// <returns>Texto.</returns>
    public static string ResponsibleToolTip(RackDeviceDto? device)
        => device is null ? string.Empty : $"Responsable: {ResponsibleText(device)}{ResponsibleInheritedMark(device)}";

    private void MoveDeviceButton_Click(object sender, RoutedEventArgs e) => MoveDeviceRequested?.Invoke(this, EventArgs.Empty);

    private void ExportDeviceJson_Click(object sender, RoutedEventArgs e) => ExportDeviceRequested?.Invoke(this, true);

    private void ExportDeviceCsv_Click(object sender, RoutedEventArgs e) => ExportDeviceRequested?.Invoke(this, false);

    private void EditDeviceButton_Click(object sender, RoutedEventArgs e) => EditDeviceRequested?.Invoke(this, EventArgs.Empty);

    private void DeleteDeviceButton_Click(object sender, RoutedEventArgs e) => DeleteDeviceRequested?.Invoke(this, EventArgs.Empty);

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DeviceInfoPanel)d).Bindings.Update();
}
