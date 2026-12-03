using System.Reflection;

namespace RackPulse.Core.Diagnostics;

/// <summary>
/// ORC-256: versión de la aplicación leída de los metadatos del ensamblado (fuente de verdad: <c>&lt;Version&gt;</c> y
/// <c>AssemblyMetadata("Milestone")</c> del csproj). Parseo tolerante de <c>AssemblyInformationalVersion</c>
/// (<c>0.2.0</c>, <c>0.2.0+abc1234</c>, <c>0.2.0-beta.1+abc1234</c>) y texto listo para copiar al portapapeles.
/// </summary>
/// <param name="Version">Versión sin metadatos de compilación (antes de «+»).</param>
/// <param name="BuildMetadata">Metadatos de compilación (hash de commit…) o nulo.</param>
/// <param name="InformationalVersion">Cadena informativa completa tal como está en el ensamblado.</param>
/// <param name="Milestone">Hito («M2») o nulo.</param>
public sealed record AppVersionInfo(string Version, string? BuildMetadata, string InformationalVersion, string? Milestone)
{
    /// <summary>Versión por defecto cuando el ensamblado no declara ninguna.</summary>
    public const string UnknownVersion = "0.0.0";

    /// <summary>Hash corto (7 caracteres) de <see cref="BuildMetadata"/>, o los metadatos tal cual si son más cortos; nulo si no hay.</summary>
    public string? ShortBuild => string.IsNullOrEmpty(BuildMetadata) ? null : BuildMetadata.Length > 7 ? BuildMetadata[..7] : BuildMetadata;

    /// <summary>Texto de compilación para mostrar: la cadena informativa (o la versión si está vacía).</summary>
    public string BuildText => string.IsNullOrEmpty(InformationalVersion) ? Version : InformationalVersion;

    /// <summary>Parsea una cadena informativa y un hito (ambos opcionales).</summary>
    /// <param name="informationalVersion">Valor de <c>AssemblyInformationalVersion</c>.</param>
    /// <param name="milestone">Valor del metadato <c>Milestone</c>.</param>
    /// <returns>La información de versión.</returns>
    public static AppVersionInfo Parse(string? informationalVersion, string? milestone = null)
    {
        var info = informationalVersion?.Trim() ?? string.Empty;
        var plus = info.IndexOf('+', StringComparison.Ordinal);
        var version = plus >= 0 ? info[..plus] : info;
        var meta = plus >= 0 ? info[(plus + 1)..].Trim() : null;
        if (string.IsNullOrWhiteSpace(version))
        {
            version = UnknownVersion;
        }

        var ms = string.IsNullOrWhiteSpace(milestone) ? null : milestone.Trim();
        return new AppVersionInfo(version.Trim(), string.IsNullOrEmpty(meta) ? null : meta, info, ms);
    }

    /// <summary>Lee la versión del ensamblado indicado.</summary>
    /// <param name="assembly">Ensamblado de la aplicación.</param>
    /// <returns>La información de versión.</returns>
    public static AppVersionInfo FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3);
        var milestone = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Milestone")?.Value;
        return Parse(informational, milestone);
    }

    /// <summary>Texto para copiar al portapapeles (producto, versión, compilación, hito y líneas de entorno opcionales).</summary>
    /// <param name="environmentLines">Líneas adicionales (por ejemplo «.NET 8.0.x»), o nulo.</param>
    /// <returns>Texto multilínea.</returns>
    public string ToClipboardText(IEnumerable<string>? environmentLines = null)
    {
        var lines = new List<string>
        {
            $"RackPulse {Version}",
            $"Build: {BuildText}",
        };
        if (Milestone is not null)
        {
            lines.Add($"Milestone: {Milestone}");
        }

        if (environmentLines is not null)
        {
            lines.AddRange(environmentLines.Where(l => !string.IsNullOrWhiteSpace(l)));
        }

        return string.Join(Environment.NewLine, lines);
    }
}
