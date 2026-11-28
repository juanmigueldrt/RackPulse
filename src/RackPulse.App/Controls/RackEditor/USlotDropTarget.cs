using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using Windows.ApplicationModel.DataTransfer;

namespace RackPulse.App.Controls.RackEditor;

/// <summary>Estado visual de un hueco U del editor de rack.</summary>
public enum USlotState
{
    /// <summary>Libre, sin previsualización.</summary>
    Free,

    /// <summary>Ocupado por un equipo.</summary>
    Occupied,

    /// <summary>Destino válido de la previsualización (<c>RpLinkUpBrush</c>).</summary>
    PreviewValid,

    /// <summary>Destino con colisión o fuera del rack (<c>RpLinkDownBrush</c>).</summary>
    PreviewInvalid,
}

/// <summary>
/// Hueco de 1U del editor de rack (D04/D05): admite soltar una plantilla de la librería (texto
/// <c>rp-template:{guid}</c>), y pinta el estado de la previsualización de colocación en verde o rojo.
/// Un único elemento ligero por U (no por puerto): un <see cref="Grid"/> sin plantilla (Grid expone BorderBrush/BorderThickness/Background).
/// </summary>
public sealed partial class USlotDropTarget : Grid
{
    /// <summary>Prefijo del texto que transporta la plantilla arrastrada desde la paleta.</summary>
    public const string TemplatePayloadPrefix = "rp-template:";

    private USlotState _state = USlotState.Free;
    private PortBrushPalette? _palette;

    public USlotDropTarget(int unit)
    {
        Unit = unit;
        AllowDrop = true;
        BorderThickness = new Thickness(0, 0, 0, 1);
        DragOver += OnDragOver;
        DragLeave += OnDragLeave;
        Drop += OnDrop;
        ActualThemeChanged += (_, _) =>
        {
            _palette = null;
            Apply();
        };
        Loaded += (_, _) => Apply();
    }

    /// <summary>Número de U (1 = abajo).</summary>
    public int Unit { get; }

    /// <summary>Se lanza mientras se arrastra una plantilla sobre el hueco.</summary>
    public event EventHandler<int>? TemplateDragOver;

    /// <summary>Se lanza al salir el arrastre del hueco.</summary>
    public event EventHandler<int>? TemplateDragLeave;

    /// <summary>Se lanza al soltar una plantilla sobre el hueco (U, plantilla).</summary>
    public event EventHandler<(int Unit, DeviceTemplateId TemplateId)>? TemplateDropped;

    /// <summary>Estado visual.</summary>
    public USlotState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                Apply();
            }
        }
    }

    /// <summary>Texto de arrastre para una plantilla.</summary>
    public static string CreatePayload(DeviceTemplateId id) => TemplatePayloadPrefix + id.Value.ToString("D");

    /// <summary>Interpreta el texto de arrastre.</summary>
    public static bool TryParsePayload(string? text, out DeviceTemplateId id)
    {
        id = default;
        if (text is null || !text.StartsWith(TemplatePayloadPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        if (!Guid.TryParse(text.AsSpan(TemplatePayloadPrefix.Length), out var guid))
        {
            return false;
        }

        id = new DeviceTemplateId(guid);
        return true;
    }

    private void Apply()
    {
        var palette = _palette ??= PortBrushPalette.Resolve(this);
        BorderBrush = palette.Border;
        Background = _state switch
        {
            USlotState.PreviewValid => palette.LinkUp,
            USlotState.PreviewInvalid => palette.LinkDown,
            _ => palette.Transparent,
        };
        Opacity = _state is USlotState.PreviewValid or USlotState.PreviewInvalid ? 0.35 : 1;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.Text))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = $"Montar en U{Unit}";
            TemplateDragOver?.Invoke(this, Unit);
        }
    }

    private void OnDragLeave(object sender, DragEventArgs e) => TemplateDragLeave?.Invoke(this, Unit);

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.Text))
        {
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            var text = await e.DataView.GetTextAsync();
            if (TryParsePayload(text, out var id))
            {
                TemplateDropped?.Invoke(this, (Unit, id));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"USlotDropTarget.OnDrop: {ex}");
        }
        finally
        {
            deferral.Complete();
        }
    }
}
