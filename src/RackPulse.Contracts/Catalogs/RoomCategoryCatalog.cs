namespace RackPulse.Contracts.Catalogs;

// ORC-236 — Categorías de sala/zona. RoomEntity.Category guarda el valor canónico histórico en español («CPD / Racks»,
// «Cocina»…), por lo que los datos y la semilla existentes siguen siendo válidos sin migración. Un valor personalizado
// desconocido se conserva tal cual.

/// <summary>Descripción de una categoría de sala.</summary>
/// <param name="CanonicalValue">Valor guardado en <c>RoomEntity.Category</c> («Cocina»).</param>
/// <param name="Key">Clave estable («Kitchen»).</param>
/// <param name="LabelEs">Etiqueta en español.</param>
/// <param name="LabelEn">Etiqueta en inglés.</param>
/// <param name="ResourceKey">Clave del <c>.resw</c> («RoomCategory_Kitchen»).</param>
/// <param name="Keywords">Palabras clave de búsqueda (es/en, sin acentos).</param>
/// <param name="IsLegacy">Categoría heredada (anterior a ORC-236).</param>
public sealed record RoomCategoryInfo(
    string CanonicalValue,
    string Key,
    string LabelEs,
    string LabelEn,
    string ResourceKey,
    IReadOnlyList<string> Keywords,
    bool IsLegacy = false)
{
    /// <summary>Etiqueta en el idioma indicado (nulo o desconocido = español).</summary>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Etiqueta.</returns>
    public string Label(string? language) => CatalogText.IsEnglish(language) ? LabelEn : LabelEs;
}

/// <summary>Catálogo de categorías de sala (<c>RoomDto.Category</c>).</summary>
public static class RoomCategoryCatalog
{
    private static readonly IReadOnlyList<RoomCategoryInfo> Entries = new[]
    {
        // Heredadas (P1): valores canónicos sin cambios.
        Info("CPD / Racks", "DataRoom", "CPD / Racks", "Data room / Racks", "cpd rack racks tecnica datos data room server", true),
        Info("Oficinas", "Offices", "Oficinas", "Offices", "oficinas oficina offices office puestos", true),
        Info("Comunicaciones", "Comms", "Comunicaciones", "Communications", "comunicaciones comms telecom", true),
        Info("Almacén", "Storage", "Almacén", "Storage", "almacen storage deposito", true),
        Info("Sala de reuniones", "MeetingRoom", "Sala de reuniones", "Meeting room", "reuniones reunion meeting conference", true),
        Info("Otros", "Others", "Otros", "Other", "otros otro other", true),
        // ORC-236 · Hostelería y oficinas.
        Info("Barra", "Bar", "Barra", "Bar counter", "barra bar counter"),
        Info("Comedor / Salón", "DiningRoom", "Comedor / Salón", "Dining room / Hall", "comedor salon dining hall restaurante"),
        Info("Cocina", "Kitchen", "Cocina", "Kitchen", "cocina kitchen"),
        Info("Terraza", "Terrace", "Terraza", "Terrace", "terraza terrace exterior patio"),
        Info("Almacén / Cámara", "ColdStorage", "Almacén / Cámara", "Storage / Cold room", "almacen camara frigorifica cold room storage"),
        Info("Caja / Recepción", "Checkout", "Caja / Recepción", "Checkout / Reception", "caja recepcion checkout reception cobro tpv"),
        Info("Despacho", "PrivateOffice", "Despacho", "Private office", "despacho private office direccion"),
    };

    /// <summary>Valores canónicos heredados (anteriores a ORC-236), en su orden original.</summary>
    public static IReadOnlyList<string> LegacyValues { get; } = Entries.Where(e => e.IsLegacy).Select(e => e.CanonicalValue).ToArray();

    /// <summary>Todas las categorías, en orden de presentación.</summary>
    public static IReadOnlyList<RoomCategoryInfo> All => Entries;

    /// <summary>Descripción de un valor (canónico, clave o etiqueta es/en; sin mayúsculas ni acentos), o nula si es desconocido.</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Descripción o nula.</returns>
    public static RoomCategoryInfo? Get(string? value)
    {
        var n = CatalogText.Normalize(value);
        if (n.Length == 0) return null;
        return Entries.FirstOrDefault(e => CatalogText.Normalize(e.CanonicalValue) == n)
            ?? Entries.FirstOrDefault(e => CatalogText.Normalize(e.Key) == n || CatalogText.Normalize(e.LabelEn) == n || CatalogText.Normalize(e.LabelEs) == n);
    }

    /// <summary>Etiqueta localizada de un valor; un valor desconocido se devuelve tal cual (vacío si es nulo).</summary>
    /// <param name="value">Valor guardado.</param>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Etiqueta.</returns>
    public static string Label(string? value, string? language = null)
        => Get(value)?.Label(language) ?? value?.Trim() ?? string.Empty;

    /// <summary>Valor a guardar: el canónico si el texto es una categoría conocida (en cualquier idioma); si no, el texto recortado.</summary>
    /// <param name="value">Texto introducido.</param>
    /// <returns>Valor canónico o personalizado (vacío si es nulo).</returns>
    public static string ToCanonical(string? value)
        => Get(value)?.CanonicalValue ?? value?.Trim() ?? string.Empty;

    /// <summary>Indica si una categoría coincide con la consulta por etiqueta es/en, valor, clave o palabras clave.</summary>
    /// <param name="value">Valor guardado.</param>
    /// <param name="query">Consulta.</param>
    /// <returns>Verdadero si coincide.</returns>
    public static bool MatchesQuery(string? value, string? query)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var info = Get(value);
        if (info is null) return CatalogText.Matches(query, new[] { value });
        return CatalogText.Matches(query, info.Keywords.Prepend(info.Key).Prepend(info.CanonicalValue).Prepend(info.LabelEn).Prepend(info.LabelEs));
    }

    /// <summary>Valores canónicos de las categorías que coinciden con una consulta.</summary>
    /// <param name="query">Consulta.</param>
    /// <returns>Valores canónicos.</returns>
    public static IReadOnlyList<string> CanonicalValuesMatching(string? query)
        => Entries.Where(e => MatchesQuery(e.CanonicalValue, query)).Select(e => e.CanonicalValue).ToArray();

    private static RoomCategoryInfo Info(string canonical, string key, string es, string en, string keywords, bool legacy = false)
        => new(canonical, key, es, en, "RoomCategory_" + key, keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), legacy);
}
