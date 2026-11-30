namespace RackPulse.Contracts.Hierarchy;

// P3 · ORC-228 — «Persona responsable» con herencia desde la planta.
// Columnas (P3SchemaUpdate, TEXT(128) NULL): Sites.ResponsiblePerson, Floors.ResponsiblePerson,
// Rooms.ResponsiblePerson, Devices.ResponsiblePerson.
//
// Regla de herencia (única, centralizada en ResponsiblePersonResolver):
//  - Sitio y planta: solo su valor propio (no heredan; la planta es la raíz de la herencia).
//  - Sala: su valor propio; si está vacío o en blanco → el de su planta.
//  - Equipo (Device): su valor propio; si está vacío → el de la planta de su rack (Rack.FloorId). El equipo NO hereda
//    de la sala ni del sitio. Rack sin colocar (sin planta) → no hereda.
//  - Si la planta también está vacía → sin responsable (Effective = null, IsInherited = false). No se sube al sitio.
//
// Semántica de escritura en los drafts/commands (SiteDraft, FloorDraft, RoomDraft, CreateDeviceCommand,
// UpdateDeviceCommand): ResponsiblePerson nulo = CONSERVAR el valor actual (compatibilidad con los llamadores
// existentes); cadena vacía o en blanco = BORRARLO (pasa a heredar); cualquier otro valor se recorta y se guarda.

/// <summary>Origen del responsable efectivo.</summary>
public enum ResponsiblePersonSource
{
    /// <summary>Sin responsable.</summary>
    None,

    /// <summary>Valor propio del elemento.</summary>
    Own,

    /// <summary>Heredado de la planta.</summary>
    InheritedFromFloor
}

/// <summary>Responsable resuelto de un elemento.</summary>
/// <param name="Own">Valor propio normalizado (nulo si vacío).</param>
/// <param name="Effective">Valor efectivo (propio o heredado), o nulo.</param>
/// <param name="Source">Origen del valor efectivo.</param>
public sealed record ResponsiblePersonInfo(string? Own, string? Effective, ResponsiblePersonSource Source)
{
    /// <summary>Indica si el valor efectivo viene de la planta.</summary>
    public bool IsInherited => Source == ResponsiblePersonSource.InheritedFromFloor;

    /// <summary>Sin responsable.</summary>
    public static ResponsiblePersonInfo None { get; } = new(null, null, ResponsiblePersonSource.None);
}

/// <summary>Resolución pura de la herencia (sin acceso a datos).</summary>
public static class ResponsiblePersonResolver
{
    /// <summary>Longitud máxima persistida.</summary>
    public const int MaxLength = 128;

    /// <summary>Normaliza un valor: recorta; vacío o en blanco → nulo; trunca a <see cref="MaxLength"/>.</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Valor normalizado o nulo.</returns>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > MaxLength ? trimmed[..MaxLength] : trimmed;
    }

    /// <summary>Resuelve el responsable de una sala o equipo a partir de su valor propio y el de su planta.</summary>
    /// <param name="own">Valor propio.</param>
    /// <param name="floorResponsible">Valor de la planta (nulo si no tiene planta).</param>
    /// <returns>El responsable resuelto.</returns>
    public static ResponsiblePersonInfo Resolve(string? own, string? floorResponsible)
    {
        var o = Normalize(own);
        if (o is not null) return new ResponsiblePersonInfo(o, o, ResponsiblePersonSource.Own);
        var f = Normalize(floorResponsible);
        return f is null ? ResponsiblePersonInfo.None : new ResponsiblePersonInfo(null, f, ResponsiblePersonSource.InheritedFromFloor);
    }

    /// <summary>Resuelve un elemento raíz (sitio o planta), que no hereda.</summary>
    /// <param name="own">Valor propio.</param>
    /// <returns>El responsable resuelto.</returns>
    public static ResponsiblePersonInfo ResolveRoot(string? own)
    {
        var o = Normalize(own);
        return o is null ? ResponsiblePersonInfo.None : new ResponsiblePersonInfo(o, o, ResponsiblePersonSource.Own);
    }

    /// <summary>
    /// Aplica la semántica de escritura de los drafts: nulo = conservar <paramref name="current"/>; vacío = borrar;
    /// otro valor = normalizado.
    /// </summary>
    /// <param name="current">Valor actual persistido.</param>
    /// <param name="requested">Valor pedido en el draft.</param>
    /// <returns>Valor a persistir.</returns>
    public static string? ApplyEdit(string? current, string? requested)
        => requested is null ? current : Normalize(requested);
}
