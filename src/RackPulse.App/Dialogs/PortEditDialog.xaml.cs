using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Edición compacta de un puerto (ORC-198): etiqueta, VLAN, velocidad, PoE y estado (<c>LinkUp</c> / <c>LinkDown</c> /
/// <c>Disabled</c>) con <see cref="IRackCommandService.UpdatePortAsync"/>. Los avisos PoE vuelven en <see cref="Result"/>.
/// </summary>
public sealed partial class PortEditDialog : ContentDialog
{
    private readonly IRackCommandService _commands;
    private readonly PortDto _port;

    /// <param name="commands">Servicio de comandos de racks.</param>
    /// <param name="device">Equipo al que pertenece el puerto.</param>
    /// <param name="port">Puerto a editar.</param>
    /// <param name="theme">Tema real de la página.</param>
    public PortEditDialog(IRackCommandService commands, RackDeviceDto device, PortDto port, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _port = port ?? throw new ArgumentNullException(nameof(port));
        ArgumentNullException.ThrowIfNull(device);
        InitializeComponent();
        RequestedTheme = theme;

        var medium = port.Medium == PortMedium.SfpPlus ? "SFP+" : "RJ-45";
        SubtitleText.Text = $"{device.Name} · puerto {port.Number} · {medium}";
        VlanBox.Text = port.VlanLabel ?? string.Empty;
        SpeedCombo.Text = port.SpeedLabel ?? string.Empty;
        PoeToggle.IsOn = port.PoE;

        StateCombo.Items.Add(new ComboBoxItem { Content = "Automático (según cableado)", Tag = null });
        StateCombo.Items.Add(new ComboBoxItem { Content = "Enlace activo (LinkUp)", Tag = PortLinkState.Up });
        StateCombo.Items.Add(new ComboBoxItem { Content = "Enlace caído (LinkDown)", Tag = PortLinkState.Down });
        StateCombo.Items.Add(new ComboBoxItem { Content = "Deshabilitado", Tag = PortLinkState.Disabled });
        StateCombo.SelectedIndex = port.State switch
        {
            PortLinkState.Disabled => 3,
            PortLinkState.Down => 2,
            _ => 0,
        };
    }

    /// <summary>Resultado del comando que tuvo éxito, o nulo si se canceló.</summary>
    public CommandResult<PortDto>? Result { get; private set; }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var state = (StateCombo.SelectedItem as ComboBoxItem)?.Tag as PortLinkState?;
        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.UpdatePortAsync(new UpdatePortCommand(
                _port.Id,
                NullIfEmpty(LabelBox.Text),
                NullIfEmpty(VlanBox.Text),
                PoeToggle.IsOn,
                NullIfEmpty(SpeedCombo.Text),
                state)).ConfigureAwait(true);
            if (result.Failed)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Result = result;
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
