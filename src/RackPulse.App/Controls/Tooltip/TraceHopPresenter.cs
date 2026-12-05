using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;
using RackPulse.App.Services;
using RackPulse.Core.Traceability;

namespace RackPulse.App.Controls.Tooltip;

/// <summary>Icono que se pinta en la columna izquierda de un salto.</summary>
public enum TraceIconKind
{
    /// <summary>Sin icono.</summary>
    None,

    /// <summary>Switch (<c>RpIconSwitch</c>).</summary>
    Switch,

    /// <summary>Router (<c>RpIconRouter</c>).</summary>
    Router,

    /// <summary>Panel de parcheo (<c>RpIconPatchPanel</c>).</summary>
    PatchPanel,

    /// <summary>Roseta (<c>RpIconWallOutlet</c>).</summary>
    WallOutlet,

    /// <summary>PC (<c>RpIconEndpointPc</c>).</summary>
    EndpointPc,

    /// <summary>Punto de acceso (<c>RpIconEndpointAp</c>).</summary>
    EndpointAp,

    /// <summary>Cámara IP (<c>RpIconEndpointCamera</c>).</summary>
    EndpointCamera,

    /// <summary>Impresora (<c>RpIconEndpointPrinter</c>).</summary>
    EndpointPrinter,

    /// <summary>Otro equipo final (<c>RpIconDevices</c>).</summary>
    EndpointOther
}

/// <summary>Estilo del conector vertical que une un salto con el siguiente.</summary>
public enum TraceConnectorStyle
{
    /// <summary>Sin conector (último salto visible).</summary>
    Hidden,

    /// <summary>Línea continua <c>RpLinkUpBrush</c>: el cable existe.</summary>
    Solid,

    /// <summary>Línea discontinua <c>RpPoeBrush</c>: la cadena se corta.</summary>
    Dashed
}

/// <summary>Insignia de estado de la cabecera del tooltip.</summary>
public enum TraceBadgeKind
{
    /// <summary>Sin insignia (sin traza).</summary>
    None,

    /// <summary>Cadena completa (<c>RpLinkUpBrush</c>).</summary>
    Complete,

    /// <summary>Uplink SFP+ entre equipos del rack (<c>RpAccentBrush</c>).</summary>
    Uplink,

    /// <summary>Cadena incompleta (<c>RpPoeBrush</c>, ámbar; <c>RpLinkDownBrush</c> queda para cable averiado).</summary>
    Incomplete,

    /// <summary>Puerto libre (<c>RpPortFreeBrush</c>).</summary>
    Free
}

/// <summary>Modelo plano de una de las 4 filas de salto preparadas en el tooltip.</summary>
public sealed class TraceSlotModel
{
    /// <summary>La fila se muestra (presente o como marcador de ausencia).</summary>
    public bool IsVisible { get; internal set; }

    /// <summary>La fila es un marcador vacío de salto ausente.</summary>
    public bool IsMissing { get; internal set; }

    /// <summary>Título del salto (en fuente mono) o texto del marcador ausente.</summary>
    public string Title { get; internal set; } = string.Empty;

    /// <summary>Subtítulo (U, latiguillo, ubicación, tipo de equipo), o nulo.</summary>
    public string? Subtitle { get; internal set; }

    /// <summary>Primera píldora de detalle (mono), o nulo.</summary>
    public string? Pill1 { get; internal set; }

    /// <summary>Segunda píldora de detalle (mono), o nulo.</summary>
    public string? Pill2 { get; internal set; }

    /// <summary>Tercera píldora de detalle (mono), o nulo.</summary>
    public string? Pill3 { get; internal set; }

    /// <summary>El salto incluye el detalle <c>"PoE"</c>: se muestra la insignia PoE.</summary>
    public bool HasPoe { get; internal set; }

    /// <summary>Detalle libre (usuario/puesto u otros), en fuente normal, o nulo.</summary>
    public string? Note { get; internal set; }

    /// <summary>Icono del salto.</summary>
    public TraceIconKind Icon { get; internal set; }

    /// <summary>Conector hacia la fila siguiente.</summary>
    public TraceConnectorStyle Connector { get; internal set; }

    /// <summary>
    /// Cable real que une esta fila con la siguiente (tipo, <c>ConnectionEntity.Color</c> y estado, ORC-218), o nulo.
    /// Con valor, el conector se pinta con su color y estilo (estructurado discontinuo, latiguillo continuo).
    /// </summary>
    public CableVisualDto? Cable { get; internal set; }

    /// <summary>Etiqueta del cable hacia la fila siguiente («↓ Latiguillo · continuo»…), o nulo.</summary>
    public string? CableText { get; internal set; }

    internal void Reset()
    {
        IsVisible = false;
        IsMissing = false;
        Title = string.Empty;
        Subtitle = null;
        Pill1 = Pill2 = Pill3 = null;
        HasPoe = false;
        Note = null;
        Icon = TraceIconKind.None;
        Connector = TraceConnectorStyle.Hidden;
        Cable = null;
        CableText = null;
    }
}

/// <summary>
/// Transforma un <see cref="PortTraceDto"/> en un modelo plano de 4 filas
/// (RackDevice → PatchPanel → WallOutlet → Endpoint) más cabecera, insignia y aviso.
/// Clase pura sin tipos de WinUI: reutiliza siempre las mismas 4 instancias de
/// <see cref="TraceSlotModel"/> para no reservar memoria en cada hover.
/// </summary>
public sealed class TraceHopPresenter
{
    /// <summary>Número de filas de salto preparadas.</summary>
    public const int SlotCount = 4;

    /// <summary>Texto del marcador de origen ausente (sin latiguillo).</summary>
    public const string MissingRackDeviceText = "Sin latiguillo hacia switch";

    /// <summary>Texto del marcador de patch panel ausente.</summary>
    public const string MissingPatchPanelText = "Sin patch panel";

    /// <summary>Texto del marcador de roseta ausente.</summary>
    public const string MissingWallOutletText = "Sin roseta asociada";

    /// <summary>Texto del marcador de equipo final ausente.</summary>
    public const string MissingEndpointText = "Sin equipo conectado";

    /// <summary>Nota al pie de un puerto libre.</summary>
    public const string FreeNoteText = "No hay cadena física: el puerto está libre.";

    private static readonly string[] MissingTexts =
    {
        MissingRackDeviceText, MissingPatchPanelText, MissingWallOutletText, MissingEndpointText,
    };

    private static readonly TraceIconKind[] SlotDefaultIcons =
    {
        TraceIconKind.Switch, TraceIconKind.PatchPanel, TraceIconKind.WallOutlet, TraceIconKind.EndpointPc,
    };

    private readonly TraceSlotModel[] _slots = { new(), new(), new(), new() };
    private readonly TraceHopDto?[] _placed = new TraceHopDto?[SlotCount];

    /// <summary>Las 4 filas de salto, siempre las mismas instancias.</summary>
    public IReadOnlyList<TraceSlotModel> Slots => _slots;

    /// <summary>Hay traza que pintar.</summary>
    public bool HasTrace { get; private set; }

    /// <summary>Título de cabecera: el puerto consultado (mono).</summary>
    public string HeaderTitle { get; private set; } = string.Empty;

    /// <summary>Tipo de insignia de estado.</summary>
    public TraceBadgeKind Badge { get; private set; }

    /// <summary>Texto de la insignia de estado.</summary>
    public string BadgeText { get; private set; } = string.Empty;

    /// <summary>Texto de la banda de aviso, o nulo si no se muestra.</summary>
    public string? WarningText { get; private set; }

    /// <summary>Se muestra la nota de puerto libre.</summary>
    public bool ShowFreeNote { get; private set; }

    /// <summary>Recalcula el modelo para una traza. Con <c>null</c> deja todo oculto.</summary>
    /// <param name="trace">Traza del puerto, o nulo.</param>
    public void Present(PortTraceDto? trace)
    {
        ResetModel();
        if (trace is null || trace.Hops.Count == 0)
        {
            return;
        }

        HasTrace = true;
        var hops = trace.Hops;
        HeaderTitle = SelectHeaderHop(trace).Title;

        if (trace.Completeness == TraceCompleteness.Free)
        {
            PresentFree(hops[0]);
            return;
        }

        if (IsUplink(hops))
        {
            PresentUplink(hops[0], hops[1]);
            return;
        }

        PresentChain(trace);
    }

    /// <summary>Deja las 4 filas, la cabecera, la insignia y el aviso en su estado vacío.</summary>
    private void ResetModel()
    {
        for (var i = 0; i < SlotCount; i++)
        {
            _slots[i].Reset();
            _placed[i] = null;
        }

        HasTrace = false;
        HeaderTitle = string.Empty;
        Badge = TraceBadgeKind.None;
        BadgeText = string.Empty;
        WarningText = null;
        ShowFreeNote = false;
    }

    /// <summary>
    /// Salto que da título a la cabecera: el puerto consultado. Si se consulta desde el panel (simetría),
    /// la traza informa del equipo activo emparejado y el puerto es el salto de panel.
    /// </summary>
    private static TraceHopDto SelectHeaderHop(PortTraceDto trace)
    {
        var hops = trace.Hops;
        return trace.PatchedDevicePortId is not null && hops.Count > 1 && hops[1].Kind == TraceHopKind.PatchPanel
            ? hops[1]
            : hops[0];
    }

    private static bool IsUplink(IReadOnlyList<TraceHopDto> hops) =>
        hops.Count == 2 && hops[0].Kind == TraceHopKind.RackDevice && hops[1].Kind == TraceHopKind.RackDevice;

    private void PresentFree(TraceHopDto origin)
    {
        Fill(_slots[0], origin);
        Badge = TraceBadgeKind.Free;
        BadgeText = "Puerto libre";
        ShowFreeNote = true;
    }

    private void PresentUplink(TraceHopDto origin, TraceHopDto partner)
    {
        Fill(_slots[0], origin);
        Fill(_slots[1], partner);
        _slots[0].Connector = TraceConnectorStyle.Solid;
        SetCable(_slots[0], partner.IncomingCable);
        Badge = TraceBadgeKind.Uplink;
        BadgeText = "Uplink SFP+";
    }

    /// <summary>Cadena normal: cada salto ocupa la fila de su tipo; los ausentes se marcan si la cadena está incompleta.</summary>
    private void PresentChain(PortTraceDto trace)
    {
        PlaceHopsBySlot(trace.Hops);
        var last = FillSlots(trace.Completeness == TraceCompleteness.Complete);
        ApplyConnectors(last);
        ApplyBadge(trace);
    }

    /// <summary>Coloca cada salto en la fila de su tipo (el primero de cada tipo gana).</summary>
    private void PlaceHopsBySlot(IReadOnlyList<TraceHopDto> hops)
    {
        for (var i = 0; i < hops.Count; i++)
        {
            var slot = (int)hops[i].Kind;
            if ((uint)slot < SlotCount && _placed[slot] is null)
            {
                _placed[slot] = hops[i];
            }
        }
    }

    /// <summary>Rellena las filas presentes y, si la cadena no es completa, los marcadores de ausencia.</summary>
    /// <returns>Índice de la última fila visible, o -1.</returns>
    private int FillSlots(bool complete)
    {
        var last = -1;
        for (var i = 0; i < SlotCount; i++)
        {
            var model = _slots[i];
            if (_placed[i] is { } hop)
            {
                Fill(model, hop);
                last = i;
            }
            else if (!complete)
            {
                model.IsVisible = true;
                model.IsMissing = true;
                model.Title = MissingTexts[i];
                model.Icon = SlotDefaultIcons[i];
                last = i;
            }
        }

        return last;
    }

    /// <summary>Conectores: continuo si ambos extremos existen; discontinuo si alguno falta.</summary>
    private void ApplyConnectors(int last)
    {
        for (var i = 0; i < last; i++)
        {
            var a = _slots[i];
            var b = _slots[i + 1];
            if (!a.IsVisible || !b.IsVisible)
            {
                continue;
            }

            a.Connector = a.IsMissing || b.IsMissing ? TraceConnectorStyle.Dashed : TraceConnectorStyle.Solid;
            if (a.Connector == TraceConnectorStyle.Solid)
            {
                SetCable(a, _placed[i + 1]?.IncomingCable);
            }
        }
    }

    /// <summary>Insignia y aviso según la completitud de la cadena.</summary>
    private void ApplyBadge(PortTraceDto trace)
    {
        switch (trace.Completeness)
        {
            case TraceCompleteness.Complete:
                Badge = TraceBadgeKind.Complete;
                BadgeText = "Completa";
                WarningText = LocalizeWarning(trace.WarningMessage);
                break;
            case TraceCompleteness.MissingPatchCord:
                SetIncomplete("Sin latiguillo", LocalizeWarning(trace.WarningMessage) ?? MissingRackDeviceText);
                break;
            case TraceCompleteness.NoWallOutlet:
                SetIncomplete("Sin roseta", LocalizeWarning(trace.WarningMessage) ?? MissingWallOutletText);
                break;
            case TraceCompleteness.NoEndpoint:
                SetIncomplete("Sin equipo", LocalizeWarning(trace.WarningMessage) ?? MissingEndpointText);
                break;
        }
    }

    /// <summary>Sustituye el texto neutro de cable averiado por <c>Trace_FaultyCable</c> en la cultura de la UI (ORC-271).</summary>
    public static string? LocalizeWarning(string? warning) => warning?.Replace(
        TraceResolutionResult.FaultyCableText,
        UiText.Get("Trace_FaultyCable", TraceResolutionResult.FaultyCableText),
        StringComparison.Ordinal);

    private void SetIncomplete(string badgeText, string warningText)
    {
        Badge = TraceBadgeKind.Incomplete;
        BadgeText = badgeText;
        WarningText = warningText;
    }

    /// <summary>Etiqueta del cable cableado estructurado (trazo discontinuo).</summary>
    public const string StructuredCableText = "↓ Estructurado · discontinuo";

    /// <summary>Etiqueta del latiguillo (trazo continuo).</summary>
    public const string PatchCableText = "↓ Latiguillo · continuo";

    /// <summary>Etiqueta del latiguillo de usuario (trazo continuo).</summary>
    public const string UserDropCableText = "↓ Latiguillo usuario · continuo";

    private static void SetCable(TraceSlotModel model, CableVisualDto? cable)
    {
        model.Cable = cable;
        model.CableText = cable?.Kind switch
        {
            null => null,
            TopologyConnectionKind.StructuredCabling => StructuredCableText,
            TopologyConnectionKind.UserDrop => UserDropCableText,
            _ => PatchCableText,
        };
    }

    private static void Fill(TraceSlotModel model, TraceHopDto hop)
    {
        model.IsVisible = true;
        model.IsMissing = false;
        model.Title = hop.Title;
        model.Subtitle = string.IsNullOrEmpty(hop.Subtitle) ? null : hop.Subtitle;
        model.Icon = IconFor(hop);

        var pillCount = 0;
        string? note = null;
        var details = hop.Details;
        for (var i = 0; i < details.Count; i++)
        {
            var d = details[i];
            if (string.IsNullOrEmpty(d))
            {
                continue;
            }

            if (d == "PoE")
            {
                model.HasPoe = true;
                continue;
            }

            // En el equipo final solo IP y MAC van en píldora mono; el resto (usuario/puesto) es nota.
            var isPill = hop.Kind != TraceHopKind.Endpoint
                || d.StartsWith("IP ", StringComparison.Ordinal)
                || d.StartsWith("MAC ", StringComparison.Ordinal);

            if (isPill && pillCount < 3)
            {
                switch (pillCount++)
                {
                    case 0: model.Pill1 = d; break;
                    case 1: model.Pill2 = d; break;
                    default: model.Pill3 = d; break;
                }
            }
            else
            {
                note = note is null ? d : string.Concat(note, " · ", d);
            }
        }

        model.Note = note;
    }

    private static TraceIconKind IconFor(TraceHopDto hop) => hop.Kind switch
    {
        TraceHopKind.RackDevice => LooksLikeRouter(hop.Title) ? TraceIconKind.Router : TraceIconKind.Switch,
        TraceHopKind.PatchPanel => TraceIconKind.PatchPanel,
        TraceHopKind.WallOutlet => TraceIconKind.WallOutlet,
        TraceHopKind.Endpoint => EndpointIcon(hop.Subtitle),
        _ => TraceIconKind.None,
    };

    // El DTO no trae DeviceKind: se deduce del nombre (convención RT-/GW-/Router).
    private static bool LooksLikeRouter(string title) =>
        title.StartsWith("RT", StringComparison.OrdinalIgnoreCase)
        || title.StartsWith("GW", StringComparison.OrdinalIgnoreCase)
        || title.Contains("Router", StringComparison.OrdinalIgnoreCase);

    // ORC-236: la etiqueta del DTO sale de EndpointKindCatalog (PortTraceDtoBuilder/MockTraceResolver); se resuelve el tipo
    // con el mismo catálogo (admite también las etiquetas históricas «PC», «Impresora»…). Los tipos de hostelería usan el
    // icono genérico en el tooltip de traza.
    private static TraceIconKind EndpointIcon(string? kindLabel) => kindLabel switch
    {
        "PC" => TraceIconKind.EndpointPc,
        "Punto de Acceso" => TraceIconKind.EndpointAp,
        "Cámara IP" => TraceIconKind.EndpointCamera,
        "Impresora" => TraceIconKind.EndpointPrinter,
        _ => RackPulse.Contracts.Catalogs.EndpointKindCatalog.FromLabel(kindLabel) switch
        {
            RackPulse.Contracts.EndpointKind.Pc => TraceIconKind.EndpointPc,
            RackPulse.Contracts.EndpointKind.AccessPoint => TraceIconKind.EndpointAp,
            RackPulse.Contracts.EndpointKind.IpCamera => TraceIconKind.EndpointCamera,
            RackPulse.Contracts.EndpointKind.Printer => TraceIconKind.EndpointPrinter,
            _ => TraceIconKind.EndpointOther,
        },
    };
}
