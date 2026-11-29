using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Alta / edición / movimiento de un equipo de rack (ORC-198) con <see cref="IRackCommandService"/>.
/// <list type="bullet">
/// <item>Alta: <c>CreateDeviceAsync</c> (posición U, altura, tipo, plantilla o perfil de puertos, PoE).</item>
/// <item>Edición: si solo cambia la posición o el rack, <c>MoveDeviceAsync</c>; si no, <c>UpdateDeviceAsync</c>.</item>
/// </list>
/// El solape de U o salirse de la altura del rack son errores bloqueantes de <c>ITopologyValidationService</c>:
/// se muestran en la InfoBar roja y el diálogo no se cierra.
/// </summary>
public sealed partial class DeviceEditDialog : ContentDialog
{
    private static readonly (DeviceKind Kind, string Label)[] Kinds =
    {
        (DeviceKind.Switch, "Switch"),
        (DeviceKind.Router, "Router"),
        (DeviceKind.PatchPanel, "Patch panel"),
        (DeviceKind.Server, "Servidor"),
        (DeviceKind.Ups, "SAI / UPS"),
        (DeviceKind.Firewall, "Firewall"),
        (DeviceKind.Accessory, "Accesorio"),
    };

    private static readonly (DevicePortProfile Profile, string Label)[] Profiles =
    {
        (DevicePortProfile.Auto, "Automático según el tipo"),
        (DevicePortProfile.Switch24, "Switch 24 puertos"),
        (DevicePortProfile.Switch48, "Switch 48 puertos"),
        (DevicePortProfile.PatchPanel24, "Patch panel 24"),
        (DevicePortProfile.PatchPanel48, "Patch panel 48"),
        (DevicePortProfile.Router, "Router"),
        (DevicePortProfile.Firewall, "Firewall"),
        (DevicePortProfile.Server, "Servidor"),
        (DevicePortProfile.Ups, "SAI / UPS"),
        (DevicePortProfile.None, "Sin puertos"),
    };

    private readonly IRackCommandService _commands;
    private readonly IDeviceLibraryService? _library;
    private readonly RackDeviceDto? _existing;
    private readonly RackId _currentRackId;
    private bool _templatesLoaded;

    /// <param name="commands">Servicio de comandos de racks.</param>
    /// <param name="library">Biblioteca de plantillas (opcional, solo para el alta).</param>
    /// <param name="racks">Racks disponibles (destino del alta o del movimiento).</param>
    /// <param name="currentRack">Rack en el que se abre el diálogo.</param>
    /// <param name="existing">Equipo a editar / mover, o nulo para el alta.</param>
    /// <param name="theme">Tema real de la página.</param>
    public DeviceEditDialog(
        IRackCommandService commands,
        IDeviceLibraryService? library,
        IReadOnlyList<RackSummaryDto> racks,
        RackDetailDto currentRack,
        RackDeviceDto? existing,
        ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        ArgumentNullException.ThrowIfNull(currentRack);
        _library = library;
        _existing = existing;
        _currentRackId = currentRack.Id;
        InitializeComponent();
        RequestedTheme = theme;

        foreach (var (kind, label) in Kinds)
        {
            KindCombo.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
        }

        foreach (var (profile, label) in Profiles)
        {
            ProfileCombo.Items.Add(new ComboBoxItem { Content = label, Tag = profile });
        }

        ProfileCombo.Items.Add(new ComboBoxItem { Content = "Personalizado (RJ-45 / SFP+)", Tag = null });

        var rackList = racks?.ToList() ?? new List<RackSummaryDto>();
        if (rackList.All(r => r.Id != currentRack.Id))
        {
            rackList.Insert(0, new RackSummaryDto(currentRack.Id, currentRack.Name, currentRack.Location, currentRack.HeightU, currentRack.Devices.Count, 0, 0));
        }

        foreach (var rack in rackList)
        {
            var item = new ComboBoxItem { Content = $"{rack.Name} · {rack.HeightU}U", Tag = rack.Id };
            RackCombo.Items.Add(item);
            if (rack.Id == currentRack.Id)
            {
                RackCombo.SelectedItem = item;
            }
        }

        StartUBox.Maximum = Math.Max(1, rackList.Max(r => r.HeightU));

        if (existing is not null)
        {
            Title = "Editar / mover equipo";
            SubtitleText.Text = $"{existing.Name} · {CommandFeedback.DeviceKindLabel(existing.Kind)} · U{existing.PositionU} · {existing.HeightU}U · {existing.Ports.Count} puertos";
            NameBox.Text = existing.Name;
            ModelBox.Text = existing.Model;
            var inventory = existing.Inventory ?? DeviceInventoryDto.Empty;
            ManufacturerBox.Text = inventory.Manufacturer;
            SerialBox.Text = inventory.SerialNumber ?? string.Empty;
            PurchaseDatePicker.Date = ToPickerDate(inventory.PurchaseDate);
            CommissionDatePicker.Date = ToPickerDate(inventory.CommissionDate);
            SelectKind(existing.Kind);
            KindCombo.IsEnabled = false;
            StartUBox.Value = existing.PositionU;
            HeightUBox.Value = existing.HeightU;
            PoeToggle.IsOn = existing.Ports.Any(p => p.PoE);
            TemplatePanel.Visibility = Visibility.Collapsed;
            PortsSection.Visibility = Visibility.Collapsed;
            PortsPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            SubtitleText.Text = $"Alta en {currentRack.Name} ({currentRack.HeightU}U). El solape de U se valida al guardar.";
            SelectKind(DeviceKind.Switch);
            HeightUBox.Value = 1;
            StartUBox.Value = SuggestFreeU(currentRack, 1);
            ProfileCombo.SelectedIndex = 0;
        }

        UpdatePoeState();
    }

    /// <summary>Resultado del comando que tuvo éxito (alta, edición o movimiento), o nulo si se canceló.</summary>
    public CommandResult<RackDeviceDto>? Result { get; private set; }

    /// <summary>Primera U libre (desde abajo) donde cabe un equipo de <paramref name="heightU"/> unidades.</summary>
    public static int SuggestFreeU(RackDetailDto rack, int heightU)
    {
        var occupied = new HashSet<int>();
        foreach (var d in rack.Devices)
        {
            for (var u = d.PositionU; u < d.PositionU + d.HeightU; u++)
            {
                occupied.Add(u);
            }
        }

        for (var start = 1; start + heightU - 1 <= rack.HeightU; start++)
        {
            var fits = true;
            for (var u = start; u < start + heightU; u++)
            {
                if (occupied.Contains(u))
                {
                    fits = false;
                    break;
                }
            }

            if (fits)
            {
                return start;
            }
        }

        return 1;
    }

    private DeviceKind SelectedKind => (KindCombo.SelectedItem as ComboBoxItem)?.Tag is DeviceKind k ? k : DeviceKind.Switch;

    private void SelectKind(DeviceKind kind)
    {
        foreach (var item in KindCombo.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is DeviceKind k && k == kind)
            {
                KindCombo.SelectedItem = item;
                return;
            }
        }
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (_existing is not null || _library is null || _templatesLoaded)
        {
            return;
        }

        _templatesLoaded = true;
        try
        {
            var templates = await _library.GetTemplatesAsync().ConfigureAwait(true);
            TemplateCombo.Items.Add(new ComboBoxItem { Content = "Sin plantilla", Tag = null });
            foreach (var t in templates.OrderBy(t => t.Vendor).ThenBy(t => t.Model))
            {
                TemplateCombo.Items.Add(new ComboBoxItem
                {
                    Content = $"{t.Vendor} {t.Model} · {CommandFeedback.DeviceKindLabel(t.Kind)} · {t.HeightU}U · {t.Ports.Count} puertos",
                    Tag = t,
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DeviceEditDialog: no se pudieron cargar las plantillas: {ex.Message}");
            TemplatePanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTemplateChanged(object sender, SelectionChangedEventArgs e)
    {
        var template = (TemplateCombo.SelectedItem as ComboBoxItem)?.Tag as DeviceTemplateDto;
        var usesTemplate = template is not null;
        ProfileCombo.IsEnabled = !usesTemplate;
        Rj45Box.IsEnabled = !usesTemplate && IsCustomProfile;
        SfpBox.IsEnabled = !usesTemplate && IsCustomProfile;
        if (template is null)
        {
            KindCombo.IsEnabled = true;
            return;
        }

        SelectKind(template.Kind);
        KindCombo.IsEnabled = false;
        ManufacturerBox.Text = template.Vendor;
        ModelBox.Text = template.Model;
        HeightUBox.Value = Math.Max(1, template.HeightU);
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            NameBox.Text = template.Model;
        }
    }

    private bool IsCustomProfile => ProfileCombo.SelectedItem is ComboBoxItem { Tag: null };

    private void OnProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        var custom = IsCustomProfile;
        Rj45Box.IsEnabled = custom;
        SfpBox.IsEnabled = custom;
        if (custom && double.IsNaN(Rj45Box.Value))
        {
            Rj45Box.Value = 24;
            SfpBox.Value = 2;
        }
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs e) => UpdatePoeState();

    private void OnPoeToggled(object sender, RoutedEventArgs e) => UpdatePoeState();

    private void UpdatePoeState() => PoeBudgetBox.IsEnabled = PoeToggle.IsOn;

    private static int? ToInt(NumberBox box) => double.IsNaN(box.Value) ? null : (int)Math.Round(box.Value);

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Fecha del selector (fecha local elegida) a <see cref="DateOnly"/>, o nulo si está vacío.</summary>
    private static DateOnly? ToDateOnly(DateTimeOffset? value) =>
        value is { } d ? new DateOnly(d.Year, d.Month, d.Day) : null;

    /// <summary><see cref="DateOnly"/> a la fecha del selector (medianoche local), o nulo.</summary>
    private static DateTimeOffset? ToPickerDate(DateOnly? value) =>
        value is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)) : null;

    private void OnClearDatesClick(object sender, RoutedEventArgs e)
    {
        PurchaseDatePicker.Date = null;
        CommissionDatePicker.Date = null;
    }

    /// <summary>Inventario tal como está en el formulario (fabricante separado del modelo).</summary>
    private DeviceInventoryDto ReadInventory() => new(
        ManufacturerBox.Text.Trim(),
        NullIfEmpty(SerialBox.Text),
        ToDateOnly(PurchaseDatePicker.Date),
        ToDateOnly(CommissionDatePicker.Date));

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        var startU = ToInt(StartUBox);
        var heightU = ToInt(HeightUBox);
        if (name.Length == 0 || startU is null || heightU is null || startU < 1 || heightU < 1)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "El nombre, la U inicial y la altura son obligatorios.");
            return;
        }

        // ORC-211: el fabricante va en Inventory.Manufacturer; el modelo se guarda tal cual, sin concatenarlo.
        var model = ModelBox.Text.Trim();
        var inventory = ReadInventory();
        var targetRack = (RackCombo.SelectedItem as ComboBoxItem)?.Tag is RackId r ? r : _currentRackId;
        var poeBudget = PoeToggle.IsOn ? ToInt(PoeBudgetBox) : null;
        var notes = NullIfEmpty(NotesBox.Text);

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            CommandResult<RackDeviceDto> result;
            if (_existing is null)
            {
                var template = (TemplateCombo.SelectedItem as ComboBoxItem)?.Tag as DeviceTemplateDto;
                var profile = (ProfileCombo.SelectedItem as ComboBoxItem)?.Tag is DevicePortProfile p ? p : DevicePortProfile.Auto;
                var custom = template is null && IsCustomProfile;
                if (template is not null && inventory.Manufacturer.Length == 0)
                {
                    // Sin fabricante escrito: se hereda el de la plantilla de la librería.
                    inventory = inventory with { Manufacturer = template.Vendor };
                }

                result = await _commands.CreateDeviceAsync(new CreateDeviceCommand(
                    targetRack,
                    SelectedKind,
                    startU.Value,
                    heightU.Value,
                    name,
                    NullIfEmpty(model),
                    template?.Id,
                    custom ? DevicePortProfile.Auto : profile,
                    custom ? ToInt(Rj45Box) ?? 0 : null,
                    custom ? ToInt(SfpBox) ?? 0 : null,
                    PoeToggle.IsOn,
                    poeBudget,
                    notes,
                    inventory)).ConfigureAwait(true);
            }
            else
            {
                var onlyMoved = string.Equals(name, _existing.Name, StringComparison.Ordinal)
                    && string.Equals(model, _existing.Model, StringComparison.Ordinal)
                    && inventory == (_existing.Inventory ?? DeviceInventoryDto.Empty)
                    && heightU == _existing.HeightU
                    && poeBudget is null
                    && notes is null;
                var moved = startU != _existing.PositionU || targetRack != _currentRackId;
                if (onlyMoved && moved)
                {
                    result = await _commands.MoveDeviceAsync(
                        _existing.Id,
                        startU.Value,
                        targetRack != _currentRackId ? targetRack : null).ConfigureAwait(true);
                }
                else
                {
                    result = await _commands.UpdateDeviceAsync(new UpdateDeviceCommand(
                        _existing.Id,
                        name,
                        model,
                        startU.Value,
                        heightU.Value,
                        targetRack != _currentRackId ? targetRack : null,
                        poeBudget,
                        notes,
                        inventory)).ConfigureAwait(true);
                }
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
