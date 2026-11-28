using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Billing;

namespace RackPulse.App.Controls.Billing;

/// <summary>
/// Panel lateral con la ficha completa de un cliente (ORC-191, D31 / L31): contacto, CIF/NIF
/// enmascarado, local asignado, notas de trato especial editables, suscripciones y facturas.
/// Lee y escribe el estado de <see cref="BillingViewModel"/>; no captura datos de pago.
/// </summary>
public sealed partial class CustomerCardPanel : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(BillingViewModel),
        typeof(CustomerCardPanel),
        new PropertyMetadata(null, OnViewModelChanged));

    public CustomerCardPanel()
    {
        InitializeComponent();
    }

    /// <summary>Estado de la pantalla de pagos que alimenta la ficha.</summary>
    public BillingViewModel? ViewModel
    {
        get => (BillingViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((CustomerCardPanel)d).Bindings.Update();
    }
}
