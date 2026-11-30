using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Crear / editar equipo final (ORC-198) con <see cref="IOutletEndpointCommandService"/>: nombre, tipo, IP, MAC,
/// usuario / puesto, PoE (consumo) y roseta. Los duplicados de IP / MAC y el PoE vuelven como avisos no bloqueantes en
/// <see cref="Result"/>; los errores (nombre duplicado, roseta ocupada…) se muestran aquí sin cerrar.
/// </summary>
public sealed partial class EndpointEditDialog : ContentDialog
{
    private const string Keep = "keep";
    private const string Disconnect = "disconnect";

    // ORC-236: los 13 tipos del catálogo único, en su orden de presentación.
    private static readonly EndpointKind[] KindsInOrder =
        RackPulse.Contracts.Catalogs.EndpointKindCatalog.All.Select(i => i.Kind).ToArray();

    private readonly IOutletEndpointCommandService _commands;
    private readonly IRackQueryService _query;
    private readonly EndpointDeviceDto? _existing;

    public EndpointEditDialog(IOutletEndpointCommandService commands, IRackQueryService query, EndpointDeviceDto? existing, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _existing = existing;
        InitializeComponent();
        RequestedTheme = theme;

        foreach (var kind in KindsInOrder)
        {
            KindCombo.Items.Add(new ComboBoxItem { Content = WiringCatalog.EndpointKindLabel(kind), Tag = kind });
        }

        KindCombo.SelectedIndex = 0;
        PoeDrawBox.IsEnabled = false;

        if (existing is not null)
        {
            Title = "Editar equipo final";
            SubtitleText.Text = $"{existing.Name} · {WiringCatalog.EndpointKindLabel(existing.Kind)}"
                + (string.IsNullOrWhiteSpace(existing.OutletCode) ? " · sin roseta" : $" · roseta {existing.OutletCode}");
            NameBox.Text = existing.Name;
            KindCombo.SelectedIndex = Array.IndexOf(KindsInOrder, existing.Kind) is var i and >= 0 ? i : 0;
            IpBox.Text = existing.Ip ?? string.Empty;
            MacBox.Text = existing.Mac ?? string.Empty;
            var parts = (existing.AssignedTo ?? string.Empty).Split(RackEditDialog.LocationSeparator, 2, StringSplitOptions.TrimEntries);
            UserBox.Text = parts.Length > 0 ? parts[0] : string.Empty;
            WorkstationBox.Text = parts.Length > 1 ? parts[1] : string.Empty;
            PoeToggle.IsOn = RackPulse.Contracts.Catalogs.EndpointKindCatalog.Get(existing.Kind).DefaultPoe;
        }
        else
        {
            PoeToggle.IsOn = RackPulse.Contracts.Catalogs.EndpointKindCatalog.Get(KindsInOrder[0]).DefaultPoe;
        }

        // ORC-236: en el alta, el PoE por defecto sigue al tipo elegido (AP, cámara, altavoz IP y teléfono VoIP: sí).
        KindCombo.SelectionChanged += OnKindChanged;
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_existing is not null || (KindCombo.SelectedItem as ComboBoxItem)?.Tag is not EndpointKind kind)
        {
            return;
        }

        PoeToggle.IsOn = RackPulse.Contracts.Catalogs.EndpointKindCatalog.Get(kind).DefaultPoe;
        PoeDrawBox.IsEnabled = PoeToggle.IsOn;
    }

    /// <summary>Resultado del comando que tuvo éxito, o nulo si se canceló.</summary>
    public CommandResult<EndpointDeviceDto>? Result { get; private set; }

    /// <summary>Preselecciona una roseta al abrir (acción «Conectar a roseta»).</summary>
    public OutletId? PreselectOutletId { get; set; }

    private void OnPoeToggled(object sender, RoutedEventArgs e) => PoeDrawBox.IsEnabled = PoeToggle.IsOn;

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        PoeDrawBox.IsEnabled = PoeToggle.IsOn;
        try
        {
            var outlets = await _query.GetWallOutletsAsync().ConfigureAwait(true);
            OutletCombo.Items.Clear();
            var hasOutlet = !string.IsNullOrWhiteSpace(_existing?.OutletCode);
            OutletCombo.Items.Add(new ComboBoxItem
            {
                Content = _existing is null ? "— Sin roseta" : hasOutlet ? $"— Mantener roseta {_existing.OutletCode}" : "— Sin roseta",
                Tag = Keep,
            });
            if (hasOutlet)
            {
                OutletCombo.Items.Add(new ComboBoxItem { Content = "— Desconectar de la roseta", Tag = Disconnect });
            }

            foreach (var o in outlets.OrderBy(o => o.Code, StringComparer.CurrentCultureIgnoreCase))
            {
                var occupancy = string.IsNullOrWhiteSpace(o.EndpointName) ? "libre" : $"ocupada · {o.EndpointName}";
                var item = new ComboBoxItem
                {
                    Content = string.Create(CultureInfo.CurrentCulture, $"{o.Code}  ·  {o.Location}  ·  {occupancy}"),
                    Tag = o.Id,
                };
                OutletCombo.Items.Add(item);
                if (PreselectOutletId is OutletId pre && pre == o.Id)
                {
                    OutletCombo.SelectedItem = item;
                }
            }

            if (OutletCombo.SelectedIndex < 0)
            {
                OutletCombo.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.ShowError(ErrorBar, "No se pudieron cargar las rosetas: " + ex.Message);
        }
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "El nombre es obligatorio.");
            return;
        }

        var kind = (KindCombo.SelectedItem as ComboBoxItem)?.Tag is EndpointKind k ? k : EndpointKind.Other;
        var assigned = RackEditDialog.ComposeLocation(UserBox.Text, WorkstationBox.Text);
        double? poe = PoeToggle.IsOn ? (double.IsNaN(PoeDrawBox.Value) ? 0 : PoeDrawBox.Value) : null;
        var draft = new EndpointDraft(name, kind, NullIfEmpty(IpBox.Text), NullIfEmpty(MacBox.Text), NullIfEmpty(assigned), poe);
        var outletTag = (OutletCombo.SelectedItem as ComboBoxItem)?.Tag;

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            CommandResult<EndpointDeviceDto> result;
            if (_existing is null)
            {
                result = await _commands.CreateEndpointAsync(draft, outletTag is OutletId oid ? oid : null).ConfigureAwait(true);
            }
            else
            {
                var (change, outlet) = outletTag switch
                {
                    OutletId id => (EndpointOutletChange.Connect, (OutletId?)id),
                    Disconnect => (EndpointOutletChange.Disconnect, null),
                    _ => (EndpointOutletChange.Keep, null),
                };
                result = await _commands.UpdateEndpointAsync(_existing.Id, draft, change, outlet).ConfigureAwait(true);
            }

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
