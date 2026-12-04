namespace RackPulse.Contracts.Tags;

/// <summary>Entidad que admite etiquetas.</summary>
public enum TagTargetKind
{
    /// <summary>Equipo montado en rack.</summary>
    Device = 0,

    /// <summary>Local.</summary>
    Site = 1,

    /// <summary>Red LAN o VLAN.</summary>
    Network = 2,
}

/// <summary>Referencia ligera a una etiqueta (la que viaja dentro de las filas de Recursos, Redes y búsqueda).</summary>
/// <param name="Id">Etiqueta.</param>
/// <param name="Name">Nombre visible.</param>
/// <param name="ColorTokenKey">Clave de <see cref="TagColorTokens.Keys"/>.</param>
public sealed record TagRefDto(TagId Id, string Name, string ColorTokenKey);

/// <summary>Etiqueta del catálogo de la organización, con sus usos.</summary>
/// <param name="Id">Etiqueta.</param>
/// <param name="Name">Nombre visible (≤48).</param>
/// <param name="ColorTokenKey">Clave de token de color del tema.</param>
/// <param name="SortOrder">Orden de presentación.</param>
/// <param name="DeviceCount">Equipos etiquetados.</param>
/// <param name="SiteCount">Locales etiquetados.</param>
/// <param name="NetworkCount">Redes etiquetadas.</param>
public sealed record TagDto(
    TagId Id,
    string Name,
    string ColorTokenKey,
    int SortOrder = 0,
    int DeviceCount = 0,
    int SiteCount = 0,
    int NetworkCount = 0)
{
    /// <summary>Referencia ligera.</summary>
    public TagRefDto ToRef() => new(Id, Name, ColorTokenKey);
}

/// <summary>Datos editables de una etiqueta.</summary>
/// <param name="Name">Nombre (se recorta; ≤48; único por organización sin distinguir mayúsculas ni acentos).</param>
/// <param name="ColorTokenKey">Clave de <see cref="TagColorTokens.Keys"/>.</param>
public sealed record TagDraft(string Name, string ColorTokenKey);

/// <summary>Lista cerrada de tokens de color del tema admitidos para una etiqueta (nunca hex).</summary>
public static class TagColorTokens
{
    /// <summary>Longitud máxima del nombre.</summary>
    public const int MaxNameLength = 48;

    /// <summary>Token por defecto.</summary>
    public const string Default = "RpAccentBrush";

    /// <summary>Tokens <c>Rp*Brush</c> permitidos (los mismos que ofrece el selector de color de las redes).</summary>
    public static IReadOnlyList<string> Keys { get; } = new[]
    {
        "RpPortFreeBrush",
        "RpAccentBrush",
        "RpAccentHoverBrush",
        "RpAccentPressedBrush",
        "RpLinkUpBrush",
        "RpPoeBrush",
        "RpLinkDownBrush",
        "RpTextSecondaryBrush",
    };

    /// <summary>Indica si la clave pertenece a la lista cerrada.</summary>
    public static bool IsValid(string? key) => key is not null && Keys.Contains(key, StringComparer.Ordinal);
}
