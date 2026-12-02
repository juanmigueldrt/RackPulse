using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Diálogo de calibración de escala (P1 · ORC-208), estilo UniFi: muestra la distancia medida en el plano (px), pide la
/// distancia real (m, &gt; 0) y previsualiza en vivo la nueva escala frente a la actual. Aceptar deja el resultado en
/// <see cref="NewPxPerMeter"/>; el botón secundario «Medir de nuevo» devuelve <see cref="ContentDialogResult.Secondary"/>.
/// </summary>
public sealed partial class ScaleCalibrationDialog : ContentDialog
{
    private readonly double _distancePx;
    private readonly double _currentPxPerMeter;
    private readonly NumberBox _metersBox;
    private readonly TextBlock _preview;
    private readonly TextBlock _error;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="distancePx">Distancia medida (px del plano).</param>
    /// <param name="currentPxPerMeter">Escala actual.</param>
    /// <param name="theme">Tema de la página.</param>
    public ScaleCalibrationDialog(double distancePx, double currentPxPerMeter, ElementTheme theme)
    {
        _distancePx = distancePx;
        _currentPxPerMeter = currentPxPerMeter;
        var resources = Application.Current.Resources;
        RequestedTheme = theme;
        Title = "Calibrar escala";
        PrimaryButtonText = "Aplicar escala";
        SecondaryButtonText = "Medir de nuevo";
        CloseButtonText = "Cancelar";
        DefaultButton = ContentDialogButton.Primary;
        PrimaryButtonStyle = (Style)resources["RpPrimaryButtonStyle"];
        SecondaryButtonStyle = (Style)resources["RpSubtleButtonStyle"];
        CloseButtonStyle = (Style)resources["RpSubtleButtonStyle"];
        Background = (Brush)resources["DsBgSolidBaseBrush"];

        var mono = (Style)resources["RpMonoTextStyle"];
        var caption = (Style)resources["RpCaptionTextStyle"];
        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };

        panel.Children.Add(new TextBlock { Style = caption, Text = "DISTANCIA MEDIDA EN EL PLANO", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Style = mono,
            FontSize = 18,
            Text = string.Create(CultureInfo.CurrentCulture, $"{distancePx:0.0} px"),
        });

        _metersBox = new NumberBox
        {
            Header = "Distancia real (metros)",
            PlaceholderText = "p. ej. 5,0",
            Minimum = 0,
            SmallChange = 0.1,
            LargeChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            AcceptsExpression = false,
            NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter
            {
                FractionDigits = 2,
                IntegerDigits = 1,
                NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder { Increment = 0.01 },
            },
        };
        if (currentPxPerMeter > 0)
        {
            _metersBox.Value = Math.Round(distancePx / currentPxPerMeter, 2);
        }

        _metersBox.ValueChanged += (_, _) => Refresh();
        panel.Children.Add(_metersBox);

        _preview = new TextBlock { Style = mono, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)resources["RpAccentBrush"] };
        panel.Children.Add(_preview);
        panel.Children.Add(new TextBlock
        {
            Style = caption,
            TextWrapping = TextWrapping.Wrap,
            Text = currentPxPerMeter > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Escala actual: {currentPxPerMeter:0.00} px/m")
                : "Escala actual: sin calibrar",
        });

        _error = new TextBlock
        {
            Style = caption,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)resources["RpLinkDownBrush"],
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(_error);
        Content = panel;

        Opened += (_, _) => _metersBox.Focus(FocusState.Programmatic);
        PrimaryButtonClick += OnPrimaryButtonClick;
        Refresh();
    }

    /// <summary>Escala resultante (px/m), solo tras aceptar.</summary>
    public double? NewPxPerMeter { get; private set; }

    /// <summary>Escala que daría <paramref name="meters"/> para <paramref name="distancePx"/>, o nulo si no es válida.</summary>
    /// <param name="distancePx">Distancia medida.</param>
    /// <param name="meters">Distancia real.</param>
    /// <returns>px/m.</returns>
    public static double? ComputePxPerMeter(double distancePx, double meters)
        => distancePx > 0 && meters > 0 && !double.IsNaN(meters) && !double.IsInfinity(meters) ? distancePx / meters : null;

    private double? Candidate => ComputePxPerMeter(_distancePx, _metersBox.Value);

    private void Refresh()
    {
        if (Candidate is { } scale)
        {
            var delta = _currentPxPerMeter > 0 ? (scale - _currentPxPerMeter) / _currentPxPerMeter * 100 : 0;
            _preview.Text = _currentPxPerMeter > 0
                ? string.Create(CultureInfo.CurrentCulture, $"Nueva escala: {scale:0.00} px/m ({delta:+0.0;-0.0;0.0} %)")
                : string.Create(CultureInfo.CurrentCulture, $"Nueva escala: {scale:0.00} px/m");
            _error.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = true;
        }
        else
        {
            _preview.Text = "Nueva escala: —";
            _error.Text = "La distancia real debe ser mayor que 0 m.";
            _error.Visibility = double.IsNaN(_metersBox.Value) ? Visibility.Collapsed : Visibility.Visible;
            IsPrimaryButtonEnabled = false;
        }
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (Candidate is not { } scale)
        {
            args.Cancel = true;
            Refresh();
            return;
        }

        NewPxPerMeter = scale;
    }
}
