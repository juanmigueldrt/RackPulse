using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Resources;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.Services.CommandPalette;
using RackPulse.App.ViewModels.Resources;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Navigation;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Navigation;
using Windows.ApplicationModel.DataTransfer;
using static RackPulse.App.Controls.Resources.ResourceColumn;
using Vm = RackPulse.App.ViewModels.Resources.ResourcesViewModel;

namespace RackPulse.App.Views.Resources;

/// <summary>
/// P3 · ORC-227: petición de «Mover a otro padre» desde una fila de Recursos (local, planta o sala; nunca la sala
/// <c>DEFAULT</c>). La resuelve <c>HierarchyMovePresenter</c> (ORC-223) al cablearlo en P3-B Integración.
/// </summary>
public sealed class ResourceMoveRequestedEventArgs : EventArgs
{
    /// <summary>Crea la petición.</summary>
    /// <param name="kind">Tipo de movimiento.</param>
    /// <param name="row">Fila (<see cref="SiteDto"/>, <see cref="FloorRowDto"/> o <see cref="RoomRowDto"/>).</param>
    public ResourceMoveRequestedEventArgs(HierarchyMoveKind kind, object row)
    {
        Kind = kind;
        Row = row ?? throw new ArgumentNullException(nameof(row));
    }

    /// <summary>Tipo de movimiento (sala → planta, planta → local, local → organización).</summary>
    public HierarchyMoveKind Kind { get; }

    /// <summary>Fila origen.</summary>
    public object Row { get; }

    /// <summary>Local (si la fila es un local).</summary>
    public SiteDto? Site => Row as SiteDto;

    /// <summary>Planta (si la fila es una planta).</summary>
    public FloorRowDto? Floor => Row as FloorRowDto;

    /// <summary>Sala (si la fila es una sala).</summary>
    public RoomRowDto? Room => Row as RoomRowDto;

    /// <summary>Marcar a verdadero si el manejador ya ha resuelto la petición de forma síncrona.</summary>
    public bool Handled { get; set; }

    /// <summary>Tarea del manejador asíncrono: verdadero si se movió (la página recarga la tabla al terminar).</summary>
    public Task<bool>? Completion { get; set; }
}

/// <summary>
/// Recursos (ORC-189, D19/D20): seis pestañas con contador, búsqueda en vivo y tabla UniFi
/// (<see cref="ResourceTable"/>) cuyas columnas cambian con la pestaña activa.
/// <para>
/// P3 · ORC-227: deja de ser solo lectura — botón «Crear» contextual, exportación CSV/PDF de la vista filtrada
/// (<see cref="ResourceExportUiHelper"/>) y menú de acciones por fila (ir al detalle, editar, mover, copiar enlace,
/// informe PDF, eliminar) con permisos reales (<see cref="PageGate"/>): las acciones de escritura exigen
/// <see cref="Permission.EditRacks"/> sobre la fila y la exportación <see cref="Permission.ImportExport"/>.
/// </para>
/// </summary>
public sealed partial class ResourcesPage : Page
{
    private const string EditAction = "modificar recursos";
    private const string ExportAction = "exportar recursos";

    private readonly PageGate _gate;
    private bool _busy;

    private static readonly IReadOnlyList<ResourceColumn> SiteColumns = new[]
    {
        For<SiteDto>("Nombre", Star(1.4), s => s.Name),
        For<SiteDto>("Dirección", Star(2), s => s.Address),
        For<SiteDto>("Ciudad", Star(1), s => s.City),
        For<SiteDto>("Plantas", Px(70), s => Vm.Num(s.FloorCount), ResourceCellKind.Mono),
        For<SiteDto>("Racks", Px(70), s => Vm.Num(s.RackCount), ResourceCellKind.Mono),
        For<SiteDto>("Rosetas", Px(70), s => Vm.Num(s.OutletCount), ResourceCellKind.Mono),
        For<SiteDto>("Estado", Px(130), s => s.Status, ResourceCellKind.Badge, SiteTone),
    };

    private static readonly IReadOnlyList<ResourceColumn> FloorColumns = new[]
    {
        For<FloorRowDto>("Local", Star(1.3), f => f.SiteName),
        For<FloorRowDto>("Planta", Star(1.5), f => f.Name),
        For<FloorRowDto>("Nivel", Px(70), f => Vm.Num(f.Level), ResourceCellKind.Mono),
        For<FloorRowDto>("Dimensiones", Px(120), f => Vm.AreaText(f.AreaM2), ResourceCellKind.Mono),
        For<FloorRowDto>("Habitaciones", Px(110), f => Vm.Num(f.RoomCount), ResourceCellKind.Mono),
        For<FloorRowDto>("Racks", Px(70), f => Vm.Num(f.RackCount), ResourceCellKind.Mono),
    };

    private static readonly IReadOnlyList<ResourceColumn> RoomColumns = new[]
    {
        For<RoomRowDto>("Local", Star(1.2), r => r.SiteName),
        For<RoomRowDto>("Planta", Star(1.2), r => r.FloorName),
        For<RoomRowDto>("Habitación", Star(1.4), r => r.Name),
        For<RoomRowDto>("Categoría", Px(130), r => r.Category, ResourceCellKind.Badge, _ => ResourceTone.Neutral),
        For<RoomRowDto>("Rosetas", Px(80), r => Vm.Num(r.OutletCount), ResourceCellKind.Mono),
        For<RoomRowDto>("Racks", Px(70), r => Vm.Num(r.RackCount), ResourceCellKind.Mono),
    };

    private static readonly IReadOnlyList<ResourceColumn> DeviceColumns = new[]
    {
        For<DeviceRowDto>("ID", Px(72), d => d.Code, ResourceCellKind.Mono),
        For<DeviceRowDto>("Nombre", Star(1.3), d => d.Name, ResourceCellKind.Mono),
        For<DeviceRowDto>("Tipo", Px(100), d => Vm.KindText(d.Kind)),
        For<DeviceRowDto>("Fabricante", Star(0.9), d => Vm.Dash(d.Manufacturer)),
        For<DeviceRowDto>("Modelo", Star(1.2), d => Vm.Dash(d.Model)),
        For<DeviceRowDto>("Nº de serie", Px(150), d => Vm.Dash(d.SerialNumber), ResourceCellKind.Mono),
        For<DeviceRowDto>("Rack", Star(0.9), d => d.RackName, ResourceCellKind.Mono),
        For<DeviceRowDto>("Posición U", Px(96), Vm.PositionText, ResourceCellKind.Mono),
        For<DeviceRowDto>("Fecha de compra", Px(124), d => Vm.DateText(d.PurchaseDate), ResourceCellKind.Mono),
        For<DeviceRowDto>("Puesta en servicio", Px(132), d => Vm.DateText(d.CommissionDate), ResourceCellKind.Mono),
        For<DeviceRowDto>("Puertos usados/total", Px(160), Vm.UsageText, ResourceCellKind.Usage, UsageTone, Vm.UsageRatio),
    };

    /// <summary>
    /// Ancho mínimo de la tabla de Dispositivos (ORC-211: 11 columnas). Por debajo de él la tabla se desplaza en
    /// horizontal dentro de <c>TableScroller</c> en lugar de comprimir las columnas proporcionales a cero.
    /// </summary>
    private const double DeviceTableMinWidth = 1700;

    private static readonly IReadOnlyList<ResourceColumn> PortColumns = new[]
    {
        For<PortRowDto>("Equipo", Star(1.2), p => p.DeviceName, ResourceCellKind.Mono),
        For<PortRowDto>("Puerto", Px(64), p => Vm.PortText(p.Number), ResourceCellKind.Mono),
        For<PortRowDto>("Medio", Px(70), p => Vm.MediumText(p.Medium)),
        For<PortRowDto>("Estado", Px(120), p => Vm.PortStateText(p.State), ResourceCellKind.Badge, PortTone),
        For<PortRowDto>("VLAN", Px(90), p => Vm.Dash(p.VlanLabel), ResourceCellKind.Mono),
        For<PortRowDto>("PoE", Px(56), p => p.PoE ? "PoE" : "—", ResourceCellKind.Mono),
        For<PortRowDto>("Destino", Star(1.6), p => Vm.Dash(p.ConnectedTo), ResourceCellKind.Mono),
    };

    private static readonly IReadOnlyList<ResourceColumn> ConnectionColumns = new[]
    {
        For<ConnectionRowDto>("Origen", Star(1.3), c => c.Origin, ResourceCellKind.Mono),
        For<ConnectionRowDto>("Medio / Tipo", Px(170), Vm.ConnectionMediumText),
        For<ConnectionRowDto>("Destino", Star(1.3), c => Vm.Dash(c.Destination), ResourceCellKind.Mono),
        For<ConnectionRowDto>("Estado", Px(130), c => c.StatusLabel, ResourceCellKind.Badge, ConnectionTone),
        For<ConnectionRowDto>("Etiqueta / Cable", Star(1.3), Vm.ConnectionLabelText, ResourceCellKind.Mono),
    };

    public ResourcesPage()
    {
        ViewModel = App.Services.GetRequiredService<ResourcesViewModel>();
        InitializeComponent();

        // P3 · ORC-227: permisos reales en la barra (deshabilita con tooltip explicativo si no hay permiso).
        _gate = new PageGate(this)
            .Add(CreateButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, "crear recursos")
            .Add(ExportCsvButton, Permission.ImportExport, () => ResourceScopeTarget.Organization, ExportAction);
        Table.RowMenuFactory = BuildRowMenu;
        Table.RowInvoked += OnRowInvoked;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            UpdateTableWidth();
        };
    }

    public ResourcesViewModel ViewModel { get; }

    /// <summary>Columnas de la pestaña (x:Bind de función sobre <see cref="ResourcesViewModel.ActiveTab"/>).</summary>
    public IReadOnlyList<ResourceColumn> ColumnsFor(ResourceTab tab) => tab switch
    {
        ResourceTab.Sites => SiteColumns,
        ResourceTab.Floors => FloorColumns,
        ResourceTab.Rooms => RoomColumns,
        ResourceTab.Devices => DeviceColumns,
        ResourceTab.Ports => PortColumns,
        _ => ConnectionColumns,
    };

    /// <summary>Ancho mínimo de la tabla según la pestaña (0 = ocupa exactamente el ancho visible).</summary>
    private static double MinTableWidthFor(ResourceTab tab) => tab == ResourceTab.Devices ? DeviceTableMinWidth : 0;

    /// <summary>
    /// La tabla ocupa el ancho visible, pero nunca menos que el mínimo de la pestaña: así las columnas proporcionales
    /// se reparten el espacio en ventanas anchas y aparece desplazamiento horizontal en las estrechas.
    /// </summary>
    private void UpdateTableWidth()
    {
        var viewport = TableScroller.ActualWidth;
        if (viewport <= 0)
        {
            return;
        }

        Table.Width = Math.Max(viewport, MinTableWidthFor(ViewModel.ActiveTab));
    }

    /// <summary>ORC-259: marca o desmarca un chip de etiqueta del filtro.</summary>
    private void OnTagChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Tag: TagFilterChip chip } toggle)
        {
            ViewModel.SetTagSelected(chip, toggle.IsChecked == true);
        }
    }

    private void OnTableScrollerSizeChanged(object sender, SizeChangedEventArgs e) => UpdateTableWidth();

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(ResourcesViewModel.ActiveTab))
        {
            UpdateTableWidth();
            if (Table.Width <= TableScroller.ActualWidth)
            {
                TableScroller.ChangeView(0, null, null, true);
            }
        }
    }

    /// <summary>Nombre accesible de la tabla según la pestaña.</summary>
    public string TableNameFor(string title) => $"Tabla de recursos: {title}";

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);

        // P3 · ORC-226: altas y exportaciones lanzadas desde la paleta Ctrl+K.
        if (e.Parameter is CommandPaletteIntent intent)
        {
            CommandPaletteIntent.RunWhenLoaded(this, () => RunPaletteIntentAsync(intent));
        }
    }

    /// <summary>P3 · ORC-226 — Abre el flujo real de la pestaña que corresponde a la acción de la paleta.</summary>
    private async Task RunPaletteIntentAsync(CommandPaletteIntent intent)
    {
        (ResourceTab Tab, ResourceExportFormat? Export)? plan = intent.ActionId switch
        {
            CommandPaletteActionIds.CreateSite => (ResourceTab.Sites, null),
            CommandPaletteActionIds.CreateFloor => (ResourceTab.Floors, null),
            CommandPaletteActionIds.CreateRoom => (ResourceTab.Rooms, null),
            CommandPaletteActionIds.CreateDevice => (ResourceTab.Devices, null),
            CommandPaletteActionIds.ExportCsv => (ResourceTab.Devices, ResourceExportFormat.Csv),
            CommandPaletteActionIds.ExportPdf => (ResourceTab.Devices, ResourceExportFormat.Pdf),
            _ => null,
        };
        if (plan is not { } p)
        {
            return;
        }

        ViewModel.ActiveTab = p.Tab;
        if (p.Export is { } format)
        {
            await ExportAsync(format, null);
        }
        else
        {
            OnCreateClick(this, new RoutedEventArgs());
        }
    }

    // ===================== P3 · ORC-227: exportación =====================

    /// <summary>Exporta a CSV la pestaña activa con la búsqueda aplicada (exactamente las filas visibles).</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e) => await ExportAsync(ResourceExportFormat.Csv, sender as Control);

    /// <summary>Exporta a PDF la pestaña activa con la búsqueda aplicada.</summary>
    private async void OnExportPdfClick(object sender, RoutedEventArgs e) => await ExportAsync(ResourceExportFormat.Pdf, sender as Control);

    /// <summary>ORC-255: exporta a JSON la entidad que mejor representa la pestaña activa.</summary>
    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
    {
        var kind = ViewModel.ActiveTab switch
        {
            ResourceTab.Sites => RackPulse.Contracts.Export.JsonExportKind.Sites,
            ResourceTab.Floors or ResourceTab.Rooms => RackPulse.Contracts.Export.JsonExportKind.Floors,
            _ => RackPulse.Contracts.Export.JsonExportKind.Racks,
        };
        if (await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, ExportAction))
        {
            await JsonExportUiHelper.ExportAsync(this, ActionInfoBar, kind);
        }
    }

    private async Task<bool> ExportRowJsonAsync(object row)
    {
        (RackPulse.Contracts.Export.JsonExportKind Kind, Guid Id)? target = row switch
        {
            SiteDto s => (RackPulse.Contracts.Export.JsonExportKind.Sites, s.Id.Value),
            FloorRowDto f => (RackPulse.Contracts.Export.JsonExportKind.Floors, f.Id.Value),
            _ => null,
        };
        if (target is { } value)
        {
            await JsonExportUiHelper.ExportAsync(this, ActionInfoBar, value.Kind, value.Id);
        }

        return false;
    }

    private async Task ExportAsync(ResourceExportFormat format, Control? trigger)
    {
        if (_busy || !await _gate.EnsureAsync(this, Permission.ImportExport, ResourceScopeTarget.Organization, ExportAction))
        {
            return;
        }

        _busy = true;
        try
        {
            ResetFeedback();
            await ResourceExportUiHelper.ExportFromPageAsync(this, ActionInfoBar, trigger, ViewModel.BuildExportRequest(format));
        }
        catch (Exception ex)
        {
            ShowFeedback(InfoBarSeverity.Error, "No se pudo exportar", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    // ===================== P3 · ORC-227: crear =====================

    private async void OnCreateClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "crear recursos"))
        {
            return;
        }

        _busy = true;
        try
        {
            ResetFeedback();
            var created = ViewModel.ActiveTab switch
            {
                ResourceTab.Sites => await SiteStructurePresenter.CreateSiteAsync(this, ActionInfoBar) is not null,
                ResourceTab.Floors => await SiteStructurePresenter.CreateFloorAsync(this, ActionInfoBar, null) is not null,
                ResourceTab.Rooms => await SiteStructurePresenter.CreateRoomAsync(this, ActionInfoBar, null, null) is not null,
                ResourceTab.Devices => await CreateDeviceAsync(),
                _ => false,
            };
            if (created)
            {
                await ReloadAsync();
            }
        }
        catch (Exception ex)
        {
            ShowFeedback(InfoBarSeverity.Error, "No se pudo crear", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Alta de equipo con <see cref="DeviceEditDialog"/> en el rack del primer equipo visible (o el primero).</summary>
    private async Task<bool> CreateDeviceAsync()
    {
        if (!TryGetRackServices(out var commands, out var rackQuery))
        {
            return false;
        }

        var racks = await rackQuery.GetRacksAsync();
        if (racks.Count == 0)
        {
            ShowFeedback(InfoBarSeverity.Warning, "No hay racks", "Crea primero un rack (Racks › Nuevo rack) para poder montar equipos.");
            return false;
        }

        var rackId = ViewModel.SuggestedRackId is { } suggested && racks.Any(r => r.Id == suggested) ? suggested : racks[0].Id;
        if (await rackQuery.GetRackAsync(rackId) is not { } rack)
        {
            ShowFeedback(InfoBarSeverity.Warning, "Rack no encontrado", "El rack ya no existe. Actualiza la vista.");
            return false;
        }

        var dialog = new DeviceEditDialog(commands, App.Services.GetService<IDeviceLibraryService>(), racks, rack, null, ActualTheme) { XamlRoot = XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog);
        if (dialog.Result is not { } result)
        {
            return false;
        }

        CommandFeedback.ShowResult(ActionInfoBar, result, $"Equipo añadido: {result.Value?.Name ?? "equipo"}");
        return result.Succeeded;
    }

    // ===================== P3 · ORC-227: acciones por fila =====================

    /// <summary>Menú de acciones de una fila; las de escritura empiezan deshabilitadas hasta confirmar el permiso.</summary>
    private MenuFlyout? BuildRowMenu(object row)
    {
        var actions = Vm.ActionsFor(row);
        if (actions.Count == 0)
        {
            return null;
        }

        var menu = new MenuFlyout();
        var target = TargetOf(row);
        foreach (var action in actions)
        {
            if (action == ResourceRowAction.Delete && menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            var item = new MenuFlyoutItem
            {
                Text = ActionLabel(action, row),
                Icon = new FontIcon { Glyph = ActionGlyph(action) },
                Tag = action,
            };
            item.Click += async (_, _) => await RunActionAsync(row, action);
            if (ResourceRowActions.RequiredPermission(action) is { } permission)
            {
                item.IsEnabled = false;
                _ = ApplyPermissionAsync(item, permission, target, action);
            }

            menu.Items.Add(item);
        }

        return menu;
    }

    private async Task ApplyPermissionAsync(MenuFlyoutItem item, Permission permission, ResourceScopeTarget? target, ResourceRowAction action)
    {
        try
        {
            var allowed = await _gate.CanAsync(permission, target);
            item.IsEnabled = allowed;
            ToolTipService.SetToolTip(item, allowed ? null : _gate.DeniedReason(permission, ActionVerb(action)));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ResourcesPage.ApplyPermissionAsync: {ex.Message}");
        }
    }

    /// <summary>Doble clic: acción de navegación por defecto (ir al detalle / plano / rack).</summary>
    private async void OnRowInvoked(object? sender, object row)
    {
        var navigation = Vm.ActionsFor(row)
            .Where(a => a is ResourceRowAction.Open or ResourceRowAction.ShowOnPlan or ResourceRowAction.OpenRack)
            .ToList();
        if (navigation.Count > 0)
        {
            await RunActionAsync(row, navigation[0]);
        }
    }

    private async Task RunActionAsync(object row, ResourceRowAction action)
    {
        if (_busy)
        {
            return;
        }

        if (ResourceRowActions.RequiredPermission(action) is { } required
            && !await _gate.EnsureAsync(this, required, TargetOf(row), ActionVerb(action)))
        {
            return;
        }

        _busy = true;
        try
        {
            ResetFeedback();
            var changed = action switch
            {
                ResourceRowAction.Open or ResourceRowAction.ShowOnPlan or ResourceRowAction.OpenRack => Navigate(row),
                ResourceRowAction.Edit => await EditAsync(row),
                ResourceRowAction.Delete => await DeleteAsync(row),
                ResourceRowAction.Move => await MoveAsync(row),
                ResourceRowAction.CopyLink => CopyLink(row),
                ResourceRowAction.ExportPdf => await ExportRowPdfAsync(row),
                ResourceRowAction.ExportJson => await ExportRowJsonAsync(row),
                _ => false,
            };
            if (changed && action is ResourceRowAction.Edit or ResourceRowAction.Delete or ResourceRowAction.Move)
            {
                await ReloadAsync();
            }
        }
        catch (Exception ex)
        {
            ShowFeedback(InfoBarSeverity.Error, "No se pudo completar la acción", ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    // ---- Ir al detalle ----

    private bool Navigate(object row)
    {
        if (App.Services.GetService<INavigationService>() is not { } navigation)
        {
            return false;
        }

        switch (row)
        {
            case SiteDto site:
                return navigation.NavigateTo(PageKeys.FloorPlan, site.Id);
            case FloorRowDto floor:
                return navigation.NavigateTo(PageKeys.FloorPlan, floor.Id);
            case RoomRowDto room:
                return navigation.NavigateTo(PageKeys.FloorPlan, room.FloorId);
            case DeviceRowDto device:
                return navigation.NavigateTo(PageKeys.RackDetail, new RackNavigationRequest(device.RackId, SelectDeviceId: device.Id));
            case PortRowDto port when ViewModel.FindDevice(port.DeviceId) is { } owner:
                return navigation.NavigateTo(PageKeys.RackDetail, new RackNavigationRequest(owner.RackId, port.Id, false, port.DeviceId));
            case ConnectionRowDto connection
                when ViewModel.FindPort(connection.OriginPortId) is { } origin && ViewModel.FindDevice(origin.DeviceId) is { } originDevice:
                return navigation.NavigateTo(PageKeys.RackDetail, new RackNavigationRequest(originDevice.RackId, origin.Id, false, origin.DeviceId));
            default:
                ShowFeedback(InfoBarSeverity.Warning, "Sin destino", "No se encontró el rack de este elemento. Actualiza la vista.");
                return false;
        }
    }

    // ---- Editar ----

    private async Task<bool> EditAsync(object row)
    {
        switch (row)
        {
            case SiteDto site:
                return await SiteStructurePresenter.EditSiteAsync(this, ActionInfoBar, site) is not null;
            case FloorRowDto floorRow:
                return await FindFloorAsync(floorRow) is { } floor
                    && await SiteStructurePresenter.EditFloorAsync(this, ActionInfoBar, floor) is not null;
            case RoomRowDto roomRow:
                return await FindRoomAsync(roomRow) is { } room
                    && await SiteStructurePresenter.EditRoomAsync(this, ActionInfoBar, room) is not null;
            case DeviceRowDto device:
                return await EditDeviceAsync(device);
            case PortRowDto port:
                return await EditPortAsync(port);
            default:
                return false;
        }
    }

    private async Task<bool> EditDeviceAsync(DeviceRowDto row)
    {
        if (!TryGetRackServices(out var commands, out var rackQuery))
        {
            return false;
        }

        if (await rackQuery.GetRackAsync(row.RackId) is not { } rack || rack.Devices.FirstOrDefault(d => d.Id == row.Id) is not { } device)
        {
            ShowFeedback(InfoBarSeverity.Warning, "Equipo no encontrado", $"«{row.Name}» ya no existe. Actualiza la vista.");
            return false;
        }

        var racks = await rackQuery.GetRacksAsync();
        var dialog = new DeviceEditDialog(commands, App.Services.GetService<IDeviceLibraryService>(), racks, rack, device, ActualTheme) { XamlRoot = XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog);
        if (dialog.Result is not { } result)
        {
            return false;
        }

        CommandFeedback.ShowResult(ActionInfoBar, result, $"Equipo actualizado: {result.Value?.Name ?? row.Name}");
        return result.Succeeded;
    }

    private async Task<bool> EditPortAsync(PortRowDto row)
    {
        if (!TryGetRackServices(out var commands, out var rackQuery))
        {
            return false;
        }

        var owner = ViewModel.FindDevice(row.DeviceId);
        var rack = owner is null ? null : await rackQuery.GetRackAsync(owner.RackId);
        var device = rack?.Devices.FirstOrDefault(d => d.Id == row.DeviceId);
        if (device is null || device.Ports.FirstOrDefault(p => p.Id == row.Id) is not { } port)
        {
            ShowFeedback(InfoBarSeverity.Warning, "Puerto no encontrado", "El puerto ya no existe. Actualiza la vista.");
            return false;
        }

        var dialog = new PortEditDialog(commands, device, port, ActualTheme) { XamlRoot = XamlRoot };
        await CommandFeedback.ShowSafeAsync(dialog);
        if (dialog.Result is not { } result)
        {
            return false;
        }

        CommandFeedback.ShowResult(ActionInfoBar, result, $"Puerto actualizado: {row.DeviceName} · {Vm.PortText(row.Number)}");
        return result.Succeeded;
    }

    // ---- Eliminar ----

    private async Task<bool> DeleteAsync(object row)
    {
        switch (row)
        {
            case SiteDto site:
                return await SiteStructurePresenter.DeleteSiteAsync(this, ActionInfoBar, site);
            case FloorRowDto floor:
                return await DeleteFloorAsync(floor);
            case RoomRowDto roomRow:
                // Protección de la sala DEFAULT: SiteStructurePresenter la rechaza (IsDefault o nombre reservado).
                return await FindRoomAsync(roomRow) is { } room
                    && await SiteStructurePresenter.DeleteRoomAsync(this, ActionInfoBar, room, roomRow.RackCount, roomRow.OutletCount);
            case DeviceRowDto device:
                return await DeleteDeviceAsync(device);
            default:
                return false;
        }
    }

    private async Task<bool> DeleteFloorAsync(FloorRowDto floor)
    {
        if (App.Services.GetService<ISiteCommandService>() is not { } commands)
        {
            ShowFeedback(InfoBarSeverity.Warning, "No disponible", "El borrado de plantas requiere la base de datos.");
            return false;
        }

        var rooms = floor.RoomCount == 1 ? "su habitación" : $"sus {floor.RoomCount} habitaciones";
        if (!await ConfirmAsync(
                $"¿Eliminar la planta «{floor.Name}»?",
                $"Se eliminará la planta «{floor.Name}» del local «{floor.SiteName}» con {rooms}, tendidos y asignaciones. Esta acción no se puede deshacer.",
                "Eliminar planta"))
        {
            return false;
        }

        var result = await commands.DeleteFloorAsync(floor.Id, force: false);
        if (result.Failed && result.ErrorCode == CommandErrorCode.InUse)
        {
            var detail = floor.RackCount + floor.OutletCount > 0
                ? $"La planta contiene {floor.RackCount} rack(s) y {floor.OutletCount} roseta(s) colocados en su plano."
                : "La planta contiene elementos colocados en su plano.";
            if (!await ConfirmAsync("La planta no está vacía", detail + " Si continúas, esos elementos quedarán sin colocar en ningún plano.", "Eliminar de todos modos"))
            {
                ShowFeedback(InfoBarSeverity.Informational, "Eliminación cancelada", $"La planta «{floor.Name}» no se ha modificado.");
                return false;
            }

            result = await commands.DeleteFloorAsync(floor.Id, force: true);
        }

        CommandFeedback.ShowResult(ActionInfoBar, result, $"Planta «{floor.Name}» eliminada");
        return result.Succeeded;
    }

    private async Task<bool> DeleteDeviceAsync(DeviceRowDto device)
    {
        if (!TryGetRackServices(out var commands, out _))
        {
            return false;
        }

        if (!await ConfirmAsync(
                "Eliminar equipo",
                $"Se eliminará {device.Name} ({device.RackName} · {Vm.PositionText(device)}) con sus {device.PortCount} puertos y todas sus conexiones. Esta acción no se puede deshacer.",
                "Eliminar"))
        {
            return false;
        }

        var result = await commands.DeleteDeviceAsync(device.Id);
        CommandFeedback.ShowResult(ActionInfoBar, result, $"Equipo eliminado: {device.Name}");
        return result.Succeeded;
    }

    // ---- Mover (ORC-223) ----

    /// <summary>
    /// P3 · ORC-227 → ORC-223: «Mover a otro padre». Lo resuelve quien se suscriba a este evento o, tras P3-B
    /// Integración, <c>HierarchyMovePresenter</c> directamente en <see cref="RequestMoveAsync"/>.
    /// </summary>
    public event EventHandler<ResourceMoveRequestedEventArgs>? MoveRequested;

    private async Task<bool> MoveAsync(object row)
    {
        HierarchyMoveKind? kind = row switch
        {
            SiteDto => HierarchyMoveKind.SiteToOrganization,
            FloorRowDto => HierarchyMoveKind.FloorToSite,
            RoomRowDto room when !HierarchyMovePresenter.IsProtectedRoom(false, room.Name) => HierarchyMoveKind.RoomToFloor,
            DeviceRowDto => HierarchyMoveKind.DeviceToRack,
            _ => null,
        };
        if (kind is not { } moveKind)
        {
            ShowFeedback(InfoBarSeverity.Warning, "No se puede mover", "La sala DEFAULT recoge los elementos sin sala de la planta y no se puede mover.");
            return false;
        }

        // Mover un local cambia su organización: además de EditRacks exige gestionar la organización.
        if (moveKind == HierarchyMoveKind.SiteToOrganization
            && !await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, "mover locales a otra organización"))
        {
            return false;
        }

        return await RequestMoveAsync(new ResourceMoveRequestedEventArgs(moveKind, row));
    }

    /// <summary>
    /// P3-B Integración: resuelve el movimiento con <see cref="HierarchyMovePresenter"/> (ORC-223). Si alguien se suscribe a
    /// <see cref="MoveRequested"/> y lo marca como gestionado, se respeta su resultado. Devuelve verdadero si se movió (la
    /// página recarga la tabla).
    /// </summary>
    private async Task<bool> RequestMoveAsync(ResourceMoveRequestedEventArgs request)
    {
        MoveRequested?.Invoke(this, request);
        if (request.Completion is { } completion)
        {
            return await completion;
        }

        if (request.Handled)
        {
            return true;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } mover)
        {
            HierarchyMovePresenter.ShowUnavailable(ActionInfoBar);
            return false;
        }

        var moved = request.Row switch
        {
            SiteDto site => await mover.MoveSiteAsync(this, ActionInfoBar, site),
            FloorRowDto floor => await mover.MoveFloorAsync(this, ActionInfoBar, floor),
            RoomRowDto room => await mover.MoveRoomAsync(this, ActionInfoBar, room),
            DeviceRowDto device when XamlRoot is not null => await mover.MoveDeviceToRackAsync(XamlRoot, device.Id, device.Name, device.HeightU, device.RackId, ActionInfoBar),
            _ => null,
        };
        return moved is not null;
    }

    // ---- Copiar enlace / informe PDF ----

    private bool CopyLink(object row)
    {
        (DeepLinkTarget Target, Guid Id)? link = row switch
        {
            SiteDto s => (DeepLinkTarget.Site, s.Id.Value),
            FloorRowDto f => (DeepLinkTarget.Floor, f.Id.Value),
            RoomRowDto r => (DeepLinkTarget.Room, r.Id.Value),
            DeviceRowDto d => (DeepLinkTarget.Device, d.Id.Value),
            PortRowDto p => (DeepLinkTarget.Port, p.Id.Value),
            _ => null,
        };
        if (link is not { } value)
        {
            return false;
        }

        var uri = RackPulseUriParser.Build(value.Target, value.Id);
        try
        {
            var package = new DataPackage();
            package.SetText(uri);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            ShowFeedback(InfoBarSeverity.Success, "Enlace copiado", uri);
        }
        catch (Exception ex)
        {
            ShowFeedback(InfoBarSeverity.Error, "No se pudo copiar el enlace", ex.Message);
        }

        return false;
    }

    private async Task<bool> ExportRowPdfAsync(object row)
    {
        (PdfReportScopeKind Scope, Guid Id)? scope = row switch
        {
            SiteDto s => (PdfReportScopeKind.Site, s.Id.Value),
            FloorRowDto f => (PdfReportScopeKind.Floor, f.Id.Value),
            RoomRowDto r => (PdfReportScopeKind.Room, r.Id.Value),
            _ => null,
        };
        if (scope is { } value)
        {
            await PdfExportPresenter.ExportAsync(ActionInfoBar, null, value.Scope, value.Id, Vm.RowName(row));
        }

        return false;
    }

    // ---- Utilidades ----

    private async Task ReloadAsync() => await ViewModel.LoadCommand.ExecuteAsync(null);

    private async Task<FloorDto?> FindFloorAsync(FloorRowDto row)
    {
        var floors = App.Services.GetService<ISiteQueryService>() is { } queries ? await queries.GetFloorsAsync(row.SiteId) : null;
        var floor = floors?.FirstOrDefault(f => f.Id == row.Id);
        if (floor is null)
        {
            ShowFeedback(InfoBarSeverity.Warning, "Planta no encontrada", $"«{row.Name}» ya no existe. Actualiza la vista.");
        }

        return floor;
    }

    private async Task<RoomDto?> FindRoomAsync(RoomRowDto row)
    {
        var plan = App.Services.GetService<ISiteQueryService>() is { } queries ? await queries.GetFloorPlanAsync(row.FloorId) : null;
        var room = plan?.Rooms.FirstOrDefault(r => r.Id == row.Id);
        if (room is null)
        {
            ShowFeedback(InfoBarSeverity.Warning, "Habitación no encontrada", $"«{row.Name}» ya no existe. Actualiza la vista.");
        }

        return room;
    }

    private bool TryGetRackServices(out IInfrastructureCommandService commands, out IRackQueryService rackQuery)
    {
        commands = App.Services.GetService<IInfrastructureCommandService>()!;
        rackQuery = App.Services.GetService<IRackQueryService>()!;
        if (commands is not null && rackQuery is not null)
        {
            return true;
        }

        ShowFeedback(InfoBarSeverity.Warning, "No disponible", "La edición de equipos requiere la base de datos (no está disponible con datos simulados).");
        return false;
    }

    /// <summary>Confirmación con el texto dentro de un ScrollViewer <c>RpDialogScrollViewerStyle</c> (textos largos).</summary>
    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var resources = Application.Current.Resources;
        var scroller = new ScrollViewer
        {
            MaxHeight = 360,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = resources.TryGetValue("RpBodyTextStyle", out var body) ? body as Style : null,
            },
        };
        if (resources.TryGetValue("RpDialogScrollViewerStyle", out var scrollStyle) && scrollStyle is Style style)
        {
            scroller.Style = style;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = scroller,
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close,
        };
        if (resources.TryGetValue("RpPrimaryButtonStyle", out var primary) && primary is Style primaryStyle)
        {
            dialog.PrimaryButtonStyle = primaryStyle;
        }

        if (resources.TryGetValue("RpSubtleButtonStyle", out var subtle) && subtle is Style subtleStyle)
        {
            dialog.CloseButtonStyle = subtleStyle;
        }

        if (resources.TryGetValue("DsBgSolidBaseBrush", out var surface) && surface is Microsoft.UI.Xaml.Media.Brush brush)
        {
            dialog.Background = brush;
        }

        return await CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>Limpia la InfoBar de acciones (incluido el botón/enlace «Abrir» de una exportación anterior).</summary>
    private void ResetFeedback()
    {
        ActionInfoBar.ActionButton = null;
        ActionInfoBar.Content = null;
        ActionInfoBar.IsOpen = false;
    }

    private void ShowFeedback(InfoBarSeverity severity, string title, string message)
    {
        ActionInfoBar.ActionButton = null;
        ActionInfoBar.Content = null;
        CommandFeedback.Show(ActionInfoBar, severity, title, message);
    }

    private void OnActionInfoBarClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        sender.ActionButton = null;
        sender.Content = null;
    }

    private static ResourceScopeTarget? TargetOf(object row) => row switch
    {
        SiteDto s => ResourceScopeTarget.Of(s.Id),
        FloorRowDto f => ResourceScopeTarget.Of(f.Id),
        RoomRowDto r => ResourceScopeTarget.Of(r.Id),
        DeviceRowDto d => ResourceScopeTarget.Of(d.Id),
        PortRowDto p => ResourceScopeTarget.Of(p.Id),
        ConnectionRowDto c => ResourceScopeTarget.Of(c.OriginPortId),
        _ => null,
    };

    private static string ActionLabel(ResourceRowAction action, object row) => (action, row) switch
    {
        (ResourceRowAction.Open, SiteDto) => "Abrir plano del local",
        (ResourceRowAction.Open, _) => "Abrir plano",
        (ResourceRowAction.ShowOnPlan, _) => "Ver en el plano",
        (ResourceRowAction.OpenRack, _) => "Ir al rack",
        (ResourceRowAction.Edit, _) => "Editar…",
        (ResourceRowAction.Delete, _) => "Eliminar…",
        (ResourceRowAction.Move, _) => "Mover a…",
        (ResourceRowAction.CopyLink, _) => "Copiar enlace",
        (ResourceRowAction.ExportPdf, _) => "Exportar informe PDF",
        (ResourceRowAction.ExportJson, _) => "Exportar JSON…",
        _ => action.ToString(),
    };

    // Iconos FontIcon (Segoe Fluent): sin PathIcon, así que no requieren Viewbox.
    private static string ActionGlyph(ResourceRowAction action) => action switch
    {
        ResourceRowAction.Open => "",
        ResourceRowAction.ShowOnPlan => "",
        ResourceRowAction.OpenRack => "",
        ResourceRowAction.Edit => "",
        ResourceRowAction.Delete => "",
        ResourceRowAction.Move => "",
        ResourceRowAction.CopyLink => "",
        ResourceRowAction.ExportPdf => "",
        ResourceRowAction.ExportJson => "",
        _ => "",
    };

    private static string ActionVerb(ResourceRowAction action) => action switch
    {
        ResourceRowAction.Edit => "editar este recurso",
        ResourceRowAction.Delete => "eliminar este recurso",
        ResourceRowAction.Move => "mover este recurso",
        ResourceRowAction.ExportPdf => "exportar el informe PDF",
        ResourceRowAction.ExportJson => "exportar el JSON",
        _ => EditAction,
    };

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ResourceTabItem tab })
        {
            ViewModel.ActiveTab = tab.Tab;
        }
    }

    private static ResourceTone SiteTone(SiteDto site) =>
        site.Status.Contains("operativ", StringComparison.CurrentCultureIgnoreCase)
        || site.Status.Contains("activ", StringComparison.CurrentCultureIgnoreCase)
            ? ResourceTone.Positive
            : ResourceTone.Warning;

    private static ResourceTone UsageTone(DeviceRowDto device)
    {
        var ratio = Vm.UsageRatio(device);
        // Como D19: % de puertos conectados; poco uso en rojo, uso medio en ámbar.
        return ratio < 0.25 ? ResourceTone.Negative : ratio < 0.7 ? ResourceTone.Warning : ResourceTone.Positive;
    }

    private static ResourceTone PortTone(PortRowDto port) => port.State switch
    {
        PortLinkState.Up => ResourceTone.Positive,
        PortLinkState.Down => ResourceTone.Warning,
        PortLinkState.Faulty => ResourceTone.Negative,
        PortLinkState.Planned => ResourceTone.Attention,
        PortLinkState.Free => ResourceTone.Muted,
        _ => ResourceTone.Neutral,
    };

    private static ResourceTone ConnectionTone(ConnectionRowDto connection) =>
        connection.Completeness == TraceCompleteness.Complete ? ResourceTone.Positive : ResourceTone.Negative;
}
