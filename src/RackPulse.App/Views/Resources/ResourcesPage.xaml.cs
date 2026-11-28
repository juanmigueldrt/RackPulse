using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Resources;
using RackPulse.App.ViewModels.Resources;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using static RackPulse.App.Controls.Resources.ResourceColumn;
using Vm = RackPulse.App.ViewModels.Resources.ResourcesViewModel;

namespace RackPulse.App.Views.Resources;

/// <summary>
/// Recursos (ORC-189, D19/D20): seis pestañas con contador, búsqueda en vivo y tabla UniFi
/// (<see cref="ResourceTable"/>) cuyas columnas cambian con la pestaña activa.
/// </summary>
public sealed partial class ResourcesPage : Page
{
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
        For<DeviceRowDto>("Nombre", Star(1.4), d => d.Name, ResourceCellKind.Mono),
        For<DeviceRowDto>("Tipo", Px(110), d => Vm.KindText(d.Kind)),
        For<DeviceRowDto>("Modelo", Star(1.3), d => d.Model),
        For<DeviceRowDto>("Rack", Star(1), d => d.RackName, ResourceCellKind.Mono),
        For<DeviceRowDto>("Posición U", Px(96), Vm.PositionText, ResourceCellKind.Mono),
        For<DeviceRowDto>("Puertos usados/total", Px(160), Vm.UsageText, ResourceCellKind.Usage, UsageTone, Vm.UsageRatio),
    };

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

    /// <summary>Nombre accesible de la tabla según la pestaña.</summary>
    public string TableNameFor(string title) => $"Tabla de recursos: {title}";

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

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
        PortLinkState.Down => ResourceTone.Negative,
        PortLinkState.Free => ResourceTone.Muted,
        _ => ResourceTone.Neutral,
    };

    private static ResourceTone ConnectionTone(ConnectionRowDto connection) =>
        connection.Completeness == TraceCompleteness.Complete ? ResourceTone.Positive : ResourceTone.Negative;
}
