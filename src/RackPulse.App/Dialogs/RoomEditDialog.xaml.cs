using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Alta de sala rectangular (P1 · ORC-207) con <see cref="ISiteCommandService.CreateRoomAsync"/>. La geometría se pide en
/// metros y se convierte con la escala de la planta; se valida que quede dentro del plano y que el nombre no sea el
/// reservado <c>DEFAULT</c>. Los errores se muestran en la InfoBar sin cerrar el diálogo; con éxito la sala queda en
/// <see cref="Created"/>. Antes de <c>ShowAsync()</c> el llamador fija <see cref="ContentDialog.XamlRoot"/> y espera
/// <see cref="InitializeAsync"/>.
/// P3 · ORC-228: campo «Persona responsable»; vacío = hereda el de la planta (el texto auxiliar muestra cuál).
/// </summary>
public sealed partial class RoomEditDialog : ContentDialog
{
    /// <summary>Nombre reservado de la sala por defecto de cada planta.</summary>
    public const string ReservedDefaultName = "DEFAULT";

    /// <summary>
    /// Categorías propuestas: valores canónicos guardados (ORC-236: <see cref="RoomCategoryCatalog"/>; heredadas + hostelería
    /// y oficina). El combo es editable y muestra las etiquetas localizadas; un valor personalizado se conserva tal cual.
    /// </summary>
    public static readonly IReadOnlyList<string> Categories = RoomCategoryCatalog.All.Select(c => c.CanonicalValue).ToArray();

    private readonly ISiteCommandService _commands;
    private readonly ISiteQueryService _queries;
    private FloorId? _preferredFloor;
    private FloorDto? _floor;

    // P1 · ORC-212: geometría dibujada en el plano (rectángulo o polígono) en lugar del alta numérica.
    private RoomShapeKind? _presetKind;
    private IReadOnlyList<PlanPoint>? _presetOutline;
    private PlanRect _presetRectMeters;
    private IReadOnlyList<RoomDto> _otherRooms = Array.Empty<RoomDto>();
    private bool _applyingPreset;
    private double _presetScale = 1;

    /// <param name="commands">Servicio de comandos de locales.</param>
    /// <param name="queries">Consulta de locales y plantas.</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public RoomEditDialog(ISiteCommandService commands, ISiteQueryService queries, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        InitializeComponent();
        RequestedTheme = theme;
        // ORC-236: etiquetas localizadas; al guardar se convierten al valor canónico (RoomCategoryCatalog.ToCanonical).
        foreach (var info in RoomCategoryCatalog.All)
        {
            CategoryCombo.Items.Add(info.Label(RackPulse.App.Services.UiCulture.CurrentLanguage));
        }

        CategoryCombo.SelectedIndex = 0;
        XBox.Value = 1;
        YBox.Value = 1;
        WBox.Value = 8;
        HBox.Value = 6;
    }

    /// <summary>Indica si el diálogo usa una forma dibujada en el plano.</summary>
    public bool HasPresetGeometry => _presetOutline is not null;

    /// <summary>
    /// P1 · ORC-212: pre-rellena el diálogo con la forma dibujada en el plano. Con un rectángulo, X/Y/ancho/fondo quedan
    /// editables con sus medidas en metros; con un polígono se usa el contorno tal cual. Local y planta quedan fijados a
    /// la planta del plano. Si la forma solapa con otras salas, se exige marcar la confirmación explícita.
    /// Llamar después de <see cref="InitializeAsync"/>.
    /// </summary>
    /// <param name="kind">Forma.</param>
    /// <param name="outline">Contorno (px de plano).</param>
    /// <param name="pxPerMeter">Escala de la planta.</param>
    /// <param name="otherRooms">Salas existentes de la planta (para recalcular solapes).</param>
    public void PresetGeometry(RoomShapeKind kind, IReadOnlyList<PlanPoint> outline, double pxPerMeter, IReadOnlyList<RoomDto> otherRooms)
    {
        ArgumentNullException.ThrowIfNull(outline);
        _presetKind = kind;
        _presetOutline = outline.ToArray();
        _otherRooms = otherRooms ?? Array.Empty<RoomDto>();
        Title = kind == RoomShapeKind.Rectangle ? "Nueva sala · rectángulo" : "Nueva sala · polígono";
        DescriptionText.Text = kind == RoomShapeKind.Rectangle
            ? "Sala dibujada en el plano. Ajusta nombre, categoría y, si quieres, las medidas. Podrás editar sus vértices después con «Editar salas»."
            : "Sala poligonal dibujada en el plano. Ponle nombre y categoría. Podrás editar sus vértices después con «Editar salas».";
        SiteCombo.IsEnabled = false;
        FloorCombo.IsEnabled = false;
        ShapePanel.Visibility = Visibility.Visible;
        ShapeKindText.Text = kind == RoomShapeKind.Rectangle ? "Rectángulo" : "Polígono";

        var s = _presetScale = pxPerMeter > 0 ? pxPerMeter : 1;
        if (kind == RoomShapeKind.Rectangle)
        {
            var box = RoomGeometryHelper.ComputeBoundingBox(outline);
            _presetRectMeters = new PlanRect(box.X / s, box.Y / s, box.Width / s, box.Height / s);
            _applyingPreset = true;
            XBox.Value = Math.Round(_presetRectMeters.X, 2);
            YBox.Value = Math.Round(_presetRectMeters.Y, 2);
            WBox.Value = Math.Round(_presetRectMeters.Width, 2);
            HBox.Value = Math.Round(_presetRectMeters.Height, 2);
            _applyingPreset = false;
            GeometryPanel.Visibility = Visibility.Visible;
        }
        else
        {
            GeometryPanel.Visibility = Visibility.Collapsed;
        }

        UpdatePresetInfo();
    }

    /// <summary>Sala creada, o nulo si se canceló.</summary>
    public RoomDto? Created { get; private set; }

    // P1 · ORC-231: modo edición de una sala existente (nombre y categoría; el contorno se conserva intacto).
    private RoomDto? _editRoom;

    /// <summary>Indica si el diálogo está en modo edición (<see cref="InitializeForEditAsync"/>).</summary>
    public bool IsEditMode => _editRoom is not null;

    /// <summary>Sala actualizada tras «Guardar cambios», o nulo si se canceló.</summary>
    public RoomDto? Updated { get; private set; }

    /// <summary>
    /// P1 · ORC-231: prepara el diálogo para editar <paramref name="room"/>. Precarga nombre y categoría, fija local y
    /// planta (la sala no cambia de planta) y oculta las medidas: el contorno existente (rectángulo o polígono dibujado en
    /// el editor) se envía tal cual a <see cref="ISiteCommandService.UpdateRoomAsync"/>. La sala <c>DEFAULT</c> no se
    /// puede editar: el diálogo lo indica y deshabilita «Guardar cambios». Sustituye a <see cref="InitializeAsync"/>.
    /// </summary>
    /// <param name="room">Sala a editar.</param>
    /// <returns>Tarea.</returns>
    public async Task InitializeForEditAsync(RoomDto room)
    {
        ArgumentNullException.ThrowIfNull(room);
        _editRoom = room;
        Title = "Editar sala";
        PrimaryButtonText = "Guardar cambios";
        DescriptionText.Text = "Cambia el nombre o la categoría de la sala. El contorno no se modifica: ajusta sus vértices con «Editar salas» en el editor de planos.";
        GeometryPanel.Visibility = Visibility.Collapsed;
        OverlapPanel.Visibility = Visibility.Collapsed;

        NameBox.Text = room.Name ?? string.Empty;
        ResponsibleBox.Text = room.ResponsiblePerson ?? string.Empty;
        CodeBox.Text = room.Code ?? string.Empty;
        NotesBox.Text = room.Notes ?? string.Empty;
        // ORC-236: categoría conocida → su etiqueta localizada; valor personalizado desconocido → tal cual (se conserva).
        var category = RoomCategoryCatalog.Label(room.Category, RackPulse.App.Services.UiCulture.CurrentLanguage).Trim();
        if (category.Length > 0 && !CategoryCombo.Items.OfType<string>().Contains(category, StringComparer.CurrentCultureIgnoreCase))
        {
            CategoryCombo.Items.Add(category);
        }

        CategoryCombo.SelectedItem = category.Length == 0
            ? null
            : CategoryCombo.Items.OfType<string>().First(c => string.Equals(c, category, StringComparison.CurrentCultureIgnoreCase));
        if (category.Length == 0)
        {
            CategoryCombo.Text = string.Empty;
        }

        // Forma actual, solo informativa.
        if (room.Outline is { Count: >= 3 } outline)
        {
            ShapePanel.Visibility = Visibility.Visible;
            ShapeKindText.Text = room.ShapeKind == RoomShapeKind.Rectangle ? "Rectángulo" : "Polígono";
            ShapeInfoText.Text = string.Create(CultureInfo.CurrentCulture, $"{outline.Count} vértices · se conserva el contorno actual");
        }
        else
        {
            ShapePanel.Visibility = Visibility.Collapsed;
        }

        try
        {
            await InitializeAsync(null, room.FloorId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RoomEditDialog: no se pudo cargar el local de la sala: {ex}");
        }

        SiteCombo.IsEnabled = false;
        FloorCombo.IsEnabled = false;

        if (room.IsDefault || IsReservedName(room.Name))
        {
            NameBox.IsEnabled = false;
            CategoryCombo.IsEnabled = false;
            ResponsibleBox.IsEnabled = false;
            CodeBox.IsEnabled = false;
            NotesBox.IsEnabled = false;
            IsPrimaryButtonEnabled = false;
            CommandFeedback.Show(ErrorBar, InfoBarSeverity.Warning, "Sala protegida",
                $"La sala «{ReservedDefaultName}» recoge los racks y rosetas sin sala de la planta y no se puede editar.");
            return;
        }

        IsPrimaryButtonEnabled = true;
        CommandFeedback.Clear(ErrorBar);
    }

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
            // OPT-B1 (ORC-240): una consulta (plantas de la organización activa) en lugar de una por local.
            var floors = await _queries.GetAllFloorsAsync().ConfigureAwait(true);
            if (floors.FirstOrDefault(f => f.Id == fid) is { } floor && sites.Any(s => s.Id == floor.SiteId))
            {
                siteId = floor.SiteId;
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

    /// <summary>
    /// Rectángulo (px) de una sala dada en metros, o el error si los valores no son válidos. ORC-233: el lienzo es
    /// infinito, así que la posición puede ser negativa o quedar fuera del tamaño nominal del plano.
    /// </summary>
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

        if (wM <= 0 || hM <= 0)
        {
            error = "El ancho y el fondo de la sala deben ser positivos.";
            return null;
        }

        var s = floor.PxPerMeter > 0 ? floor.PxPerMeter : 1;
        double x = xM * s, y = yM * s, w = wM * s, h = hM * s;
        var outline = new[] { new PlanPoint(x, y), new PlanPoint(x + w, y), new PlanPoint(x + w, y + h), new PlanPoint(x, y + h) };
        if (!PlanCoordinates.AreValid(outline))
        {
            error = "La posición o el tamaño de la sala no son válidos.";
            return null;
        }

        return outline;
    }

    /// <summary>Indica si el nombre es el reservado de la sala por defecto.</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Verdadero si está reservado.</returns>
    public static bool IsReservedName(string? name) =>
        string.Equals(name?.Trim(), ReservedDefaultName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Texto auxiliar del campo «Persona responsable» (P3 · ORC-228) según el valor escrito y el de la planta.
    /// </summary>
    /// <param name="own">Valor escrito en el campo.</param>
    /// <param name="floorResponsible">Responsable de la planta, o nulo.</param>
    /// <returns>Texto auxiliar.</returns>
    public static string ResponsibleHint(string? own, string? floorResponsible)
    {
        var floor = ResponsiblePersonResolver.Normalize(floorResponsible);
        if (ResponsiblePersonResolver.Normalize(own) is null)
        {
            return floor is null
                ? "Sin responsable (hereda de planta): la planta tampoco tiene responsable."
                : $"Heredado de planta: {floor}";
        }

        return floor is null
            ? "Responsable propio de la sala. Vacía el campo para heredar el de la planta (ahora sin responsable)."
            : $"Responsable propio de la sala. Vacía el campo para volver a heredar el de la planta ({floor}).";
    }

    /// <summary>Marcador del campo vacío: el responsable que se heredará de la planta (P3 · ORC-228).</summary>
    /// <param name="floorResponsible">Responsable de la planta, o nulo.</param>
    /// <returns>Texto de marcador.</returns>
    public static string ResponsiblePlaceholder(string? floorResponsible)
        => ResponsiblePersonResolver.Normalize(floorResponsible) is { } floor
            ? $"Heredado de planta: {floor}"
            : "Sin responsable (hereda de planta)";

    private void ResponsibleBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateResponsibleHint();

    private void UpdateResponsibleHint()
    {
        if (ResponsibleBox is null || ResponsibleHintText is null)
        {
            return;
        }

        var floorResponsible = _floor?.ResponsiblePerson;
        ResponsibleBox.PlaceholderText = ResponsiblePlaceholder(floorResponsible);
        ResponsibleHintText.Text = ResponsibleHint(ResponsibleBox.Text, floorResponsible);
    }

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
        // ORC-233: lienzo infinito; los valores de X/Y/ancho/fondo ya no se recolocan dentro del plano nominal.
        _floor = (FloorCombo.SelectedItem as ComboBoxItem)?.Tag as FloorDto;
        UpdateGeometryHint();
        UpdatePresetInfo();
        UpdateResponsibleHint();
    }

    private void Geometry_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        UpdateGeometryHint();
        if (_presetOutline is not null && !_applyingPreset)
        {
            UpdatePresetInfo();
        }
    }

    /// <summary>Contorno que se guardará: el dibujado (o el rectángulo de las cajas si se cambiaron).</summary>
    private IReadOnlyList<PlanPoint>? EffectiveOutline(out string? error)
    {
        error = null;
        if (_presetOutline is null)
        {
            return _floor is null ? null : BuildOutline(_floor, XBox.Value, YBox.Value, WBox.Value, HBox.Value, out error);
        }

        if (_presetKind == RoomShapeKind.Rectangle && _floor is not null && RectEdited())
        {
            return BuildOutline(_floor, XBox.Value, YBox.Value, WBox.Value, HBox.Value, out error);
        }

        return _presetOutline;
    }

    private bool RectEdited() =>
        Math.Abs(XBox.Value - Math.Round(_presetRectMeters.X, 2)) > 0.001
        || Math.Abs(YBox.Value - Math.Round(_presetRectMeters.Y, 2)) > 0.001
        || Math.Abs(WBox.Value - Math.Round(_presetRectMeters.Width, 2)) > 0.001
        || Math.Abs(HBox.Value - Math.Round(_presetRectMeters.Height, 2)) > 0.001;

    private IReadOnlyList<RoomDto> CurrentOverlaps(IReadOnlyList<PlanPoint>? outline) =>
        outline is null || outline.Count < 3 ? Array.Empty<RoomDto>() : RoomGeometryHelper.FindOverlaps(outline, _otherRooms);

    private void UpdatePresetInfo()
    {
        if (_presetOutline is null || ShapeInfoText is null)
        {
            return;
        }

        var outline = EffectiveOutline(out _) ?? _presetOutline;
        var s = _presetScale;
        var box = RoomGeometryHelper.ComputeBoundingBox(outline);
        var area = RoomGeometryHelper.Area(outline) / (s * s);
        ShapeInfoText.Text = _presetKind == RoomShapeKind.Rectangle
            ? string.Create(CultureInfo.CurrentCulture, $"{box.Width / s:0.00} × {box.Height / s:0.00} m · {area:0.#} m²")
            : string.Create(CultureInfo.CurrentCulture, $"{outline.Count} vértices · {area:0.#} m² · caja {box.Width / s:0.00} × {box.Height / s:0.00} m");

        var overlaps = CurrentOverlaps(outline);
        OverlapPanel.Visibility = overlaps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (overlaps.Count > 0)
        {
            OverlapBar.Message = "Solapa con " + string.Join(", ", overlaps.Select(o => $"«{o.Name}»"))
                + ". Los racks y rosetas de la zona común podrán quedar asignados a cualquiera de ellas.";
        }
        else
        {
            AllowOverlapCheck.IsChecked = false;
        }
    }

    private void UpdateGeometryHint()
    {
        if (GeometryHintText is null)
        {
            return;
        }

        if (_floor is not { } floor || floor.PxPerMeter <= 0)
        {
            GeometryHintText.Text = "Elige una planta para ver la escala del plano.";
            return;
        }

        var s = floor.PxPerMeter;
        var area = double.IsNaN(WBox.Value) || double.IsNaN(HBox.Value) ? 0 : WBox.Value * HBox.Value;
        GeometryHintText.Text = string.Create(CultureInfo.CurrentCulture,
            $"Sala: {area:0.#} m² · imagen del plano de referencia: {floor.PlanWidthPx / s:0.#} × {floor.PlanHeightPx / s:0.#} m (el lienzo es infinito; X/Y admiten valores negativos)");
    }

    /// <summary>
    /// Guarda la edición (ORC-231). Valida de forma síncrona (antes de pedir el aplazamiento) nombre obligatorio y no
    /// reservado; después llama a <see cref="ISiteCommandService.UpdateRoomAsync"/> con la misma planta y el contorno
    /// original, mostrando en la InfoBar cualquier error del servicio (duplicado, permisos…) sin cerrar el diálogo.
    /// </summary>
    private async Task SaveEditAsync(RoomDto room, string name, string category, ContentDialogButtonClickEventArgs args)
    {
        string? error = null;
        if (room.IsDefault)
        {
            error = $"La sala «{ReservedDefaultName}» no se puede editar.";
        }
        else if (name.Length == 0)
        {
            error = "El nombre de la sala es obligatorio.";
        }
        else if (IsReservedName(name))
        {
            error = $"«{ReservedDefaultName}» está reservado para la zona sin asignar de cada planta. Usa otro nombre.";
        }
        else if (room.Outline is null || room.Outline.Count < 3)
        {
            error = "La sala no tiene un contorno válido. Redibújala en el editor de planos.";
        }

        if (error is not null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error);
            return;
        }

        // P3 · ORC-228: vacío = quitar el responsable propio (vuelve a heredar el de la planta).
        var draft = new RoomDraft(room.FloorId, name, category, room.Outline!.ToArray(), ResponsibleBox.Text?.Trim() ?? string.Empty, CodeBox.Text?.Trim() ?? string.Empty, NotesBox.Text?.Trim() ?? string.Empty);
        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.UpdateRoomAsync(room.Id, draft).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Updated = result.Value;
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

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        // ORC-236: etiqueta (es/en) de una categoría conocida → valor canónico; texto libre → se guarda tal cual.
        var category = RoomCategoryCatalog.ToCanonical(CategoryCombo.SelectedItem as string ?? CategoryCombo.Text ?? string.Empty);
        if (_editRoom is { } editing)
        {
            await SaveEditAsync(editing, name, category, args).ConfigureAwait(true);
            return;
        }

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
            outline = EffectiveOutline(out error);
            if (error is null && outline is not null && _presetOutline is not null
                && CurrentOverlaps(outline) is { Count: > 0 } overlaps && AllowOverlapCheck.IsChecked != true)
            {
                OverlapPanel.Visibility = Visibility.Visible;
                error = "La sala se solapa con " + string.Join(", ", overlaps.Select(o => $"«{o.Name}»"))
                    + ". Marca «Entiendo el solape» para crearla igualmente, o cancela y vuelve a dibujarla.";
            }
        }

        if (error is not null || outline is null || _floor is null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error ?? "Revisa los datos de la sala.");
            return;
        }

        var draft = new RoomDraft(_floor.Id, name, category, outline, ResponsibleBox.Text?.Trim() ?? string.Empty, CodeBox.Text?.Trim() ?? string.Empty, NotesBox.Text?.Trim() ?? string.Empty);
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
