using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Dialogs;

/// <summary>
/// ORC-267: diálogo «Fusionar salas». Elige la sala base (por defecto la de mayor área), precarga y permite editar los
/// metadatos de la sala resultante, resume lo que se conserva y valida la unión geométrica en vivo con
/// <see cref="RoomUnion"/>: si no forma un único espacio continuo sin huecos, avisa y deshabilita la acción.
/// </summary>
public sealed partial class RoomMergeDialog : ContentDialog
{
    private readonly IReadOnlyList<RoomDto> _rooms;
    private readonly FloorPlanDto _plan;
    private readonly double _tolerancePx;
    private bool _loading;

    /// <summary>Petición lista para enviar (solo con el botón primario).</summary>
    public RoomMergeDraft? Draft { get; private set; }

    /// <summary>Resultado de la unión geométrica calculada en vivo.</summary>
    public RoomUnionResult Union { get; private set; } = new(RoomUnionOutcome.InvalidInput, Array.Empty<PlanPoint>(), 0, 0);

    /// <param name="rooms">Salas seleccionadas, en orden de selección (≥ 2, ninguna DEFAULT).</param>
    /// <param name="plan">Plano actual (para contar racks, rosetas, equipos y mobiliario).</param>
    /// <param name="tolerancePx">Tolerancia geométrica en px (se acota a [0,01; 10]).</param>
    /// <param name="theme">Tema real de la página.</param>
    public RoomMergeDialog(IReadOnlyList<RoomDto> rooms, FloorPlanDto plan, double tolerancePx, ElementTheme theme)
    {
        _rooms = rooms ?? throw new ArgumentNullException(nameof(rooms));
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _tolerancePx = double.IsFinite(tolerancePx) ? Math.Clamp(tolerancePx, RoomUnion.MinTolerancePx, RoomUnion.MaxTolerancePx) : 1.0;
        InitializeComponent();
        RequestedTheme = theme;
        ApplyTexts();

        foreach (var info in RoomCategoryCatalog.All)
        {
            CategoryCombo.Items.Add(info.Label(UiCulture.CurrentLanguage));
        }

        _loading = true;
        foreach (var room in _rooms)
        {
            BaseCombo.Items.Add(room.Name);
        }

        // Base por defecto: mayor área; desempate por orden de selección (el primero gana).
        var best = 0;
        for (var i = 1; i < _rooms.Count; i++)
        {
            if (RoomGeometryHelper.Area(_rooms[i].Outline) > RoomGeometryHelper.Area(_rooms[best].Outline) + 1e-9)
            {
                best = i;
            }
        }

        BaseCombo.SelectedIndex = best;
        _loading = false;
        LoadBaseMetadata();
        Refresh();

        NameBox.TextChanged += (_, _) => Refresh();
    }

    /// <summary>Valores del resumen (AutoVerify).</summary>
    internal IReadOnlyDictionary<string, string> SummaryValues => new Dictionary<string, string>
    {
        ["rooms"] = RoomsValue.Text,
        ["area"] = AreaValue.Text,
        ["racks"] = RacksValue.Text,
        ["outlets"] = OutletsValue.Text,
        ["endpoints"] = EndpointsValue.Text,
        ["furniture"] = FurnitureValue.Text,
    };

    /// <summary>Nota de protección de la sala DEFAULT (AutoVerify).</summary>
    internal string DefaultRuleMessage => DefaultRuleText.Text;

    /// <summary>Indica si el aviso geométrico no destructivo está visible (AutoVerify).</summary>
    internal bool GeometryWarningVisible => GeometryBar.IsOpen;

    private RoomDto BaseRoom => _rooms[Math.Max(0, BaseCombo.SelectedIndex)];

    private static string T(string key, string fallback) => UiText.Get(key, fallback);

    private void ApplyTexts()
    {
        Title = T("RoomMerge_Title", "Fusionar salas");
        PrimaryButtonText = T("RoomMerge_Primary", "Fusionar");
        CloseButtonText = T("RoomMerge_Close", "Cancelar");
        DescriptionText.Text = T("RoomMerge_Description", "Las salas seleccionadas se unen en una sola. La sala base conserva su identidad y recibe todos los racks, rosetas y mobiliario de las demás.");
        BaseLabel.Text = T("RoomMerge_BaseRoom", "Sala base");
        NameLabel.Text = T("RoomMerge_Name", "Nombre *");
        CodeLabel.Text = T("RoomMerge_Code", "Código");
        CategoryLabel.Text = T("RoomMerge_Category", "Categoría / uso");
        ResponsibleLabel.Text = T("RoomMerge_Responsible", "Persona responsable");
        NotesLabel.Text = T("RoomMerge_Notes", "Notas");
        SummaryHeader.Text = T("RoomMerge_Summary", "Se conservarán y reasignarán a la sala resultante");
        RoomsLabel.Text = T("RoomMerge_Rooms", "Salas a fusionar");
        AreaLabel.Text = T("RoomMerge_Area", "Área resultante");
        RacksLabel.Text = T("RoomMerge_Racks", "Racks");
        OutletsLabel.Text = T("RoomMerge_Outlets", "Rosetas / chinchetas");
        EndpointsLabel.Text = T("RoomMerge_Endpoints", "Dispositivos / endpoints");
        FurnitureLabel.Text = T("RoomMerge_Furniture", "Mobiliario");
        DefaultRuleText.Text = T("RoomMerge_DefaultRule", "La sala DEFAULT nunca se fusiona ni se elimina.");
    }

    private void LoadBaseMetadata()
    {
        var room = BaseRoom;
        _loading = true;
        NameBox.Text = room.Name ?? string.Empty;
        CodeBox.Text = room.Code ?? string.Empty;
        NotesBox.Text = room.Notes ?? string.Empty;
        ResponsibleBox.Text = room.ResponsiblePerson ?? string.Empty;
        var category = RoomCategoryCatalog.Label(room.Category, UiCulture.CurrentLanguage).Trim();
        if (category.Length > 0 && !CategoryCombo.Items.OfType<string>().Contains(category, StringComparer.CurrentCultureIgnoreCase))
        {
            CategoryCombo.Items.Add(category);
        }

        if (category.Length == 0)
        {
            CategoryCombo.SelectedItem = null;
            CategoryCombo.Text = string.Empty;
        }
        else
        {
            CategoryCombo.SelectedItem = CategoryCombo.Items.OfType<string>().First(c => string.Equals(c, category, StringComparison.CurrentCultureIgnoreCase));
        }

        _loading = false;
    }

    private void BaseCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        LoadBaseMetadata();
        Refresh();
    }

    /// <summary>Recalcula la unión y el resumen; avisa (sin destruir nada) si no es válida.</summary>
    private void Refresh()
    {
        if (_loading)
        {
            return;
        }

        var ids = _rooms.Select(r => r.Id).ToHashSet();
        var ordered = new List<RoomDto> { BaseRoom };
        ordered.AddRange(_rooms.Where(r => r.Id != BaseRoom.Id));
        Union = RoomUnion.Union(ordered.Select(r => r.Outline).ToArray(), _tolerancePx);

        var racks = _plan.Racks.Count(r => r.RoomId is { } id && ids.Contains(id));
        var outletList = _plan.Outlets.Where(o => o.RoomId is { } id && ids.Contains(id)).ToArray();
        var furniture = (_plan.Furniture ?? Array.Empty<FurnitureDto>()).Count(f => f.RoomId is { } id && ids.Contains(id));
        var pxPerMeter = _plan.PxPerMeter > 0 ? _plan.PxPerMeter : 50;
        RoomsValue.Text = _rooms.Count.ToString(CultureInfo.CurrentCulture);
        RacksValue.Text = racks.ToString(CultureInfo.CurrentCulture);
        OutletsValue.Text = outletList.Length.ToString(CultureInfo.CurrentCulture);
        EndpointsValue.Text = outletList.Count(o => !string.IsNullOrWhiteSpace(o.EndpointName)).ToString(CultureInfo.CurrentCulture);
        FurnitureValue.Text = furniture.ToString(CultureInfo.CurrentCulture);
        AreaValue.Text = Union.Outcome == RoomUnionOutcome.Ok
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.##} m²", RoomGeometryHelper.Area(Union.Outline) / (pxPerMeter * pxPerMeter))
            : "—";

        if (Union.Outcome == RoomUnionOutcome.Ok)
        {
            GeometryBar.IsOpen = false;
        }
        else
        {
            GeometryBar.Title = T("RoomMerge_GeometryTitle", "Las salas no se pueden fusionar");
            GeometryBar.Message = Union.Outcome == RoomUnionOutcome.HasHoles
                ? T("RoomMerge_Holes", "La fusión dejaría un hueco interior. Las salas deben tocarse o solaparse formando un único espacio continuo sin huecos.")
                : T("RoomMerge_Disjoint", "Las salas deben tocarse o solaparse formando un único espacio continuo sin huecos.");
            GeometryBar.IsOpen = true;
        }

        IsPrimaryButtonEnabled = Union.Outcome == RoomUnionOutcome.Ok && !string.IsNullOrWhiteSpace(NameBox.Text);
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var name = NameBox.Text?.Trim() ?? string.Empty;
        string? error = null;
        if (name.Length == 0)
        {
            error = T("RoomMerge_NameRequired", "El nombre de la sala es obligatorio.");
        }
        else if (RoomEditDialog.IsReservedName(name))
        {
            error = T("RoomMerge_NameReserved", "Ese nombre está reservado para la sala DEFAULT.");
        }
        else if (_plan.Rooms.Any(r => !_rooms.Any(s => s.Id == r.Id) && string.Equals(r.Name, name, StringComparison.Ordinal)))
        {
            error = T("RoomMerge_NameTaken", "Ya existe otra sala con ese nombre en la planta.");
        }
        else if (Union.Outcome != RoomUnionOutcome.Ok)
        {
            error = T("RoomMerge_Disjoint", "Las salas deben tocarse o solaparse formando un único espacio continuo sin huecos.");
        }

        if (error is not null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error);
            return;
        }

        var category = RoomCategoryCatalog.ToCanonical(CategoryCombo.SelectedItem as string ?? CategoryCombo.Text ?? string.Empty);
        Draft = new RoomMergeDraft(
            _rooms.Select(r => r.Id).ToArray(),
            BaseRoom.Id,
            name,
            CodeBox.Text?.Trim() ?? string.Empty,
            category,
            NotesBox.Text?.Trim() ?? string.Empty,
            ResponsibleBox.Text?.Trim() ?? string.Empty,
            _tolerancePx);
    }
}
