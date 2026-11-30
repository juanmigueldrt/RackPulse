using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Core.Connections;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Dialogs;

/// <summary>Origen del diálogo de cableado: un puerto de rack, una roseta o un equipo final.</summary>
public sealed class WiringSource
{
    private WiringSource(TopologyNodeKind kind, Guid id, string title, string subtitle, string? locationPath)
    {
        Kind = kind;
        Id = id;
        Title = title;
        Subtitle = subtitle;
        LocationPath = string.IsNullOrWhiteSpace(locationPath) ? null : locationPath.Trim();
    }

    public TopologyNodeKind Kind { get; }

    public Guid Id { get; }

    public string Title { get; }

    public string Subtitle { get; }

    /// <summary>Migas «Sitio › Planta › Sala» del origen (P2 · ORC-220), o nulo si no está ubicado en ningún plano.</summary>
    public string? LocationPath { get; }

    /// <summary>Equipo del puerto (solo con <see cref="TopologyNodeKind.Port"/>).</summary>
    public RackDeviceDto? Device { get; private init; }

    /// <summary>Puerto (solo con <see cref="TopologyNodeKind.Port"/>).</summary>
    public PortDto? Port { get; private init; }

    public bool IsPatchPanelPort => Device?.Kind == DeviceKind.PatchPanel;

    public static WiringSource ForPort(RackDetailDto rack, RackDeviceDto device, PortDto port, string? locationPath = null) =>
        new(TopologyNodeKind.Port, port.Id.Value,
            string.Create(CultureInfo.CurrentCulture, $"{device.Name} · p{port.Number}"),
            $"{rack.Name} · {CommandFeedback.DeviceKindLabel(device.Kind)} · U{device.PositionU}",
            locationPath)
        {
            Device = device,
            Port = port,
        };

    public static WiringSource ForOutlet(WallOutletDto outlet, string? locationPath = null) =>
        new(TopologyNodeKind.Outlet, outlet.Id.Value, outlet.Code, outlet.Location, locationPath);

    public static WiringSource ForEndpoint(EndpointDeviceDto endpoint, string? locationPath = null) =>
        new(TopologyNodeKind.Endpoint, endpoint.Id.Value, endpoint.Name,
            string.Join(" · ", new[] { WiringCatalog.EndpointKindLabel(endpoint.Kind), endpoint.Ip, endpoint.AssignedTo }.Where(s => !string.IsNullOrWhiteSpace(s))),
            locationPath);
}

/// <summary>
/// Diálogo de cableado real (ORC-198). Elige tipo de enlace (latiguillo, cableado estructurado o conexión de usuario),
/// destino (todos los racks / rosetas / equipos finales, con ocupación y tipo RJ-45 / SFP+) y metadatos del cable, y
/// guarda con <see cref="IConnectionCommandService"/>. No filtra combinaciones inválidas: si el usuario elige algo que
/// incumple la topología, <c>ITopologyValidationService</c> devuelve el error bloqueante y se muestra aquí sin cerrar.
/// Con éxito, <see cref="Result"/> lleva los avisos PoE / IP / MAC para la InfoBar ámbar de la página.
/// </summary>
public sealed partial class PortWiringDialog : ContentDialog
{
    private readonly IConnectionCommandService _connections;
    private readonly IRackQueryService _query;
    private readonly WiringSource _source;
    private readonly PortTraceDto? _trace;
    private WiringCatalog? _catalog;
    private List<WiringTarget> _targets = new();
    private TopologyConnectionKind _kind;
    private LocationBreadcrumbIndex? _locations;

    /// <param name="connections">Servicio de comandos de conexión.</param>
    /// <param name="query">Lecturas de racks, rosetas y equipos finales.</param>
    /// <param name="source">Origen del cableado.</param>
    /// <param name="trace">Traza actual del puerto (solo origen puerto), para mostrar las conexiones existentes.</param>
    /// <param name="theme">Tema real de la página.</param>
    /// <param name="locations">Índice de migas ya cargado por el llamador (ORC-220); nulo = el diálogo lo carga.</param>
    public PortWiringDialog(IConnectionCommandService connections, IRackQueryService query, WiringSource source, PortTraceDto? trace, ElementTheme theme, LocationBreadcrumbIndex? locations = null)
    {
        _locations = locations;
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _trace = trace;
        InitializeComponent();
        RequestedTheme = theme;

        StatusCombo.Items.Add(new ComboBoxItem { Content = "Enlace activo (LinkUp)", Tag = "up" });
        StatusCombo.Items.Add(new ComboBoxItem { Content = "Enlace caído (LinkDown)", Tag = "down" });
        StatusCombo.Items.Add(new ComboBoxItem { Content = "Planificado", Tag = "planned" });
        StatusCombo.SelectedIndex = 0;

        // ORC-220: migas «Sitio › Planta › Sala» encima del título; sin ruta, la fila no ocupa espacio.
        if (source.LocationPath is { } locationPath)
        {
            SourceLocationBreadcrumbText.Text = locationPath;
            ToolTipService.SetToolTip(SourceLocationBreadcrumbText, locationPath);
            SourceLocationPanel.Visibility = Visibility.Visible;
        }

        SourceTitleText.Text = source.Title;
        SourceSubtitleText.Text = source.Subtitle;
        ConfigureForSource();
    }

    /// <summary>Resultado del comando que tuvo éxito (conexión o desconexión), o nulo si se canceló.</summary>
    public CommandResult? Result { get; private set; }

    /// <summary>Verdadero si el diálogo se cerró tras desconectar un lado del puerto.</summary>
    public bool Disconnected { get; private set; }

    /// <summary>Mensaje de confirmación para la página.</summary>
    public string SuccessMessage { get; private set; } = "Conexión guardada";

    private void ConfigureForSource()
    {
        switch (_source.Kind)
        {
            case TopologyNodeKind.Port:
                var port = _source.Port!;
                Title = HasConnection ? "Editar conexión" : "Cablear puerto";
                MediumText.Text = port.Medium == PortMedium.SfpPlus ? "SFP+" : "RJ-45";
                StateText.Text = port.State switch
                {
                    PortLinkState.Up => "Activo",
                    PortLinkState.Down => "Caído",
                    PortLinkState.Disabled => "Deshabilitado",
                    _ => "Libre",
                };
                CurrentChainText.Text = DescribeTrace(_trace);
                DisconnectPanel.Visibility = HasConnection ? Visibility.Visible : Visibility.Collapsed;
                DisconnectBackButton.Visibility = _source.IsPatchPanelPort ? Visibility.Visible : Visibility.Collapsed;
                DisconnectFrontButton.Content = _source.IsPatchPanelPort ? "Desconectar frontal" : "Desconectar";
                UserDropRadio.IsEnabled = false;
                SelectString(CategoryCombo, port.Medium == PortMedium.SfpPlus ? "Fibra OM4" : "Cat6");

                // Por contexto: un patch panel con latiguillo pero sin roseta propone el cableado estructurado.
                var hasOutlet = _trace?.Hops.Any(h => h.Kind == TraceHopKind.WallOutlet) == true;
                if (_source.IsPatchPanelPort && !hasOutlet && _trace?.PatchedDevicePortId is not null)
                {
                    StructuredRadio.IsChecked = true;
                }
                else
                {
                    PatchCableRadio.IsChecked = true;
                }

                break;

            case TopologyNodeKind.Outlet:
                Title = "Cablear roseta";
                MediumText.Text = "Roseta";
                StateBadge.Visibility = Visibility.Collapsed;
                CurrentChainText.Text = "Elige el puerto de patch panel (cableado estructurado) o el equipo final (conexión de usuario).";
                PatchCableRadio.IsEnabled = false;
                SelectString(CategoryCombo, "Cat6");
                StructuredRadio.IsChecked = true;
                break;

            default:
                Title = "Conectar a roseta";
                MediumText.Text = "Equipo final";
                StateBadge.Visibility = Visibility.Collapsed;
                CurrentChainText.Text = "Elige la roseta a la que se conecta el equipo final.";
                PatchCableRadio.IsEnabled = false;
                StructuredRadio.IsEnabled = false;
                SelectString(CategoryCombo, "Cat6");
                UserDropRadio.IsChecked = true;
                break;
        }
    }

    private static void SelectString(ComboBox combo, string value)
    {
        for (var i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is string s && string.Equals(s, value, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private bool HasConnection => _source.Port is { } p && (p.State != PortLinkState.Free || (_trace is not null && _trace.Completeness != TraceCompleteness.Free));

    private static string DescribeTrace(PortTraceDto? trace)
    {
        if (trace is null || trace.Hops.Count == 0 || trace.Completeness == TraceCompleteness.Free)
        {
            return "Sin conexiones: el puerto está libre.";
        }

        var lines = trace.Hops.Select(h => string.IsNullOrWhiteSpace(h.Subtitle) ? h.Title : $"{h.Title} · {h.Subtitle}");
        var text = string.Join("  →  ", lines);
        if (!string.IsNullOrWhiteSpace(trace.WarningMessage))
        {
            text += Environment.NewLine + "⚠ " + trace.WarningMessage;
        }

        return text;
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        try
        {
            // ORC-220: los destinos llevan también su «Sitio › Planta › Sala» (nunca lanza; sin datos, sin migas).
            // Reutiliza el índice del llamador si lo trae (evita recorrer sitios/plantas/planos dos veces).
            var locations = _locations ??= await LocationBreadcrumbFormatter
                .LoadIndexAsync(App.Services.GetService<ISiteQueryService>())
                .ConfigureAwait(true);
            _catalog = await WiringCatalog.LoadAsync(_query, locations: locations).ConfigureAwait(true);
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            RebuildTargets();
        }
        catch (Exception ex)
        {
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            CommandFeedback.ShowError(ErrorBar, "No se pudo cargar el inventario: " + ex.Message);
        }
    }

    private void OnLinkKindChecked(object sender, RoutedEventArgs e)
    {
        _kind = ReferenceEquals(sender, StructuredRadio)
            ? TopologyConnectionKind.StructuredCabling
            : ReferenceEquals(sender, UserDropRadio) ? TopologyConnectionKind.UserDrop : TopologyConnectionKind.PatchCable;
        LinkKindHintText.Text = (_source.Kind, _kind) switch
        {
            (TopologyNodeKind.Port, TopologyConnectionKind.PatchCable) => _source.IsPatchPanelPort
                ? "Latiguillo desde el frontal del patch panel a un switch, router o servidor."
                : "Latiguillo a un puerto frontal de patch panel (recomendado) o directo a otro equipo activo.",
            (TopologyNodeKind.Port, TopologyConnectionKind.StructuredCabling) => "Cable fijo desde la regleta trasera del patch panel hasta una roseta.",
            (TopologyNodeKind.Outlet, TopologyConnectionKind.StructuredCabling) => "Cable fijo desde la roseta hasta la regleta trasera de un patch panel.",
            (TopologyNodeKind.Outlet, _) => "Cable de usuario desde la roseta hasta el equipo final.",
            _ => "Cable de usuario desde el equipo final hasta la roseta.",
        };
        RebuildTargets();
    }

    private void RebuildTargets()
    {
        if (_catalog is null)
        {
            return;
        }

        _targets = (_source.Kind, _kind) switch
        {
            (TopologyNodeKind.Port, TopologyConnectionKind.PatchCable) => _catalog.PortTargets(
                _source.Port!.Id,
                _source.IsPatchPanelPort
                    ? (Func<RackDeviceDto, bool>)(d => d.Kind != DeviceKind.PatchPanel)
                    : d => d.Kind == DeviceKind.PatchPanel),
            (TopologyNodeKind.Port, _) => _catalog.OutletTargets(forUserDrop: false),
            (TopologyNodeKind.Outlet, TopologyConnectionKind.StructuredCabling) => _catalog.PortTargets(null, d => d.Kind == DeviceKind.PatchPanel),
            (TopologyNodeKind.Outlet, _) => _catalog.EndpointTargets(),
            _ => _catalog.OutletTargets(forUserDrop: true),
        };
        ApplyFilter();
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFilterToggled(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = FilterBox.Text.Trim();
        var onlyFree = OnlyFreeCheck.IsChecked == true;
        var selected = TargetList.SelectedItem as WiringTarget;
        var filtered = _targets.Where(t => (!onlyFree || t.IsFree) && t.Matches(query)).ToList();
        TargetList.ItemsSource = filtered;
        if (selected is not null && filtered.Contains(selected))
        {
            TargetList.SelectedItem = selected;
        }

        EmptyText.Visibility = _catalog is not null && filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = string.Create(CultureInfo.CurrentCulture, $"{filtered.Count} de {_targets.Count} destinos · los recomendados aparecen primero");
        UpdatePrimary();
    }

    private void OnTargetSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePrimary();

    private void UpdatePrimary() => IsPrimaryButtonEnabled = _catalog is not null && TargetList.SelectedItem is WiringTarget;

    private CableAttributes BuildAttributes()
    {
        var status = (StatusCombo.SelectedItem as ComboBoxItem)?.Tag as string == "planned" ? CableStatus.Planned : CableStatus.Active;
        return new CableAttributes(
            string.IsNullOrWhiteSpace(CableLabelBox.Text) ? null : CableLabelBox.Text.Trim(),
            CategoryCombo.SelectedItem as string,
            double.IsNaN(LengthBox.Value) ? null : LengthBox.Value,
            NormalizedColor(out _),
            status);
    }

    /// <summary>
    /// Color a guardar en <c>ConnectionEntity.Color</c> (ORC-218): los nombres de la lista («Azul», «Rojo»…) se guardan
    /// tal cual; un hex se normaliza a <c>#AARRGGBB</c> con <see cref="ConnectionVisualHelper.TryNormalizeColor"/>.
    /// </summary>
    /// <param name="valid">Falso si se escribió algo que no es un color reconocible.</param>
    /// <returns>Color a guardar, o nulo si está vacío o no es válido.</returns>
    private string? NormalizedColor(out bool valid)
    {
        var text = (ColorCombo.SelectedItem as string ?? ColorCombo.Text)?.Trim();
        valid = true;
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!ConnectionVisualHelper.TryNormalizeColor(text, out var normalized) || normalized is null)
        {
            valid = false;
            return null;
        }

        return text.StartsWith('#') ? normalized : text;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        if (TargetList.SelectedItem is not WiringTarget target || _catalog is null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "Elige un destino para la conexión.");
            return;
        }

        NormalizedColor(out var colorValid);
        if (!colorValid)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, "Color no reconocido: elige uno de la lista o escribe #RRGGBB.");
            return;
        }

        var attributes = BuildAttributes();
        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await ConnectAsync(target.Node, attributes).ConfigureAwait(true);
            if (result.Failed)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            // «LinkDown»: el cable existe pero el enlace se fuerza a caído.
            if ((StatusCombo.SelectedItem as ComboBoxItem)?.Tag as string == "down" && result.Value is { } connection)
            {
                var update = await _connections.UpdateConnectionAsync(new UpdateConnectionCommand(connection.Id, attributes, PortLinkState.Down)).ConfigureAwait(true);
                if (update.Failed)
                {
                    System.Diagnostics.Debug.WriteLine($"PortWiringDialog: no se pudo forzar LinkDown: {update.ErrorMessage}");
                }
            }

            Result = result;
            SuccessMessage = $"Conexión guardada: {_source.Title} ↔ {target.Title}";
        }
        finally
        {
            UpdatePrimary();
            deferral.Complete();
        }
    }

    private Task<CommandResult<ConnectionDto>> ConnectAsync(TopologyNodeRef target, CableAttributes attributes)
    {
        var source = new TopologyNodeRef(_source.Kind, _source.Id);
        switch (_kind)
        {
            case TopologyConnectionKind.PatchCable when target.Kind == TopologyNodeKind.Port && source.Kind == TopologyNodeKind.Port:
                var sourceIsPanel = _source.IsPatchPanelPort;
                var targetIsPanel = _catalog?.FindPort(new PortId(target.Id))?.Device.Kind == DeviceKind.PatchPanel;
                if (!sourceIsPanel && targetIsPanel)
                {
                    return _connections.ConnectSwitchToPatchPanelAsync(new PortId(source.Id), new PortId(target.Id), attributes);
                }

                if (sourceIsPanel && !targetIsPanel)
                {
                    return _connections.ConnectSwitchToPatchPanelAsync(new PortId(target.Id), new PortId(source.Id), attributes);
                }

                return _connections.CreateConnectionAsync(new CreateConnectionCommand(TopologyConnectionKind.PatchCable, source, target, Attributes: attributes));

            case TopologyConnectionKind.StructuredCabling when source.Kind == TopologyNodeKind.Port && target.Kind == TopologyNodeKind.Outlet:
                return _connections.ConnectPatchPanelToOutletAsync(new PortId(source.Id), new OutletId(target.Id), attributes);

            case TopologyConnectionKind.StructuredCabling when source.Kind == TopologyNodeKind.Outlet && target.Kind == TopologyNodeKind.Port:
                return _connections.ConnectPatchPanelToOutletAsync(new PortId(target.Id), new OutletId(source.Id), attributes);

            case TopologyConnectionKind.UserDrop when source.Kind == TopologyNodeKind.Outlet && target.Kind == TopologyNodeKind.Endpoint:
                return _connections.ConnectOutletToEndpointAsync(new OutletId(source.Id), new EndpointId(target.Id), attributes);

            case TopologyConnectionKind.UserDrop when source.Kind == TopologyNodeKind.Endpoint && target.Kind == TopologyNodeKind.Outlet:
                return _connections.ConnectOutletToEndpointAsync(new OutletId(target.Id), new EndpointId(source.Id), attributes);

            default:
                // Cualquier otra combinación la juzga ITopologyValidationService (error bloqueante claro).
                return _connections.CreateConnectionAsync(new CreateConnectionCommand(_kind, source, target, Attributes: attributes));
        }
    }

    private void OnDisconnectFrontClick(object sender, RoutedEventArgs e) =>
        _ = DisconnectAsync(_source.IsPatchPanelPort ? RackFace.Front : null);

    private void OnDisconnectBackClick(object sender, RoutedEventArgs e) => _ = DisconnectAsync(RackFace.Back);

    private async Task DisconnectAsync(RackFace? face)
    {
        if (_source.Port is not { } port)
        {
            return;
        }

        CommandFeedback.Clear(ErrorBar);
        DisconnectPanel.IsHitTestVisible = false;
        try
        {
            var result = await _connections.FreePortAsync(port.Id, face).ConfigureAwait(true);
            if (result.Failed)
            {
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            if (result.Value == 0)
            {
                CommandFeedback.ShowError(ErrorBar, face == RackFace.Back ? "La cara trasera no tiene conexión." : "Ese lado del puerto no tiene conexión.");
                return;
            }

            Result = result;
            Disconnected = true;
            var side = face switch { RackFace.Back => " (trasera)", RackFace.Front => " (frontal)", _ => string.Empty };
            SuccessMessage = $"Puerto liberado: {_source.Title}{side}";
            Hide();
        }
        finally
        {
            DisconnectPanel.IsHitTestVisible = true;
        }
    }
}
