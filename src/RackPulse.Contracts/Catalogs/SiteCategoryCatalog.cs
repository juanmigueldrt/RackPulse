namespace RackPulse.Contracts.Catalogs;

// ORC-236 — Categoría de local (columna Sites.Category, TEXT NULL, máx. 32). Se persiste la clave canónica en inglés
// («Restaurant»); nulo = sin categoría (compatibilidad total con los locales existentes).

/// <summary>Descripción de una categoría de local.</summary>
/// <param name="Key">Clave canónica persistida («Restaurant»).</param>
/// <param name="LabelEs">Etiqueta en español.</param>
/// <param name="LabelEn">Etiqueta en inglés.</param>
/// <param name="ResourceKey">Clave del <c>.resw</c> («SiteCategory_Restaurant»).</param>
/// <param name="Keywords">Palabras clave de búsqueda (es/en, sin acentos).</param>
public sealed record SiteCategoryInfo(string Key, string LabelEs, string LabelEn, string ResourceKey, IReadOnlyList<string> Keywords)
{
    /// <summary>Clave de <c>ReportTextProvider</c> para PDF («Pdf_SiteCategory_Restaurant»).</summary>
    public string PdfTextKey => "Pdf_SiteCategory_" + Key;

    /// <summary>Clave de <c>ReportTextProvider</c> para CSV («Csv_SiteCategory_Restaurant»).</summary>
    public string CsvTextKey => "Csv_SiteCategory_" + Key;

    /// <summary>Etiqueta en el idioma indicado (nulo o desconocido = español).</summary>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Etiqueta.</returns>
    public string Label(string? language) => CatalogText.IsEnglish(language) ? LabelEn : LabelEs;
}

/// <summary>Catálogo de categorías de local (<c>SiteDto.Category</c>).</summary>
public static class SiteCategoryCatalog
{
    /// <summary>Longitud máxima persistida (<c>Sites.Category</c>).</summary>
    public const int MaxLength = 32;

    /// <summary>Clave <c>.resw</c> de la opción «sin categoría».</summary>
    public const string NoneResourceKey = "SiteEdit_CategoryNone";

    /// <summary>Etiqueta en español de «sin categoría».</summary>
    public const string NoneLabelEs = "Sin categoría";

    /// <summary>Etiqueta en inglés de «sin categoría».</summary>
    public const string NoneLabelEn = "No category";

    /// <summary>Restaurante.</summary>
    public const string Restaurant = "Restaurant";

    /// <summary>Bar / cafetería.</summary>
    public const string BarCafe = "BarCafe";

    /// <summary>Oficina.</summary>
    public const string Office = "Office";

    /// <summary>Industrial / planta.</summary>
    public const string Industrial = "Industrial";

    /// <summary>CPD / centro de datos.</summary>
    public const string DataCenter = "DataCenter";

    /// <summary>Almacén / logística.</summary>
    public const string Warehouse = "Warehouse";

    /// <summary>Otro.</summary>
    public const string Other = "Other";

    private static readonly IReadOnlyList<SiteCategoryInfo> Entries = new[]
    {
        Info(Restaurant, "Restaurante", "Restaurant", "restaurante restaurant comedor hosteleria hospitality"),
        Info(BarCafe, "Bar / Cafetería", "Bar / Café", "bar cafeteria cafe coffee pub hosteleria hospitality"),
        Info(Office, "Oficina", "Office", "oficina office despacho sede"),
        Info(Industrial, "Industrial / Planta", "Industrial / Plant", "industrial planta plant fabrica factory nave"),
        Info(DataCenter, "CPD / Centro de datos", "Data center", "cpd datacenter centro datos data center"),
        Info(Warehouse, "Almacén / Logística", "Warehouse / Logistics", "almacen logistica warehouse logistics deposito"),
        Info(Other, "Otro", "Other", "otro other"),
    };

    /// <summary>Todas las categorías, en orden de presentación.</summary>
    public static IReadOnlyList<SiteCategoryInfo> All => Entries;

    /// <summary>Descripción de una clave (sin mayúsculas), o nula si es nula, vacía o desconocida.</summary>
    /// <param name="key">Clave.</param>
    /// <returns>Descripción o nula.</returns>
    public static SiteCategoryInfo? Get(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var k = key.Trim();
        return Entries.FirstOrDefault(e => string.Equals(e.Key, k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Etiqueta localizada: la del catálogo; «Sin categoría» si es nula o vacía; el valor tal cual si es desconocido.
    /// </summary>
    /// <param name="key">Clave.</param>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Etiqueta.</returns>
    public static string Label(string? key, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return CatalogText.IsEnglish(language) ? NoneLabelEn : NoneLabelEs;
        return Get(key)?.Label(language) ?? key.Trim();
    }

    /// <summary>Indica si una categoría coincide con la consulta por etiqueta es/en, clave o palabras clave.</summary>
    /// <param name="key">Clave de la categoría.</param>
    /// <param name="query">Consulta.</param>
    /// <returns>Verdadero si coincide.</returns>
    public static bool MatchesQuery(string? key, string? query)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var info = Get(key);
        if (info is null) return CatalogText.Matches(query, new[] { key });
        return CatalogText.Matches(query, info.Keywords.Prepend(info.Key).Prepend(info.LabelEn).Prepend(info.LabelEs));
    }

    /// <summary>Claves de las categorías que coinciden con una consulta.</summary>
    /// <param name="query">Consulta.</param>
    /// <returns>Claves.</returns>
    public static IReadOnlyList<string> KeysMatching(string? query)
        => Entries.Where(e => MatchesQuery(e.Key, query)).Select(e => e.Key).ToArray();

    /// <summary>
    /// Normaliza un valor de entrada: nulo/vacío → nulo; clave o etiqueta (es/en) conocida → clave canónica; otro valor →
    /// recortado y limitado a <see cref="MaxLength"/>.
    /// </summary>
    /// <param name="value">Valor.</param>
    /// <returns>Clave normalizada o nula.</returns>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        var n = CatalogText.Normalize(v);
        var match = Entries.FirstOrDefault(e => string.Equals(e.Key, v, StringComparison.OrdinalIgnoreCase)
            || CatalogText.Normalize(e.LabelEs) == n || CatalogText.Normalize(e.LabelEn) == n);
        if (match is not null) return match.Key;
        return v.Length > MaxLength ? v[..MaxLength] : v;
    }

    private static SiteCategoryInfo Info(string key, string es, string en, string keywords)
        => new(key, es, en, "SiteCategory_" + key, keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
