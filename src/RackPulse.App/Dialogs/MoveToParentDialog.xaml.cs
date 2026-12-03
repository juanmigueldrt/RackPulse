using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Hierarchy;
using RackPulse.App.Services;

namespace RackPulse.App.Dialogs;

/// <summary>Elemento que se puede mover (sala, planta o local) con su padre actual.</summary>
/// <param name="Id">Identificador del elemento.</param>
/// <param name="Label">Texto visible (p. ej. «Sala CPD · Planta 1»).</param>
/// <param name="Name">Nombre del elemento (para mensajes y el campo «Nuevo nombre»).</param>
/// <param name="ParentId">Padre actual (planta, local u organización).</param>
/// <param name="ParentLabel">Texto del padre actual.</param>
/// <param name="Level">Nivel actual (solo plantas).</param>
public sealed record MoveSourceOption(Guid Id, string Label, string Name, Guid ParentId, string ParentLabel, int? Level = null);

/// <summary>Destino posible de un movimiento.</summary>
/// <param name="Id">Identificador del padre destino.</param>
/// <param name="Label">Texto visible.</param>
public sealed record MoveTargetOption(Guid Id, string Label);

/// <summary>Operación de movimiento que ejecuta el diálogo (también en seco con <see cref="HierarchyMoveOptions.DryRun"/>).</summary>
/// <param name="source">Elemento.</param>
/// <param name="target">Destino.</param>
/// <param name="options">Opciones.</param>
/// <param name="ct">Token de cancelación.</param>
/// <returns>Resultado del servicio.</returns>
public delegate Task<CommandResult<HierarchyMoveResultDto>> MoveExecutor(MoveSourceOption source, MoveTargetOption target, HierarchyMoveOptions options, CancellationToken ct);

/// <summary>
/// P3 · ORC-223: diálogo reutilizable para mover una sala a otra planta, una planta a otro local o un local a otra
/// organización. Muestra el elemento (fijo o a elegir), su padre actual, un selector de destinos válidos (siempre
/// excluye el padre actual), la política de elementos de plano al mover salas, campos opcionales para resolver
/// colisiones (nuevo nombre / nuevo nivel), el impacto calculado en seco (<see cref="HierarchyMoveOptions.DryRun"/>) y una
/// advertencia. Los errores se muestran en línea sin cerrar el diálogo; con éxito el resultado queda en <see cref="Result"/>.
/// El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de mostrarlo.
/// </summary>
public sealed partial class MoveToParentDialog : ContentDialog
{
    private readonly HierarchyMoveKind _kind;
    private readonly IReadOnlyList<MoveSourceOption> _sources;
    private readonly IReadOnlyList<MoveTargetOption> _targets;
    private readonly MoveExecutor _execute;
    private CancellationTokenSource? _previewCts;
    private int _previewVersion;
    private bool _ready;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="kind">Tipo de movimiento.</param>
    /// <param name="sources">Elementos movibles (uno = fijo; varios = selector).</param>
    /// <param name="targets">Todos los destinos posibles; el padre actual del elemento elegido se excluye.</param>
    /// <param name="execute">Operación (la del <see cref="IHierarchyMoveService"/>).</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public MoveToParentDialog(
        HierarchyMoveKind kind,
        IReadOnlyList<MoveSourceOption> sources,
        IReadOnlyList<MoveTargetOption> targets,
        MoveExecutor execute,
        ElementTheme theme)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(targets);
        if (sources.Count == 0)
        {
            throw new ArgumentException("Se necesita al menos un elemento a mover.", nameof(sources));
        }

        _kind = kind;
        _sources = sources;
        _targets = targets;
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        InitializeComponent();
        RequestedTheme = theme;
        Closed += (_, _) => _previewCts?.Cancel();
        ConfigureForKind();

        if (sources.Count == 1)
        {
            SourceText.Text = sources[0].Label;
            SourceCombo.Visibility = Visibility.Collapsed;
        }
        else
        {
            SourceText.Visibility = Visibility.Collapsed;
            SourceCombo.Visibility = Visibility.Visible;
            SourceCombo.ItemsSource = sources;
        }

        _ready = true;
        if (sources.Count == 1)
        {
            ApplySource(sources[0]);
        }
        else
        {
            SourceCombo.SelectedIndex = 0;
        }
    }

    /// <summary>Resultado del movimiento aplicado, o nulo si se canceló.</summary>
    public HierarchyMoveResultDto? Result { get; private set; }

    /// <summary>Elemento movido (con <see cref="Result"/>).</summary>
    public MoveSourceOption? MovedSource { get; private set; }

    /// <summary>Destino elegido (con <see cref="Result"/>).</summary>
    public MoveTargetOption? MovedTarget { get; private set; }

    private MoveSourceOption? SelectedSource => _sources.Count == 1 ? _sources[0] : SourceCombo.SelectedItem as MoveSourceOption;

    private MoveTargetOption? SelectedTarget => TargetCombo.SelectedItem as MoveTargetOption;

    private PlanElementPolicy SelectedPolicy => (PolicyRadios.SelectedItem as RadioButton)?.Tag switch
    {
        "ScaleToTargetPlan" => PlanElementPolicy.ScaleToTargetPlan,
        "Unplace" => PlanElementPolicy.Unplace,
        _ => PlanElementPolicy.KeepCoordinates,
    };

    /// <summary>Texto del tipo de elemento en singular («sala», «planta», «local»).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Texto.</returns>
    public static string ElementNoun(HierarchyMoveKind kind) => kind switch
    {
        HierarchyMoveKind.RoomToFloor => "sala",
        HierarchyMoveKind.FloorToSite => "planta",
        HierarchyMoveKind.RackToRoom => "rack",
        HierarchyMoveKind.OutletToRoom => "roseta",
        HierarchyMoveKind.ProjectToOrganization => "proyecto",
        _ => "local",
    };

    /// <summary>Texto del tipo de padre en singular («planta», «local», «organización»).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Texto.</returns>
    public static string ParentNoun(HierarchyMoveKind kind) => kind switch
    {
        HierarchyMoveKind.RoomToFloor => "planta",
        HierarchyMoveKind.FloorToSite => "local",
        HierarchyMoveKind.RackToRoom or HierarchyMoveKind.OutletToRoom => "sala",
        _ => "organización",
    };

    /// <summary>Resumen legible del impacto de un movimiento.</summary>
    /// <param name="r">Resultado.</param>
    /// <returns>Texto.</returns>
    public static string DescribeImpact(HierarchyMoveResultDto r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var parts = new List<string>();
        if (r.RacksAffected > 0) parts.Add(r.RacksAffected == 1 ? "1 rack" : $"{r.RacksAffected} racks");
        if (r.OutletsAffected > 0) parts.Add(r.OutletsAffected == 1 ? "1 roseta" : $"{r.OutletsAffected} rosetas");
        if (r.EndpointsAffected > 0) parts.Add(r.EndpointsAffected == 1 ? "1 equipo final" : $"{r.EndpointsAffected} equipos finales");
        if (r.AssignmentsMoved > 0) parts.Add(r.AssignmentsMoved == 1 ? "1 asignación de red" : $"{r.AssignmentsMoved} asignaciones de red");
        var text = parts.Count == 0 ? "No hay racks, rosetas ni asignaciones asociados." : "Se mueven " + string.Join(", ", parts) + ".";
        if (r.CableRunsRemoved > 0) text += r.CableRunsRemoved == 1 ? " Se borrará 1 tendido que cruza plantas." : $" Se borrarán {r.CableRunsRemoved} tendidos que cruzan plantas.";
        if (r.ElementsUnplaced > 0) text += r.ElementsUnplaced == 1 ? " 1 elemento quedará sin colocar." : $" {r.ElementsUnplaced} elementos quedarán sin colocar.";
        return text;
    }

    private void ConfigureForKind()
    {
        switch (_kind)
        {
            case HierarchyMoveKind.RoomToFloor:
                Title = UiText.Get("MoveParent_Room_Title", "Mover sala a otra planta");
                PrimaryButtonText = UiText.Get("MoveParent_Room_Primary", "Mover sala");
                IntroText.Text = UiText.Get("MoveParent_Room_Intro", "La sala se lleva sus racks y rosetas (con sus tendidos y asignaciones) a la planta destino. Las salas DEFAULT no se pueden mover.");
                SourceLabel.Text = UiText.Get("MoveParent_Room_Source", "Sala");
                TargetLabel.Text = UiText.Get("MoveParent_Room_Target", "Planta destino *");
                TargetCombo.PlaceholderText = UiText.Get("MoveParent_Room_TargetPlaceholder", "Elige la planta destino");
                PolicyPanel.Visibility = Visibility.Visible;
                PolicyRadios.SelectedIndex = 0;
                LevelPanel.Visibility = Visibility.Collapsed;
                LevelColumn.Width = new GridLength(0);
                ConflictHintText.Text = UiText.Get("MoveParent_Room_ConflictHint", "Si la planta destino ya tiene una sala con ese nombre, indica uno nuevo.");
                WarningBar.Title = UiText.Get("MoveParent_Room_WarningTitle", "Tendidos entre plantas");
                WarningBar.Message = UiText.Get("MoveParent_Room_WarningMessage", "Los tendidos que unan la sala con elementos que se quedan en la planta actual se borrarán: un tendido no puede cruzar plantas.");
                break;
            case HierarchyMoveKind.FloorToSite:
                Title = UiText.Get("MoveParent_Floor_Title", "Mover planta a otro local");
                PrimaryButtonText = UiText.Get("MoveParent_Floor_Primary", "Mover planta");
                IntroText.Text = UiText.Get("MoveParent_Floor_Intro", "La planta se mueve completa: plano, salas (incluida su DEFAULT), racks, rosetas, tendidos y asignaciones. Las coordenadas no cambian.");
                SourceLabel.Text = UiText.Get("MoveParent_Floor_Source", "Planta");
                TargetLabel.Text = UiText.Get("MoveParent_Floor_Target", "Local destino *");
                TargetCombo.PlaceholderText = UiText.Get("MoveParent_Floor_TargetPlaceholder", "Elige el local destino");
                ConflictHintText.Text = UiText.Get("MoveParent_Floor_ConflictHint", "El nivel es único en cada local: si ya está ocupado en el destino, indica uno nuevo (y, si quieres, otro nombre).");
                WarningBar.Title = UiText.Get("MoveParent_Floor_WarningTitle", "Cambio de local");
                WarningBar.Message = UiText.Get("MoveParent_Floor_WarningMessage", "Los informes, la búsqueda y los permisos por local pasarán a reflejar el local destino. Si el destino es de otra organización, la planta pasa también a esa organización.");
                break;
            case HierarchyMoveKind.RackToRoom:
            case HierarchyMoveKind.OutletToRoom:
                var isRack = _kind == HierarchyMoveKind.RackToRoom;
                Title = isRack ? UiText.Get("MoveParent_Rack_Title", "Mover rack a otra sala") : UiText.Get("MoveParent_Outlet_Title", "Mover roseta a otra sala");
                PrimaryButtonText = isRack ? UiText.Get("MoveParent_Rack_Primary", "Mover rack") : UiText.Get("MoveParent_Outlet_Primary", "Mover roseta");
                IntroText.Text = UiText.Get("MoveParent_ToRoom_Intro", "El elemento pasa a la sala elegida (y a su planta). Si cambia de planta, se limpia su posición en el plano anterior.");
                SourceLabel.Text = isRack ? UiText.Get("MoveParent_Rack_Source", "Rack") : UiText.Get("MoveParent_Outlet_Source", "Roseta");
                TargetLabel.Text = UiText.Get("MoveParent_ToRoom_Target", "Sala destino (Local › Planta › Sala) *");
                TargetCombo.PlaceholderText = UiText.Get("MoveParent_ToRoom_TargetPlaceholder", "Elige la sala destino");
                ConflictGrid.Visibility = Visibility.Collapsed;
                ConflictHintText.Visibility = Visibility.Collapsed;
                WarningBar.Title = UiText.Get("MoveParent_ToRoom_WarningTitle", "Cambio de ubicación");
                WarningBar.Message = UiText.Get("MoveParent_ToRoom_WarningMessage", "Los tendidos que crucen plantas tras el movimiento se borrarán.");
                break;
            case HierarchyMoveKind.ProjectToOrganization:
                Title = UiText.Get("MoveParent_Project_Title", "Mover proyecto a otra organización");
                PrimaryButtonText = UiText.Get("MoveParent_Project_Primary", "Mover proyecto");
                IntroText.Text = UiText.Get("MoveParent_Project_Intro", "El proyecto pasa a la organización destino. Los vínculos con locales y racks de otra organización se retiran.");
                SourceLabel.Text = UiText.Get("MoveParent_Project_Source", "Proyecto");
                TargetLabel.Text = UiText.Get("MoveParent_ToOrg_Target", "Organización destino *");
                TargetCombo.PlaceholderText = UiText.Get("MoveParent_ToOrg_TargetPlaceholder", "Elige la organización destino");
                ConflictGrid.Visibility = Visibility.Collapsed;
                ConflictHintText.Visibility = Visibility.Collapsed;
                WarningBar.Title = UiText.Get("MoveParent_ToOrg_WarningTitle", "Cambio de organización");
                WarningBar.Message = UiText.Get("MoveParent_Project_WarningMessage", "Si mueves el proyecto fuera de la organización activa dejará de verse aquí. Requiere permiso para gestionar usuarios.");
                break;
            default:
                Title = UiText.Get("MoveParent_Site_Title", "Mover local a otra organización");
                PrimaryButtonText = UiText.Get("MoveParent_Site_Primary", "Mover local");
                IntroText.Text = UiText.Get("MoveParent_Site_Intro", "El local se mueve con todas sus plantas, salas, racks y rosetas. Los proyectos vinculados solo a este local pasan también a la organización destino.");
                SourceLabel.Text = UiText.Get("MoveParent_Site_Source", "Local");
                TargetLabel.Text = UiText.Get("MoveParent_ToOrg_Target", "Organización destino *");
                TargetCombo.PlaceholderText = UiText.Get("MoveParent_ToOrg_TargetPlaceholder", "Elige la organización destino");
                ConflictGrid.Visibility = Visibility.Collapsed;
                ConflictHintText.Visibility = Visibility.Collapsed;
                WarningBar.Title = UiText.Get("MoveParent_ToOrg_WarningTitle", "Cambio de organización");
                WarningBar.Message = UiText.Get("MoveParent_Site_WarningMessage", "Si mueves el local fuera de la organización activa dejará de verse aquí: cámbiate a la organización destino para seguir trabajando con él. Requiere permiso para gestionar usuarios.");
                break;
        }
    }

    private void ApplySource(MoveSourceOption? source)
    {
        CommandFeedback.Clear(ErrorBar);
        ImpactBar.IsOpen = false;
        if (source is null)
        {
            CurrentParentText.Text = string.Empty;
            TargetCombo.ItemsSource = null;
            return;
        }

        CurrentParentText.Text = source.ParentLabel;
        var previous = SelectedTarget?.Id;
        var candidates = _targets.Where(t => t.Id != source.ParentId).ToList();
        TargetCombo.ItemsSource = candidates;
        TargetCombo.SelectedItem = candidates.FirstOrDefault(t => t.Id == previous);
        var empty = candidates.Count == 0;
        TargetCombo.IsEnabled = !empty;
        NoTargetsText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        NoTargetsText.Text = empty
            ? $"No hay otra {ParentNoun(_kind)} disponible a la que mover este elemento. Crea antes el destino."
                .Replace("otra local", "otro local", StringComparison.Ordinal)
            : string.Empty;
        IsPrimaryButtonEnabled = !empty;
        RenameBox.PlaceholderText = $"Conservar «{source.Name}»";
        LevelBox.PlaceholderText = source.Level is { } level ? $"Actual: {level}" : "Actual";
        _ = PreviewAsync();
    }

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready)
        {
            ApplySource(SelectedSource);
        }
    }

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready)
        {
            CommandFeedback.Clear(ErrorBar);
            _ = PreviewAsync();
        }
    }

    private void PolicyRadios_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready)
        {
            _ = PreviewAsync();
        }
    }

    private void RenameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_ready)
        {
            _ = PreviewAsync();
        }
    }

    private void LevelBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_ready)
        {
            _ = PreviewAsync();
        }
    }

    private HierarchyMoveOptions BuildOptions(bool dryRun)
    {
        var rename = RenameBox.Text?.Trim();
        int? level = _kind == HierarchyMoveKind.FloorToSite && !double.IsNaN(LevelBox.Value) ? (int)Math.Round(LevelBox.Value) : null;
        return new HierarchyMoveOptions(
            _kind == HierarchyMoveKind.RoomToFloor ? SelectedPolicy : PlanElementPolicy.KeepCoordinates,
            dryRun,
            string.IsNullOrEmpty(rename) ? null : rename,
            level);
    }

    private string? ValidateInline()
    {
        var source = SelectedSource;
        var target = SelectedTarget;
        if (source is null)
        {
            return $"Elige la {ElementNoun(_kind)} a mover.".Replace("la local", "el local", StringComparison.Ordinal).Replace("la rack", "el rack", StringComparison.Ordinal).Replace("la proyecto", "el proyecto", StringComparison.Ordinal);
        }

        if (target is null)
        {
            return $"Elige la {ParentNoun(_kind)} destino.".Replace("la local", "el local", StringComparison.Ordinal);
        }

        if (target.Id == source.ParentId)
        {
            return "El destino es la ubicación actual: elige otro.";
        }

        if (_kind == HierarchyMoveKind.RoomToFloor
            && string.Equals(RenameBox.Text?.Trim(), RoomEditDialog.ReservedDefaultName, StringComparison.OrdinalIgnoreCase))
        {
            return $"El nombre «{RoomEditDialog.ReservedDefaultName}» está reservado para la sala por defecto de cada planta.";
        }

        return null;
    }

    /// <summary>Calcula el impacto en seco del destino elegido (descarta respuestas obsoletas).</summary>
    private async Task PreviewAsync()
    {
        var source = SelectedSource;
        var target = SelectedTarget;
        _previewCts?.Cancel();
        if (source is null || target is null || ValidateInline() is not null)
        {
            ImpactBar.IsOpen = false;
            return;
        }

        var version = ++_previewVersion;
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        try
        {
            var result = await _execute(source, target, BuildOptions(dryRun: true), cts.Token).ConfigureAwait(true);
            if (version != _previewVersion)
            {
                return;
            }

            if (result.Succeeded && result.Value is { } impact)
            {
                CommandFeedback.Clear(ErrorBar);
                ImpactBar.Message = DescribeImpact(impact);
                ImpactBar.IsOpen = true;
            }
            else
            {
                ImpactBar.IsOpen = false;
                CommandFeedback.ShowErrors(ErrorBar, result);
            }
        }
        catch (OperationCanceledException)
        {
            // Sustituida por una vista previa más reciente o diálogo cerrado.
        }
        catch (Exception ex)
        {
            if (version == _previewVersion)
            {
                ImpactBar.IsOpen = false;
                System.Diagnostics.Debug.WriteLine($"MoveToParentDialog.PreviewAsync: {ex.Message}");
            }
        }
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        if (ValidateInline() is { } error)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error);
            return;
        }

        var source = SelectedSource!;
        var target = SelectedTarget!;
        _previewCts?.Cancel();
        _previewVersion++;
        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _execute(source, target, BuildOptions(dryRun: false), CancellationToken.None).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Result = result.Value;
            MovedSource = source;
            MovedTarget = target;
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
