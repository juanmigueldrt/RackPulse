using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Crear / editar roseta (ORC-198) con <see cref="IOutletEndpointCommandService"/> y, opcionalmente, cablearla en el
/// mismo paso con <see cref="IConnectionCommandService"/> (patch panel ↔ roseta y roseta ↔ equipo final).
/// Si la roseta se guarda pero un cableado falla, el diálogo sigue abierto en modo edición con el error bloqueante.
/// </summary>
public sealed partial class OutletEditDialog : ContentDialog
{
    private readonly IOutletEndpointCommandService _outlets;
    private readonly IConnectionCommandService _connections;
    private readonly IRackQueryService _query;
    private readonly List<TopologyIssue> _warnings = new();
    private OutletId? _outletId;
    private bool _panelWired;
    private bool _endpointWired;

    public OutletEditDialog(
        IOutletEndpointCommandService outlets,
        IConnectionCommandService connections,
        IRackQueryService query,
        WallOutletDto? existing,
        ElementTheme theme)
    {
        _outlets = outlets ?? throw new ArgumentNullException(nameof(outlets));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _query = query ?? throw new ArgumentNullException(nameof(query));
        InitializeComponent();
        RequestedTheme = theme;

        if (existing is not null)
        {
            _outletId = existing.Id;
            Title = "Editar roseta";
            SubtitleText.Text = $"{existing.Code} · {existing.Location}";
            CodeBox.Text = existing.Code;
            var parts = (existing.Location ?? string.Empty).Split(RackEditDialog.LocationSeparator, 2, StringSplitOptions.TrimEntries);
            FloorBox.Text = parts.Length > 0 ? parts[0] : string.Empty;
            RoomBox.Text = parts.Length > 1 ? parts[1] : string.Empty;
            _panelWired = existing.PatchPanelName is not null;
            _endpointWired = !string.IsNullOrWhiteSpace(existing.EndpointName);
        }
    }

    /// <summary>Resultado del guardado de la roseta, o nulo si se canceló.</summary>
    public CommandResult<WallOutletDto>? Result { get; private set; }

    /// <summary>Avisos no bloqueantes de los cableados hechos en el mismo paso.</summary>
    public IReadOnlyList<TopologyIssue> ExtraWarnings => _warnings;

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        try
        {
            var catalog = await WiringCatalog.LoadAsync(_query).ConfigureAwait(true);
            FillCombo(PanelPortCombo, catalog.PatchPanelPortTargets(), _panelWired ? "Ya cableada a un patch panel" : "Sin cablear");
            FillCombo(EndpointCombo, catalog.EndpointTargets(), _endpointWired ? "Ya tiene equipo final" : "Sin equipo final");
        }
        catch (Exception ex)
        {
            CommandFeedback.ShowError(ErrorBar, "No se pudo cargar el inventario: " + ex.Message);
        }
    }

    private static void FillCombo(ComboBox combo, IEnumerable<WiringTarget> targets, string placeholder)
    {
        combo.Items.Clear();
        combo.Items.Add(new ComboBoxItem { Content = "— " + placeholder, Tag = null });
        foreach (var t in targets)
        {
            combo.Items.Add(new ComboBoxItem { Content = t.ToString(), Tag = t });
        }

        combo.SelectedIndex = 0;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var code = CodeBox.Text.Trim();
        if (code.Length == 0 || FloorBox.Text.Trim().Length == 0)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "El código y la planta son obligatorios.");
            return;
        }

        var draft = new OutletDraft(
            code,
            RackEditDialog.ComposeLocation(FloorBox.Text, RoomBox.Text),
            string.IsNullOrWhiteSpace(LabelBox.Text) ? null : LabelBox.Text.Trim(),
            string.IsNullOrWhiteSpace(WorkstationBox.Text) ? null : WorkstationBox.Text.Trim());

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var saved = _outletId is OutletId id
                ? await _outlets.UpdateOutletAsync(id, draft).ConfigureAwait(true)
                : await _outlets.CreateOutletAsync(draft).ConfigureAwait(true);
            if (saved.Failed || saved.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, saved);
                return;
            }

            Result = saved;
            _outletId = saved.Value.Id;
            Title = "Editar roseta";

            if ((PanelPortCombo.SelectedItem as ComboBoxItem)?.Tag is WiringTarget panel)
            {
                var wired = await _connections.ConnectPatchPanelToOutletAsync(new PortId(panel.Node.Id), saved.Value.Id).ConfigureAwait(true);
                if (wired.Failed)
                {
                    args.Cancel = true;
                    CommandFeedback.ShowError(ErrorBar, "Roseta guardada, pero el cableado con el patch panel no es válido:" + Environment.NewLine + CommandFeedback.FormatErrors(wired));
                    return;
                }

                _warnings.AddRange(wired.Warnings);
                PanelPortCombo.SelectedIndex = 0;
            }

            if ((EndpointCombo.SelectedItem as ComboBoxItem)?.Tag is WiringTarget endpoint)
            {
                var wired = await _connections.ConnectOutletToEndpointAsync(saved.Value.Id, new EndpointId(endpoint.Node.Id)).ConfigureAwait(true);
                if (wired.Failed)
                {
                    args.Cancel = true;
                    CommandFeedback.ShowError(ErrorBar, "Roseta guardada, pero la conexión con el equipo final no es válida:" + Environment.NewLine + CommandFeedback.FormatErrors(wired));
                    return;
                }

                _warnings.AddRange(wired.Warnings);
                EndpointCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
