namespace RackPulse.Core.Appearance;

/// <summary>Modo de tema elegido por el usuario.</summary>
public enum ThemeMode
{
    /// <summary>Tema claro (por defecto).</summary>
    Light,

    /// <summary>Tema oscuro.</summary>
    Dark,

    /// <summary>Automático: sigue el modo de aplicaciones de Windows.</summary>
    System,
}

/// <summary>
/// Reglas del modo de tema sin dependencias de Windows, para poder probarlas: qué tema se aplica y cómo se
/// guarda la elección en el archivo de preferencias.
/// </summary>
public static class ThemeModePolicy
{
    /// <summary>Modo cuando no hay preferencia guardada o no se entiende.</summary>
    public const ThemeMode Default = ThemeMode.Light;

    /// <summary>Verdadero si el modo se traduce en tema oscuro.</summary>
    /// <param name="mode">Modo elegido.</param>
    /// <param name="systemIsDark">Windows está en modo oscuro de aplicaciones.</param>
    /// <returns>Si hay que aplicar el tema oscuro.</returns>
    public static bool IsDark(ThemeMode mode, bool systemIsDark) => mode switch
    {
        ThemeMode.Dark => true,
        ThemeMode.System => systemIsDark,
        _ => false,
    };

    /// <summary>Texto que se guarda para un modo.</summary>
    /// <param name="mode">Modo elegido.</param>
    /// <returns>El nombre del modo.</returns>
    public static string ToStorage(ThemeMode mode) => mode switch
    {
        ThemeMode.Dark => "Dark",
        ThemeMode.System => "System",
        _ => "Light",
    };

    /// <summary>Lee un modo guardado; cualquier valor ausente o desconocido es <see cref="Default"/>.</summary>
    /// <param name="stored">Texto guardado.</param>
    /// <returns>El modo.</returns>
    public static ThemeMode Parse(string? stored) => stored?.Trim().ToUpperInvariant() switch
    {
        "DARK" => ThemeMode.Dark,
        "SYSTEM" => ThemeMode.System,
        _ => Default,
    };
}
