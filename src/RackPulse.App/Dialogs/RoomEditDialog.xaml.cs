using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Alta de sala rectangular (P1 · ORC-207) con <see cref="ISiteCommandService.CreateRoomAsync"/>. La geometría se pide en
/// metros y se convierte con la escala de la planta; se valida que quede dentro del plano y que el nombre no sea el
/// reservado <c>DEFAULT</c>. Los errores se muestran en la InfoBar sin cerrar el diálogo; con éxito la sala queda en
/// <see cref="Created"/>. Antes de <c>ShowAsync()</c> el llamador fija <see cref="ContentDialog.XamlRoot"/> y espera
/// <see cref="InitializeAsync"/>.
/// </summary>
public sealed partial class RoomEditDialog : ContentDialog
{
    /// <summary>Nombre reservado de la sala por defecto de cada planta.</summary>
    public const string ReservedDefaultName = "DEFAULT";

    /// <summary>Categorías propuestas (el combo es editable).</summary>
    public static readonly IReadOnlyList<string> Categories = new[] { "CPD / Racks", "Oficinas", "Comunicaciones", "Almacén", "Sala de reuniones", "Otros" };

    private readonly ISiteCommandService _commands;
    private readonly ISiteQueryService _queries;
    private FloorId? _preferredFloor;
    private FloorDto? _floor;

    /// <param name="commands">Servicio de comandos de locales.</param>
    /// <param name="queries">Consulta de locales y plantas.</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public RoomEditDialog(ISiteCommandService commands, ISiteQueryService queries, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        InitializeComponent();
        RequestedTheme = theme;
        foreach (var category in Categories)
        {
            CategoryCombo.Items.Add(category);
        }

        CategoryCombo.SelectedIndex = 0;
        XBox.Value = 1;
        YBox.Value = 1;
        WBox.Value = 8;
        HBox.Value = 6;
    }

    /// <summary>Sala creada, o nulo si se canceló.</summary>
    public RoomDto? Created { get; private set; }

    /// <summary>Carga los locales y preselecciona local y planta.</summary>
    /// <param name="siteId">Local, o nulo.</param>
    /// <param name="floorId">Planta, o nulo (la más baja del local).</param>
    /// <returns>Tarea.</returns>
    public async Task InitializeAsync(SiteId? siteId, FloorId? floorId)
    {
        _preferredFloor = floorId;
        var sites = await _queries.GetSitesAsync().ConfigureAwait(true);
        if (siteId is null && floorId is { } fid)
        {
            foreach (var site in sites)
            {
                var floors = await _queries.GetFloorsAsync(site.Id).ConfigureAwait(true);
                if (floors.Any(f => f.Id == fid))
                {
                    siteId = site.Id;
                    break;
                }
            }
        }

        SiteCombo.Items.Clear();
        var index = -1;
        foreach (var site in sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (siteId is { } wanted && site.Id == wanted)
            {
                index = SiteCombo.Items.Count;
            }

            SiteCombo.Items.Add(new ComboBoxItem { Content = site.Name, Tag = site.Id });
        }

        if (SiteCombo.Items.Count == 0)
        {
            CommandFeedback.ShowError(ErrorBar, "Primero crea un local y una planta.");
            IsPrimaryButtonEnabled = false;
            return;
        }

        SiteCombo.SelectedIndex = index >= 0 ? index : 0;
    }

    /// <summary>Rectángulo (px) de una sala dada en metros, o el error si no cabe en el plano.</summary>
    /// <param name="floor">Planta.</param>
    /// <param name="xM">X (m).</param>
    /// <param name="yM">Y (m).</param>
    /// <param name="wM">Ancho (m).</param>
    /// <param name="hM">Fondo (m).</param>
    /// <param name="error">Error, o nulo.</param>
    /// <returns>Contorno de 4 vértices en px, o nulo.</returns>
    public static IReadOnlyList<PlanPoint>? BuildOutline(FloorDto floor, double xM, double yM, double wM, double hM, out string? error)
    {
        ArgumentNullException.ThrowIfNull(floor);
        error = null;
        if (new[] { xM, yM, wM, hM }.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
        {
            error = "Indica posición y tamaño de la sala.";
            return null;
        }

        if (xM < 0 || yM < 0 || wM <= 0 || hM <= 0)
        {
            error = "La posición no puede ser negativa y el tamaño debe ser positivo.";
            return null;
        }

        var s = floor.PxPerMeter > 0 ? floor.PxPerMeter : 1;
        double x = xM * s, y = yM * s, w = wM * s, h = hM * s;
        const double Epsilon = 0.5;
        if (x + w > floor.PlanWidthPx + Epsilon || y + h > floor.PlanHeightPx + Epsilon)
        {
            error = string.Create(CultureInfo.CurrentCulture,
                $"La sala se sale del plano ({floor.PlanWidthPx / s:0.#} × {floor.PlanHeightPx / s:0.#} m).");
            return null;
        }

        return new[] { new PlanPoint(x, y), new PlanPoint(x + w, y), new PlanPoint(x + w, y + h), new PlanPoint(x, y + h) };
    }

    /// <summary>Indica si el nombre es el reservado de la sala por defecto.</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Verdadero si está reservado.</returns>
    public static bool IsReservedName(string? name) =>
        string.Equals(name?.Trim(), ReservedDefaultName, StringComparison.OrdinalIgnoreCase);

    private SiteId? SelectedSiteId => (SiteCombo.SelectedItem as ComboBoxItem)?.Tag is SiteId id ? id : null;

    private async void SiteCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedSiteId is not { } siteId)
        {
            return;
        }

        try
        {
            var floors = await _queries.GetFloorsAsync(siteId).ConfigureAwait(true);
            if (SelectedSiteId != siteId)
            {
                return;
            }

            FloorCombo.Items.Clear();
            var index = -1;
            foreach (var floor in floors.OrderBy(f => f.Level))
            {
                if (_preferredFloor is { } wanted && floor.Id == wanted)
                {
                    index = FloorCombo.Items.Count;
                }

                FloorCombo.Items.Add(new ComboBoxItem { Content = floor.Name, Tag = floor });
            }

            _preferredFloor = null;
            if (FloorCombo.Items.Count == 0)
            {
                _floor = null;
                UpdateGeometryHint();
                CommandFeedback.Show(ErrorBar, InfoBarSeverity.Warning, "Sin plantas", "Este local aún no tiene plantas: crea una antes de añadir salas.");
                return;
            }

            CommandFeedback.Clear(ErrorBar);
            FloorCombo.SelectedIndex = index >= 0 ? index : 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RoomEditDialog: no se pudieron cargar las plantas: {ex}");
        }
    }

    private void FloorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _floor = (FloorCombo.SelectedItem as ComboBoxItem)?.Tag as FloorDto;
        if (_floor is { } floor && floor.PxPerMeter > 0)
        {
            // Mantiene los valores por defecto dentro de un plano pequeño.
            var maxW = floor.PlanWidthPx / floor.PxPerMeter;
            var maxH = floor.PlanHeightPx / floor.PxPerMeter;
            if (XBox.Value + WBox.Value > maxW)
            {
                XBox.Value = 0;
                WBox.Value = Math.Max(0.5, Math.Floor(Math.Min(8, maxW)));
            }

            if (YBox.Value + HBox.Value > maxH)
            {
                YBox.Value = 0;
                HBox.Value = Math.Max(0.5, Math.Floor(Math.Min(6, maxH)));
            }
        }

        UpdateGeometryHint();
    }

    private void Geometry_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => UpdateGeometryHint();

    private void UpdateGeometryHint()
    {
        if (GeometryHintText is null)
        {
            return;
        }

        if (_floor is not { } floor || floor.PxPerMeter <= 0)
        {
            GeometryHintText.Text = "Elige una planta para ver el tamaño del plano.";
            return;
        }

        var s = floor.PxPerMeter;
        var area = double.IsNaN(WBox.Value) || double.IsNaN(HBox.Value) ? 0 : WBox.Value * HBox.Value;
        GeometryHintText.Text = string.Create(CultureInfo.CurrentCulture,
            $"Plano: {floor.PlanWidthPx / s:0.#} × {floor.PlanHeightPx / s:0.#} m · sala: {area:0.#} m²");
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        var category = (CategoryCombo.SelectedItem as string ?? CategoryCombo.Text ?? string.Empty).Trim();
        string? error = null;
        IReadOnlyList<PlanPoint>? outline = null;
        if (_floor is null)
        {
            error = "Elige la planta de la sala.";
        }
        else if (name.Length == 0)
        {
            error = "El nombre de la sala es obligatorio.";
        }
        else if (IsReservedName(name))
        {
            error = $"«{ReservedDefaultName}» está reservado para la zona sin asignar de cada planta. Usa otro nombre.";
        }
        else
        {
            outline = BuildOutline(_floor, XBox.Value, YBox.Value, WBox.Value, HBox.Value, out error);
        }

        if (error is not null || outline is null || _floor is null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error ?? "Revisa los datos de la sala.");
            return;
        }

        var draft = new RoomDraft(_floor.Id, name, category, outline);
        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.CreateRoomAsync(draft).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Created = result.Value;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, ex.Message);
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
