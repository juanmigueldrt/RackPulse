using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.App.Services;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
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
/// P3 · ORC-228: campo «Persona responsable»; vacío = hereda el de la planta del rack (el texto auxiliar muestra cuál).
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
    private readonly string? _floorResponsible;
    private bool _templatesLoaded;
    private bool _profilesLoaded;

    /// <param name="commands">Servicio de comandos de racks.</param>
    /// <param name="library">Biblioteca de plantillas (opcional, solo para el alta).</param>
    /// <param name="racks">Racks disponibles (destino del alta o del movimiento).</param>
    /// <param name="currentRack">Rack en el que se abre el diálogo.</param>
    /// <param name="existing">Equipo a editar / mover, o nulo para el alta.</param>
    /// <param name="theme">Tema real de la página.</param>
    /// <param name="floorResponsible">
    /// Responsable de la planta del rack (P3 · ORC-228), o nulo para deducirlo de los equipos del rack que lo heredan.
    /// </param>
    public DeviceEditDialog(
        IRackCommandService commands,
        IDeviceLibraryService? library,
        IReadOnlyList<RackSummaryDto> racks,
        RackDetailDto currentRack,
        RackDeviceDto? existing,
        ElementTheme theme,
        string? floorResponsible = null)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        ArgumentNullException.ThrowIfNull(currentRack);
        _library = library;
        _existing = existing;
        _currentRackId = currentRack.Id;
        _floorResponsible = ResponsiblePersonResolver.Normalize(floorResponsible) ?? InferFloorResponsible(currentRack);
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
            ResponsibleBox.Text = existing.ResponsiblePerson ?? string.Empty;
            ManagementIpBox.Text = existing.ManagementIp ?? string.Empty;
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
        UpdateResponsibleHint();
        SnmpProfileCombo.Items.Add(new ComboBoxItem { Content = UiText.Get("DeviceEdit_NoSnmpProfile", "DeviceEdit_NoSnmpProfile"), Tag = null });
        SnmpProfileCombo.SelectedIndex = 0;
    }

    /// <summary>Carga los perfiles SNMP de la organización (sin community) y selecciona el del equipo.</summary>
    private async Task LoadSnmpProfilesAsync()
    {
        var service = App.Services.GetService<ISnmpTopologyImportService>();
        if (service is null)
        {
            return;
        }

        try
        {
            var profiles = await service.GetProfilesAsync().ConfigureAwait(true);
            foreach (var p in profiles)
            {
                var item = new ComboBoxItem { Content = p.Name, Tag = p.Id.Value };
                SnmpProfileCombo.Items.Add(item);
                if (_existing?.SnmpProfileId == p.Id.Value)
                {
                    SnmpProfileCombo.SelectedItem = item;
                }
            }

            _profilesLoaded = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            System.Diagnostics.Debug.WriteLine($"DeviceEditDialog: no se pudieron cargar los perfiles SNMP: {ex.GetType().Name}");
        }
    }

    // Si los perfiles no llegaron a cargarse se conserva el del equipo (nunca se quita por un fallo de carga).
    private Guid? SelectedSnmpProfile => !_profilesLoaded ? _existing?.SnmpProfileId : (SnmpProfileCombo.SelectedItem as ComboBoxItem)?.Tag is Guid g ? g : null;

    /// <summary>Resultado del comando que tuvo éxito (alta, edición o movimiento), o nulo si se canceló.</summary>
    public CommandResult<RackDeviceDto>? Result { get; private set; }

    /// <summary>
    /// Responsable de la planta del rack deducido de sus equipos (P3 · ORC-228): todos los equipos de un rack comparten
    /// planta, así que el efectivo de cualquiera que herede es el de la planta. Nulo si ninguno hereda.
    /// </summary>
    /// <param name="rack">Rack.</param>
    /// <returns>Responsable de la planta, o nulo si no se puede deducir.</returns>
    public static string? InferFloorResponsible(RackDetailDto? rack)
        => rack?.Devices.FirstOrDefault(d => d.IsResponsibleInherited)?.EffectiveResponsiblePerson is { } inherited
            ? ResponsiblePersonResolver.Normalize(inherited)
            : null;

    /// <summary>Texto auxiliar del campo «Persona responsable» (P3 · ORC-228).</summary>
    /// <param name="own">Valor escrito.</param>
    /// <param name="floorResponsible">Responsable de la planta, o nulo si no tiene o no se conoce.</param>
    /// <returns>Texto auxiliar.</returns>
    public static string ResponsibleHint(string? own, string? floorResponsible)
    {
        var floor = ResponsiblePersonResolver.Normalize(floorResponsible);
        if (ResponsiblePersonResolver.Normalize(own) is null)
        {
            return floor is null
                ? "Sin responsable (hereda de planta): se usará el de la planta del rack si lo tiene."
                : $"Heredado de planta: {floor}";
        }

        return floor is null
            ? "Responsable propio del equipo. Vacía el campo para heredar el de la planta del rack."
            : $"Responsable propio del equipo. Vacía el campo para volver a heredar el de la planta ({floor}).";
    }

    private void OnResponsibleChanged(object sender, TextChangedEventArgs e) => UpdateResponsibleHint();

    private void UpdateResponsibleHint()
    {
        if (ResponsibleBox is null || ResponsibleHintText is null)
        {
            return;
        }

        ResponsibleBox.PlaceholderText = _floorResponsible is null ? "Sin responsable (hereda de planta)" : $"Heredado de planta: {_floorResponsible}";
        ResponsibleHintText.Text = ResponsibleHint(ResponsibleBox.Text, _floorResponsible);
    }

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
        await TagsPicker.InitializeAsync(RackPulse.Contracts.Tags.TagTargetKind.Device, _existing?.Id.Value).ConfigureAwait(true);
        await LoadSnmpProfilesAsync().ConfigureAwait(true);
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
        if (!TryReadForm(out var form))
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "El nombre, la U inicial y la altura son obligatorios.");
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            // Si el alta/edición ya se confirmó y solo falló el guardado de etiquetas, el reintento no repite el comando.
            var result = Result is { Succeeded: true } done
                ? done
                : _existing is null
                    ? await CreateAsync(form).ConfigureAwait(true)
                    : await UpdateOrMoveAsync(_existing, form).ConfigureAwait(true);

            if (result.Failed)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Result = result;

            // ORC-259: etiquetas del equipo (alta o edición).
            var deviceId = result.Value?.Id.Value ?? _existing?.Id.Value;
            if (deviceId is { } id && await TagsPicker.SaveAsync(id).ConfigureAwait(true) is { Failed: true } tagFailure)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, tagFailure);
                return;
            }
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }

    /// <summary>Valores del formulario ya normalizados (validados los obligatorios).</summary>
    private sealed record DeviceForm(
        string Name,
        int StartU,
        int HeightU,
        string Model,
        DeviceInventoryDto Inventory,
        RackId TargetRack,
        int? PoeBudget,
        string? Notes,
        string Responsible,
        string ManagementIp,
        Guid? SnmpProfile);

    /// <summary>Lee y normaliza el formulario; <c>false</c> si falta el nombre o la U inicial/altura no son válidas.</summary>
    private bool TryReadForm(out DeviceForm form)
    {
        form = null!;
        var name = NameBox.Text.Trim();
        var startU = ToInt(StartUBox);
        var heightU = ToInt(HeightUBox);
        if (name.Length == 0 || startU is null || heightU is null || startU < 1 || heightU < 1)
        {
            return false;
        }

        form = new DeviceForm(
            name,
            startU.Value,
            heightU.Value,
            // ORC-211: el fabricante va en Inventory.Manufacturer; el modelo se guarda tal cual, sin concatenarlo.
            ModelBox.Text.Trim(),
            ReadInventory(),
            (RackCombo.SelectedItem as ComboBoxItem)?.Tag is RackId r ? r : _currentRackId,
            PoeToggle.IsOn ? ToInt(PoeBudgetBox) : null,
            NullIfEmpty(NotesBox.Text),
            // P3 · ORC-228: vacío = sin responsable propio (hereda de la planta del rack).
            ResponsibleBox.Text?.Trim() ?? string.Empty,
            ManagementIpBox.Text?.Trim() ?? string.Empty,
            SelectedSnmpProfile);
        return true;
    }

    /// <summary>Alta: plantilla de librería o perfil de puertos (automático o personalizado).</summary>
    private Task<CommandResult<RackDeviceDto>> CreateAsync(DeviceForm form)
    {
        var template = (TemplateCombo.SelectedItem as ComboBoxItem)?.Tag as DeviceTemplateDto;
        var profile = (ProfileCombo.SelectedItem as ComboBoxItem)?.Tag is DevicePortProfile p ? p : DevicePortProfile.Auto;
        var custom = template is null && IsCustomProfile;
        var inventory = form.Inventory;
        if (template is not null && inventory.Manufacturer.Length == 0)
        {
            // Sin fabricante escrito: se hereda el de la plantilla de la librería.
            inventory = inventory with { Manufacturer = template.Vendor };
        }

        return _commands.CreateDeviceAsync(new CreateDeviceCommand(
            form.TargetRack,
            SelectedKind,
            form.StartU,
            form.HeightU,
            form.Name,
            NullIfEmpty(form.Model),
            template?.Id,
            custom ? DevicePortProfile.Auto : profile,
            custom ? ToInt(Rj45Box) ?? 0 : null,
            custom ? ToInt(SfpBox) ?? 0 : null,
            PoeToggle.IsOn,
            form.PoeBudget,
            form.Notes,
            inventory,
            NullIfEmpty(form.Responsible),
            NullIfEmpty(form.ManagementIp),
            form.SnmpProfile));
    }

    /// <summary>Edición: si solo cambia la posición o el rack, <c>MoveDeviceAsync</c>; si no, <c>UpdateDeviceAsync</c>.</summary>
    private Task<CommandResult<RackDeviceDto>> UpdateOrMoveAsync(RackDeviceDto existing, DeviceForm form)
    {
        var rackChange = form.TargetRack != _currentRackId ? form.TargetRack : (RackId?)null;
        if (IsOnlyMove(existing, form))
        {
            return _commands.MoveDeviceAsync(existing.Id, form.StartU, rackChange);
        }

        return _commands.UpdateDeviceAsync(new UpdateDeviceCommand(
            existing.Id,
            form.Name,
            form.Model,
            form.StartU,
            form.HeightU,
            rackChange,
            form.PoeBudget,
            form.Notes,
            form.Inventory,
            form.Responsible,
            form.ManagementIp,
            form.SnmpProfile,
            form.SnmpProfile is null && existing.SnmpProfileId is not null));
    }

    /// <summary>Nada salvo la posición U o el rack ha cambiado, y alguno de los dos sí.</summary>
    private bool IsOnlyMove(RackDeviceDto existing, DeviceForm form)
    {
        var unchangedOtherwise = string.Equals(form.Name, existing.Name, StringComparison.Ordinal)
            && string.Equals(form.Model, existing.Model, StringComparison.Ordinal)
            && form.Inventory == (existing.Inventory ?? DeviceInventoryDto.Empty)
            && form.HeightU == existing.HeightU
            && form.PoeBudget is null
            && form.Notes is null
            && string.Equals(NullIfEmpty(form.Responsible), NullIfEmpty(existing.ResponsiblePerson), StringComparison.Ordinal)
            && string.Equals(NullIfEmpty(form.ManagementIp), NullIfEmpty(existing.ManagementIp), StringComparison.Ordinal)
            && form.SnmpProfile == existing.SnmpProfileId;
        var moved = form.StartU != existing.PositionU || form.TargetRack != _currentRackId;
        return unchangedOtherwise && moved;
    }
}
