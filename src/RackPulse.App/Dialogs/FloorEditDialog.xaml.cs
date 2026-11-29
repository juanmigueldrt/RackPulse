using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Alta de planta (P1 · ORC-207) con <see cref="ISiteCommandService.CreateFloorAsync"/> (el backend crea la sala
/// <c>DEFAULT</c>). Propone el siguiente nivel libre del local y un plano de 40 × 25 m a 20 px/m. Los errores se muestran
/// en la InfoBar sin cerrar el diálogo; con éxito la planta queda en <see cref="Created"/>.
/// Antes de <c>ShowAsync()</c> el llamador fija <see cref="ContentDialog.XamlRoot"/> y espera <see cref="InitializeAsync"/>.
/// </summary>
public sealed partial class FloorEditDialog : ContentDialog
{
    /// <summary>Ancho por defecto del plano (m).</summary>
    public const double DefaultWidthM = 40;

    /// <summary>Fondo por defecto del plano (m).</summary>
    public const double DefaultHeightM = 25;

    /// <summary>Escala por defecto (px/m).</summary>
    public const double DefaultPxPerMeter = 20;

    private readonly ISiteCommandService _commands;
    private readonly ISiteQueryService _queries;
    private readonly Dictionary<SiteId, IReadOnlyList<FloorDto>> _floorsBySite = new();
    private bool _nameTouched;
    private bool _settingName;

    /// <param name="commands">Servicio de comandos de locales.</param>
    /// <param name="queries">Consulta de locales y plantas (selector y nivel libre).</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public FloorEditDialog(ISiteCommandService commands, ISiteQueryService queries, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _queries = queries ?? throw new ArgumentNullException(nameof(queries));
        InitializeComponent();
        RequestedTheme = theme;
        WidthBox.Value = DefaultWidthM;
        HeightBox.Value = DefaultHeightM;
        ScaleBox.Value = DefaultPxPerMeter;
        LevelBox.Value = 0;
        NameBox.TextChanged += (_, _) =>
        {
            if (!_settingName)
            {
                _nameTouched = true;
            }
        };
        UpdateSizeHint();
    }

    /// <summary>Planta creada, o nulo si se canceló.</summary>
    public FloorDto? Created { get; private set; }

    /// <summary>Carga los locales y preselecciona <paramref name="siteId"/>.</summary>
    /// <param name="siteId">Local a preseleccionar, o nulo.</param>
    /// <returns>Tarea.</returns>
    public async Task InitializeAsync(SiteId? siteId)
    {
        var sites = await _queries.GetSitesAsync().ConfigureAwait(true);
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
            CommandFeedback.ShowError(ErrorBar, "Primero crea un local.");
            IsPrimaryButtonEnabled = false;
            return;
        }

        SiteCombo.SelectedIndex = index >= 0 ? index : 0;
    }

    /// <summary>Siguiente nivel libre (máximo + 1, o 0 sin plantas).</summary>
    /// <param name="floors">Plantas del local.</param>
    /// <returns>Nivel.</returns>
    public static int NextLevel(IReadOnlyCollection<FloorDto> floors) => floors.Count == 0 ? 0 : floors.Max(f => f.Level) + 1;

    /// <summary>Nombre propuesto para un nivel.</summary>
    /// <param name="level">Nivel.</param>
    /// <returns>Nombre.</returns>
    public static string SuggestedName(int level) => level switch
    {
        0 => "Planta baja",
        < 0 => $"Sótano {-level}",
        _ => $"Planta {level}",
    };

    private SiteId? SelectedSiteId => (SiteCombo.SelectedItem as ComboBoxItem)?.Tag is SiteId id ? id : null;

    private async void SiteCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedSiteId is not { } siteId)
        {
            return;
        }

        try
        {
            if (!_floorsBySite.TryGetValue(siteId, out var floors))
            {
                floors = await _queries.GetFloorsAsync(siteId).ConfigureAwait(true);
                _floorsBySite[siteId] = floors;
            }

            if (SelectedSiteId != siteId)
            {
                return;
            }

            LevelBox.Value = NextLevel(floors);
            if (floors.Count > 0)
            {
                // Hereda la escala de la última planta para que los planos del local sean coherentes.
                var last = floors.OrderBy(f => f.Level).Last();
                if (last.PxPerMeter > 0)
                {
                    ScaleBox.Value = last.PxPerMeter;
                    WidthBox.Value = Math.Round(last.PlanWidthPx / last.PxPerMeter, 1);
                    HeightBox.Value = Math.Round(last.PlanHeightPx / last.PxPerMeter, 1);
                }
            }

            UpdateLevelHint();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorEditDialog: no se pudieron cargar las plantas: {ex}");
        }
    }

    private void LevelBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        UpdateLevelHint();
        if (!_nameTouched && !double.IsNaN(args.NewValue))
        {
            _settingName = true;
            NameBox.Text = SuggestedName((int)Math.Round(args.NewValue));
            _settingName = false;
        }
    }

    private void Size_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => UpdateSizeHint();

    private void UpdateSizeHint()
    {
        if (SizeHintText is null)
        {
            return;
        }

        var w = WidthBox.Value;
        var h = HeightBox.Value;
        var s = ScaleBox.Value;
        SizeHintText.Text = double.IsNaN(w) || double.IsNaN(h) || double.IsNaN(s) || s <= 0
            ? "Plano: —"
            : string.Create(CultureInfo.CurrentCulture, $"Plano: {w * s:0} × {h * s:0} px · {w * h:0} m²");
    }

    private void UpdateLevelHint()
    {
        if (LevelHintText is null || SelectedSiteId is not { } siteId || !_floorsBySite.TryGetValue(siteId, out var floors))
        {
            return;
        }

        var level = (int)Math.Round(double.IsNaN(LevelBox.Value) ? 0 : LevelBox.Value);
        var clash = floors.FirstOrDefault(f => f.Level == level);
        LevelHintText.Text = clash is null
            ? "0 = planta baja · negativos = sótanos. El nivel es único en cada local."
            : $"El nivel {level} ya lo usa «{clash.Name}». Elige otro nivel.";
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        var w = WidthBox.Value;
        var h = HeightBox.Value;
        var s = ScaleBox.Value;
        string? error = null;
        if (SelectedSiteId is null)
        {
            error = "Elige el local de la planta.";
        }
        else if (name.Length == 0)
        {
            error = "El nombre de la planta es obligatorio.";
        }
        else if (double.IsNaN(LevelBox.Value))
        {
            error = "Indica el nivel de la planta.";
        }
        else if (double.IsNaN(w) || double.IsNaN(h) || double.IsNaN(s) || w <= 0 || h <= 0 || s <= 0)
        {
            error = "El ancho, el fondo y la escala deben ser números positivos.";
        }

        if (error is not null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error);
            return;
        }

        var draft = new FloorDraft(SelectedSiteId!.Value, name, (int)Math.Round(LevelBox.Value), Math.Round(w * s), Math.Round(h * s), s);
        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.CreateFloorAsync(draft).ConfigureAwait(true);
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
