using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.Contracts.Tags;

namespace RackPulse.App.Controls.Tags;

/// <summary>Chip de etiqueta para plantillas XAML: nombre y pincel del token de color del tema (ORC-259).</summary>
public sealed class TagChipItem : ObservableObject
{
    private Brush? _brush;

    /// <summary>Crea el chip.</summary>
    /// <param name="tag">Etiqueta.</param>
    /// <param name="scope">Elemento cuyo tema resuelve el color, o nulo.</param>
    public TagChipItem(TagRefDto tag, FrameworkElement? scope = null)
    {
        Tag = tag;
        _brush = NetworkTokenBrushes.Resolve(tag.ColorTokenKey, scope);
    }

    /// <summary>Etiqueta.</summary>
    public TagRefDto Tag { get; }

    /// <summary>Nombre visible.</summary>
    public string Name => Tag.Name;

    /// <summary>Texto con «#» (tooltip y búsqueda).</summary>
    public string HashName => "#" + Tag.Name;

    /// <summary>Pincel del token de color.</summary>
    public Brush? Brush
    {
        get => _brush;
        private set => SetProperty(ref _brush, value);
    }

    /// <summary>Nombre accesible del botón quitar.</summary>
    public string RemoveLabel => string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("Tags_RemoveFormat", "Tags_RemoveFormat"), Tag.Name);

    /// <summary>Vuelve a resolver el pincel (cambio de tema).</summary>
    /// <param name="scope">Elemento cuyo tema resuelve el color.</param>
    public void Refresh(FrameworkElement? scope) => Brush = NetworkTokenBrushes.Resolve(Tag.ColorTokenKey, scope);

    /// <summary>Chips de una lista de etiquetas (vacía si es nula).</summary>
    /// <param name="tags">Etiquetas.</param>
    /// <param name="scope">Elemento cuyo tema resuelve el color.</param>
    public static IReadOnlyList<TagChipItem> From(IReadOnlyList<TagRefDto>? tags, FrameworkElement? scope = null)
        => tags is null || tags.Count == 0 ? Array.Empty<TagChipItem>() : tags.Select(t => new TagChipItem(t, scope)).ToArray();

    /// <summary>Nombre localizado de un token de color de etiqueta.</summary>
    /// <param name="key">Token.</param>
    public static string ColorName(string key) => UiText.Get("Tags_Color_" + key, key);
}
