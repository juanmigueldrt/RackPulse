using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using RackPulse.Contracts.Search;

namespace RackPulse.App.ViewModels.Search;

/// <summary>
/// Fila del desplegable de la búsqueda global <c>Ctrl+K</c> (ORC-201). El desplegable es una lista plana:
/// encabezado de grupo, sus resultados, siguiente encabezado… Solo <see cref="GlobalSearchResultSuggestion"/> navega.
/// </summary>
public abstract class GlobalSearchSuggestion
{
    /// <summary>Indica si elegir la fila navega a algún sitio.</summary>
    public abstract bool IsNavigable { get; }

    /// <summary>Aplana los grupos del servicio en filas (encabezado + resultados por grupo).</summary>
    /// <param name="groups">Grupos devueltos por <see cref="IGlobalSearchService"/>.</param>
    /// <param name="query">Texto buscado (para el mensaje «sin resultados»).</param>
    /// <returns>Filas listas para <c>AutoSuggestBox.ItemsSource</c>.</returns>
    public static IReadOnlyList<GlobalSearchSuggestion> Flatten(IReadOnlyList<GlobalSearchGroupDto> groups, string query)
    {
        var rows = new List<GlobalSearchSuggestion>();
        foreach (var group in groups)
        {
            if (group.Items.Count == 0)
            {
                continue;
            }

            rows.Add(new GlobalSearchHeaderSuggestion(group.Header, group.Items.Count));
            foreach (var item in group.Items)
            {
                rows.Add(new GlobalSearchResultSuggestion(item));
            }
        }

        if (rows.Count == 0)
        {
            rows.Add(new GlobalSearchMessageSuggestion($"Sin resultados para «{query.Trim()}»"));
        }

        return rows;
    }
}

/// <summary>Encabezado de grupo («RACKS · 2»). No seleccionable a efectos de navegación.</summary>
public sealed class GlobalSearchHeaderSuggestion : GlobalSearchSuggestion
{
    /// <summary>Crea el encabezado.</summary>
    public GlobalSearchHeaderSuggestion(string header, int count)
    {
        Header = header.ToUpperInvariant();
        CountText = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>Texto del grupo en versalitas.</summary>
    public string Header { get; }

    /// <summary>Número de resultados del grupo.</summary>
    public string CountText { get; }

    /// <inheritdoc />
    public override bool IsNavigable => false;

    /// <inheritdoc />
    public override string ToString() => Header;
}

/// <summary>Mensaje informativo (sin resultados, búsqueda no disponible…). No navega.</summary>
public sealed class GlobalSearchMessageSuggestion : GlobalSearchSuggestion
{
    /// <summary>Crea el mensaje.</summary>
    public GlobalSearchMessageSuggestion(string message) => Message = message;

    /// <summary>Texto del mensaje.</summary>
    public string Message { get; }

    /// <inheritdoc />
    public override bool IsNavigable => false;

    /// <inheritdoc />
    public override string ToString() => Message;
}

/// <summary>Resultado navegable: icono por tipo, título, subtítulo y distintivo opcional.</summary>
public sealed class GlobalSearchResultSuggestion : GlobalSearchSuggestion
{
    /// <summary>Crea la fila a partir del DTO del servicio.</summary>
    public GlobalSearchResultSuggestion(GlobalSearchResultDto result)
    {
        Result = result ?? throw new ArgumentNullException(nameof(result));
    }

    /// <summary>Resultado original (destino de navegación).</summary>
    public GlobalSearchResultDto Result { get; }

    /// <summary>Texto principal.</summary>
    public string Title => Result.Title;

    /// <summary>Texto secundario.</summary>
    public string Subtitle => Result.Subtitle;

    /// <summary>Distintivo (IP, VLAN, código…), o cadena vacía.</summary>
    public string Badge => Result.Badge ?? string.Empty;

    /// <summary>Visibilidad del subtítulo.</summary>
    public Visibility SubtitleVisibility => string.IsNullOrWhiteSpace(Result.Subtitle) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Visibilidad del distintivo.</summary>
    public Visibility BadgeVisibility => string.IsNullOrWhiteSpace(Result.Badge) ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public override bool IsNavigable => true;

    /// <summary>
    /// Geometría del icono del tipo (iconos <c>RpIcon*</c> de <c>Themes/Icons.xaml</c>). Una instancia nueva por
    /// llamada: cada <c>PathIcon</c> necesita la suya.
    /// </summary>
    public Geometry? CreateIconGeometry()
    {
        var key = Result.Category switch
        {
            GlobalSearchCategory.Rack => "RpIconRack",
            GlobalSearchCategory.Device => "RpIconSwitch",
            GlobalSearchCategory.Port => "RpIconPatchPanel",
            GlobalSearchCategory.Outlet => "RpIconWallOutlet",
            _ => "RpIconEndpointPc",
        };

        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is string data)
        {
            return XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry;
        }

        return null;
    }

    /// <inheritdoc />
    public override string ToString() =>
        string.IsNullOrWhiteSpace(Result.Subtitle) ? $"{Result.CategoryLabel}: {Result.Title}" : $"{Result.CategoryLabel}: {Result.Title}, {Result.Subtitle}";
}
