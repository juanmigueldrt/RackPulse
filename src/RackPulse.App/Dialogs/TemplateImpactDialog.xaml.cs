using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Dialogs;

/// <summary>Acción sobre una plantilla en uso que motiva el aviso de impacto (ORC-219).</summary>
public enum TemplateImpactAction
{
    /// <summary>Guardar cambios en una plantilla existente.</summary>
    Edit,

    /// <summary>Eliminar la plantilla de la librería.</summary>
    Delete,
}

/// <summary>Fila de la lista de equipos afectados (textos ya formateados).</summary>
public sealed class TemplateImpactRow
{
    /// <summary>Crea la fila a partir del DTO.</summary>
    public TemplateImpactRow(TemplateImpactDeviceDto device)
    {
        ArgumentNullException.ThrowIfNull(device);
        DeviceName = string.IsNullOrWhiteSpace(device.DeviceName) ? "(sin nombre)" : device.DeviceName;
        LocationText = string.Create(CultureInfo.CurrentCulture,
            $"{(string.IsNullOrWhiteSpace(device.RackName) ? "Rack sin nombre" : device.RackName)} · U{device.PositionU}");
        ConnectionText = device.ConnectionCount.ToString(CultureInfo.CurrentCulture);
        ConnectionOpacity = device.ConnectionCount > 0 ? 1.0 : 0.5;
        AutomationName = string.Create(CultureInfo.CurrentCulture,
            $"{DeviceName}, {LocationText}, {device.ConnectionCount} {(device.ConnectionCount == 1 ? "conexión" : "conexiones")}");
    }

    /// <summary>Nombre del equipo.</summary>
    public string DeviceName { get; }

    /// <summary>«Rack A1 · U12».</summary>
    public string LocationText { get; }

    /// <summary>Conexiones del equipo.</summary>
    public string ConnectionText { get; }

    /// <summary>Atenuada si el equipo no tiene conexiones.</summary>
    public double ConnectionOpacity { get; }

    /// <summary>Texto accesible de la fila.</summary>
    public string AutomationName { get; }
}

/// <summary>
/// Aviso de impacto (ORC-219) antes de guardar cambios en —o eliminar— una plantilla de la librería que tiene equipos
/// montados: resumen (plantilla, equipos, conexiones) y lista desplazable de equipos afectados.
/// <para>
/// Resultado: <see cref="ContentDialogResult.Primary"/> = continuar igualmente; <see cref="ContentDialogResult.Secondary"/>
/// = volver al editor (solo si <c>offerBackToEditor</c>); <see cref="ContentDialogResult.None"/> = cancelar.
/// </para>
/// <para>
/// WinUI 3 solo admite un <see cref="ContentDialog"/> abierto por <see cref="XamlRoot"/>: el llamador debe abrirlo
/// cuando ningún otro diálogo esté abierto (p. ej. después de que el editor de plantilla haya cerrado) y fijar
/// <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </para>
/// </summary>
public sealed partial class TemplateImpactDialog : ContentDialog
{
    /// <summary>Máximo de filas mostradas; el resto se resume en el pie.</summary>
    private const int MaxListedDevices = 500;

    /// <param name="impact">Resumen del impacto.</param>
    /// <param name="action">Edición o borrado.</param>
    /// <param name="themeScope">Elemento cuyo tema real hereda el modal (la página).</param>
    /// <param name="offerBackToEditor">Muestra «Volver al editor» como botón secundario (solo edición).</param>
    public TemplateImpactDialog(TemplateImpactSummaryDto impact, TemplateImpactAction action, FrameworkElement themeScope, bool offerBackToEditor = false)
    {
        ArgumentNullException.ThrowIfNull(impact);
        ArgumentNullException.ThrowIfNull(themeScope);

        InitializeComponent();
        RequestedTheme = themeScope.ActualTheme;
        Impact = impact;
        ImpactAction = action;

        var name = string.IsNullOrWhiteSpace(impact.TemplateName) ? "la plantilla" : $"«{impact.TemplateName}»";
        var devices = Plural(impact.AffectedDeviceCount, "equipo montado", "equipos montados");
        var connections = Plural(impact.AffectedConnectionCount, "conexión", "conexiones");

        TemplateNameText.Text = string.IsNullOrWhiteSpace(impact.TemplateName) ? "Plantilla" : impact.TemplateName;
        DeviceCountText.Text = devices;
        ConnectionCountText.Text = Plural(impact.AffectedConnectionCount, "conexión afectada", "conexiones afectadas");

        if (action == TemplateImpactAction.Delete)
        {
            Title = "Eliminar plantilla en uso";
            PrimaryButtonText = "Eliminar igualmente";
            HeadlineText.Text = string.Create(CultureInfo.CurrentCulture, $"{name} está en uso por {devices}.");
            DetailText.Text = string.Create(CultureInfo.CurrentCulture,
                $"Si la eliminas, esos equipos dejarán de estar vinculados a la librería. Los equipos y sus {connections} no se borran.");
        }
        else
        {
            Title = "Plantilla en uso";
            PrimaryButtonText = "Guardar cambios igualmente";
            HeadlineText.Text = string.Create(CultureInfo.CurrentCulture, $"{name} está en uso por {devices}.");
            DetailText.Text = string.Create(CultureInfo.CurrentCulture,
                $"Los cambios en la plantilla pueden afectar a estos equipos y a {connections} que usan sus puertos. Revisa la lista antes de continuar.");
            if (offerBackToEditor)
            {
                SecondaryButtonText = "Volver al editor";
            }
        }

        var listed = impact.AffectedDevices.Take(MaxListedDevices).Select(d => new TemplateImpactRow(d)).ToList();
        DevicesList.ItemsSource = listed;

        var hidden = impact.AffectedDevices.Count - listed.Count;
        FootnoteText.Text = hidden > 0
            ? string.Create(CultureInfo.CurrentCulture, $"Se muestran {listed.Count} de {impact.AffectedDevices.Count} equipos (ordenados por rack y U).")
            : "Equipos ordenados por rack y posición (U).";
    }

    /// <summary>Resumen mostrado.</summary>
    public TemplateImpactSummaryDto Impact { get; }

    /// <summary>Acción que se confirma.</summary>
    public TemplateImpactAction ImpactAction { get; }

    private static string Plural(int count, string singular, string plural)
        => string.Create(CultureInfo.CurrentCulture, $"{count} {(count == 1 ? singular : plural)}");
}
