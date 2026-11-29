using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Crear / editar rack (ORC-198) con <see cref="IRackCommandService"/>. Los errores bloqueantes se muestran dentro del
/// diálogo (no se cierra); con éxito queda en <see cref="Result"/> para que la página muestre los avisos.
/// El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class RackEditDialog : ContentDialog
{
    /// <summary>Separador entre local, planta y sala dentro de <c>Location</c>.</summary>
    public const string LocationSeparator = " · ";

    private static readonly int[] StandardHeights = { 42, 24, 12 };

    private readonly IRackCommandService _commands;
    private readonly RackId? _rackId;

    /// <param name="commands">Servicio de comandos de racks.</param>
    /// <param name="existing">Rack a editar (nombre, ubicación y altura), o nulo para crear.</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public RackEditDialog(IRackCommandService commands, (RackId Id, string Name, string Location, int HeightU)? existing, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        InitializeComponent();
        RequestedTheme = theme;

        var heights = StandardHeights.ToList();
        if (existing is { } e && !heights.Contains(e.HeightU))
        {
            heights.Add(e.HeightU);
            heights.Sort((a, b) => b.CompareTo(a));
        }

        foreach (var h in heights)
        {
            HeightCombo.Items.Add(new ComboBoxItem { Content = $"{h}U", Tag = h });
        }

        if (existing is { } rack)
        {
            _rackId = rack.Id;
            Title = "Editar rack";
            SubtitleText.Text = $"{rack.Name} · {rack.HeightU}U";
            NameBox.Text = rack.Name;
            var parts = (rack.Location ?? string.Empty).Split(LocationSeparator, 3, StringSplitOptions.TrimEntries);
            SiteBox.Text = parts.Length > 0 ? parts[0] : string.Empty;
            FloorBox.Text = parts.Length > 1 ? parts[1] : string.Empty;
            RoomBox.Text = parts.Length > 2 ? parts[2] : string.Empty;
            HeightCombo.SelectedIndex = heights.IndexOf(rack.HeightU);
        }
        else
        {
            HeightCombo.SelectedIndex = 0;
        }
    }

    /// <summary>Resultado del comando que tuvo éxito, o nulo si se canceló.</summary>
    public CommandResult<RackSummaryDto>? Result { get; private set; }

    /// <summary>Compone la ubicación «Local · Planta · Sala» omitiendo las partes vacías.</summary>
    public static string ComposeLocation(params string?[] parts) =>
        string.Join(LocationSeparator, parts.Select(p => p?.Trim()).Where(p => !string.IsNullOrEmpty(p)));

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        var location = ComposeLocation(SiteBox.Text, FloorBox.Text, RoomBox.Text);
        var height = (HeightCombo.SelectedItem as ComboBoxItem)?.Tag is int h ? h : 0;
        if (name.Length == 0 || SiteBox.Text.Trim().Length == 0 || height <= 0)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "El nombre, el local y la altura son obligatorios.");
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = _rackId is RackId id
                ? await _commands.UpdateRackAsync(new UpdateRackCommand(id, name, location, height)).ConfigureAwait(true)
                : await _commands.CreateRackAsync(new CreateRackCommand(name, location, height)).ConfigureAwait(true);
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
