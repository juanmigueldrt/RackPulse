using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;

namespace RackPulse.App.Dialogs;

/// <summary>Rack destino posible de un equipo.</summary>
/// <param name="Id">Rack.</param>
/// <param name="Label">Texto («Rack · ubicación · nU»).</param>
/// <param name="HeightU">Altura del rack en U.</param>
public sealed record MoveRackOption(RackId Id, string Label, int HeightU);

/// <summary>Operación que ejecuta el diálogo (la de <see cref="IHierarchyMoveService.MoveDeviceToRackAsync"/>).</summary>
/// <param name="rack">Rack destino.</param>
/// <param name="startU">U inicial.</param>
/// <returns>Resultado del servicio.</returns>
public delegate Task<CommandResult<HierarchyMoveResultDto>> MoveDeviceExecutor(RackId rack, int startU);

/// <summary>ORC-255: diálogo para mover un equipo a otro rack y U inicial, con error de colisión en línea.</summary>
public sealed partial class MoveDeviceToRackDialog : ContentDialog
{
    private readonly int _heightU;
    private readonly MoveDeviceExecutor _execute;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="deviceName">Nombre del equipo.</param>
    /// <param name="heightU">Altura del equipo en U.</param>
    /// <param name="racks">Racks de la organización.</param>
    /// <param name="currentRackId">Rack actual (se preselecciona), o nulo.</param>
    /// <param name="execute">Operación.</param>
    /// <param name="theme">Tema de la página.</param>
    public MoveDeviceToRackDialog(string deviceName, int heightU, IReadOnlyList<MoveRackOption> racks, RackId? currentRackId, MoveDeviceExecutor execute, ElementTheme theme)
    {
        _heightU = Math.Max(1, heightU);
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        InitializeComponent();
        RequestedTheme = theme;
        PrimaryButtonText = RackPulse.App.Services.UiText.Get("MoveDevice_Primary", "Mover equipo");
        CloseButtonText = RackPulse.App.Services.UiText.Get("MoveDevice_Close", "Cancelar");
        DeviceText.Text = $"{deviceName} · {_heightU} U";
        RackCombo.ItemsSource = racks;
        RackCombo.SelectedItem = racks.FirstOrDefault(r => currentRackId is { } c && r.Id == c) ?? racks.FirstOrDefault();
    }

    /// <summary>Resultado aplicado, o nulo si se canceló.</summary>
    public HierarchyMoveResultDto? Result { get; private set; }

    private MoveRackOption? SelectedRack => RackCombo.SelectedItem as MoveRackOption;

    private int MaxStart(MoveRackOption rack) => Math.Max(1, rack.HeightU - _heightU + 1);

    private void RackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CommandFeedback.Clear(ErrorBar);
        if (SelectedRack is not { } rack)
        {
            return;
        }

        StartUBox.Maximum = MaxStart(rack);
        if (double.IsNaN(StartUBox.Value) || StartUBox.Value > StartUBox.Maximum)
        {
            StartUBox.Value = 1;
        }

        RangeHint.Text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            RackPulse.App.Services.UiText.Get("MoveDevice_RangeHint", "U inicial entre 1 y {0:0} (el equipo ocupa {1} U; el rack tiene {2} U)."),
            StartUBox.Maximum,
            _heightU,
            rack.HeightU);
    }

    private void StartUBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => CommandFeedback.Clear(ErrorBar);

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        if (SelectedRack is not { } rack)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, RackPulse.App.Services.UiText.Get("MoveDevice_PickRack", "Elige el rack destino."));
            return;
        }

        if (double.IsNaN(StartUBox.Value) || StartUBox.Value < 1 || StartUBox.Value > MaxStart(rack))
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, string.Format(System.Globalization.CultureInfo.CurrentCulture, RackPulse.App.Services.UiText.Get("MoveDevice_StartURange", "La U inicial debe estar entre 1 y {0}."), MaxStart(rack)));
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _execute(rack.Id, (int)Math.Round(StartUBox.Value)).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Result = result.Value;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, ex.Message);
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
