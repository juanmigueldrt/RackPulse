using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Validation;
using Windows.UI.Text;

namespace RackPulse.App.Dialogs;

/// <summary>Fila de la tabla de cambios del diálogo (textos ya formateados).</summary>
public sealed class JsonImportChangeRow
{
    /// <summary>Elemento.</summary>
    public string Entity { get; init; } = string.Empty;
    /// <summary>A crear.</summary>
    public string Create { get; init; } = "0";
    /// <summary>A sobrescribir.</summary>
    public string Overwrite { get; init; } = "0";
    /// <summary>A eliminar.</summary>
    public string Delete { get; init; } = "0";
    /// <summary>Opacidad de «Crear» (atenuada si es 0).</summary>
    public double CreateOpacity { get; init; } = 1;
    /// <summary>Opacidad de «Sobrescribir».</summary>
    public double OverwriteOpacity { get; init; } = 1;
    /// <summary>Opacidad de «Eliminar».</summary>
    public double DeleteOpacity { get; init; } = 1;
    /// <summary>Columna «Eliminar» visible (solo en «Reemplazar todo»).</summary>
    public Visibility DeleteVisibility { get; init; } = Visibility.Collapsed;
    /// <summary>Peso del nombre (las seis entidades topológicas en negrita).</summary>
    public FontWeight Weight { get; init; } = FontWeights.Normal;
}

/// <summary>
/// Resumen previo de una importación JSON (ORC-202): alcance, versión de esquema, modo, tabla crear / sobrescribir /
/// eliminar, errores bloqueantes (<c>RpLinkDown</c>, deshabilitan «Importar») y avisos PoE/IP/MAC (ámbar <c>RpPoe</c>,
/// permiten confirmar). Al cambiar de modo vuelve a pedir la previsualización. El llamador fija
/// <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c> y lee <see cref="SelectedMode"/> si el resultado es
/// <see cref="ContentDialogResult.Primary"/>.
/// </summary>
public sealed partial class JsonImportPreviewDialog : ContentDialog
{
    private const int MaxListedIssues = 100;

    private static readonly HashSet<string> TopologyEntities = new(StringComparer.Ordinal)
    {
        "Racks", "Equipos", "Puertos", "Rosetas", "Equipos finales", "Conexiones",
    };

    private readonly Func<InfrastructureImportMode, Task<InfrastructureImportSummaryDto>> _preview;
    private bool _suppressModeChange;
    private int _previewVersion;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="fileName">Nombre del archivo elegido.</param>
    /// <param name="summary">Resumen inicial.</param>
    /// <param name="preview">Recalcula el resumen para otro modo (sin escribir).</param>
    public JsonImportPreviewDialog(
        string fileName,
        InfrastructureImportSummaryDto summary,
        Func<InfrastructureImportMode, Task<InfrastructureImportSummaryDto>> preview)
    {
        ArgumentNullException.ThrowIfNull(summary);
        _preview = preview ?? throw new ArgumentNullException(nameof(preview));
        InitializeComponent();
        FileText.Text = fileName;
        Summary = summary;
        SelectedMode = summary.Mode;
        Render(summary);
    }

    /// <summary>Resumen mostrado (el último calculado).</summary>
    public InfrastructureImportSummaryDto Summary { get; private set; }

    /// <summary>Modo elegido.</summary>
    public InfrastructureImportMode SelectedMode { get; private set; }

    private async void ModeRadios_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressModeChange)
        {
            return;
        }

        var mode = ReferenceEquals(ModeRadios.SelectedItem, ReplaceRadio)
            ? InfrastructureImportMode.ReplaceAll
            : InfrastructureImportMode.MergeAndOverwrite;
        if (mode == SelectedMode)
        {
            return;
        }

        SelectedMode = mode;
        var version = ++_previewVersion;
        IsPrimaryButtonEnabled = false;
        BusyBar.Visibility = Visibility.Visible;
        try
        {
            var summary = await _preview(mode);
            if (version != _previewVersion)
            {
                return; // Llegó una selección más reciente.
            }

            Summary = summary;
            Render(summary);
        }
        catch (Exception ex)
        {
            if (version == _previewVersion)
            {
                ShowErrors(new[] { $"No se pudo recalcular la previsualización: {ex.Message}" }, "No se puede importar");
                IsPrimaryButtonEnabled = false;
            }
        }
        finally
        {
            if (version == _previewVersion)
            {
                BusyBar.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void Render(InfrastructureImportSummaryDto s)
    {
        var culture = CultureInfo.CurrentCulture;
        var replace = s.Mode == InfrastructureImportMode.ReplaceAll;

        // Cabecera.
        if (s.Scope == InfrastructureExportScope.SingleRack)
        {
            ScopeIcon.Glyph = "";
            ScopeText.Text = s.SourceRackName is { Length: > 0 } name ? $"Rack concreto · {name}" : "Rack concreto";
        }
        else
        {
            ScopeIcon.Glyph = "";
            ScopeText.Text = "Infraestructura completa";
        }

        SchemaText.Text = s.SchemaVersion > 0
            ? $"{s.SourceFormat} · v{s.SchemaVersion.ToString(culture)}"
            : "formato desconocido";
        ExportedText.Text = s.ExportedAtUtc is { } at
            ? "Exportado " + at.ToLocalTime().ToString("dd/MM/yyyy HH:mm", culture)
            : "Fecha desconocida";

        // Modo.
        _suppressModeChange = true;
        ModeRadios.SelectedItem = replace ? ReplaceRadio : MergeRadio;
        ReplaceRadio.IsEnabled = s.Scope == InfrastructureExportScope.FullInfrastructure;
        _suppressModeChange = false;
        ModeHintText.Text = replace
            ? "Vacía locales, plantas, racks, equipos, puertos, rosetas, equipos finales, conexiones, cables de plano, redes y librería, e inserta el contenido del archivo con los mismos IDs. Usuarios, proyectos y facturación no se tocan."
            : s.Scope == InfrastructureExportScope.SingleRack
                ? "Crea lo que no existe y sobrescribe por ID lo que ya existe. No se borra nada. (Un rack concreto solo se puede combinar.)"
                : "Crea lo que no existe y sobrescribe por ID lo que ya existe. No se borra nada.";

        // Tabla.
        DeleteHeaderText.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        DeleteHeaderColumn.Width = replace ? new GridLength(90) : new GridLength(0);
        ChangesList.ItemsSource = s.Changes
            .Where(c => replace || c.ToCreate + c.ToOverwrite > 0 || TopologyEntities.Contains(c.Entity))
            .Select(c => new JsonImportChangeRow
            {
                Entity = c.Entity,
                Create = c.ToCreate.ToString("N0", culture),
                Overwrite = c.ToOverwrite.ToString("N0", culture),
                Delete = c.ToDelete.ToString("N0", culture),
                CreateOpacity = c.ToCreate == 0 ? 0.45 : 1,
                OverwriteOpacity = c.ToOverwrite == 0 ? 0.45 : 1,
                DeleteOpacity = c.ToDelete == 0 ? 0.45 : 1,
                DeleteVisibility = replace ? Visibility.Visible : Visibility.Collapsed,
                Weight = TopologyEntities.Contains(c.Entity) ? FontWeights.SemiBold : FontWeights.Normal,
            })
            .ToList();

        // Errores bloqueantes: formato + topología.
        var errors = s.FormatErrors
            .Concat(s.Validation.Errors.Select(Describe))
            .ToList();
        if (errors.Count > 0)
        {
            ShowErrors(errors, string.Create(culture, $"{errors.Count} error(es) bloqueante(s): no se puede importar"));
        }
        else
        {
            ErrorsPanel.Visibility = Visibility.Collapsed;
        }

        // Avisos no bloqueantes.
        var warnings = s.Validation.Warnings.Select(Describe).ToList();
        WarningsPanel.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WarningsTitle.Text = string.Create(culture, $"{warnings.Count} aviso(s) PoE / IP / MAC (no bloquean la importación)");
        WarningsList.ItemsSource = Cap(warnings);

        // Estado y botón.
        OkBanner.Visibility = s.CanImport ? Visibility.Visible : Visibility.Collapsed;
        var created = s.Changes.Sum(c => c.ToCreate);
        var overwritten = s.Changes.Sum(c => c.ToOverwrite);
        OkText.Text = replace
            ? string.Create(culture, $"Validación topológica superada. Se reemplazará la infraestructura: {created:N0} filas nuevas, {overwritten:N0} sobrescritas y {s.TotalToDelete:N0} eliminadas.")
            : string.Create(culture, $"Validación topológica superada: {created:N0} filas nuevas y {overwritten:N0} sobrescritas.");
        IsPrimaryButtonEnabled = s.CanImport;
        PrimaryButtonText = replace ? "Reemplazar e importar" : "Importar";
    }

    private void ShowErrors(IReadOnlyList<string> errors, string title)
    {
        ErrorsPanel.Visibility = Visibility.Visible;
        ErrorsTitle.Text = title;
        ErrorsList.ItemsSource = Cap(errors);
        OkBanner.Visibility = Visibility.Collapsed;
    }

    private static List<string> Cap(IReadOnlyList<string> items)
    {
        var list = items.Take(MaxListedIssues).ToList();
        if (items.Count > MaxListedIssues)
        {
            list.Add(string.Create(CultureInfo.CurrentCulture, $"… y {items.Count - MaxListedIssues} más."));
        }

        return list;
    }

    private static string Describe(TopologyIssue issue) => $"[{issue.Code}] {issue.Message}";
}
