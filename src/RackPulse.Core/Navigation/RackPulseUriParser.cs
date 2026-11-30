using RackPulse.Contracts.Navigation;

namespace RackPulse.Core.Navigation;

/// <summary>
/// Parser y formateador puro de enlaces <c>rackpulse://{tipo}/{guid}</c> (P2 · ORC-216).
/// <para>
/// Reglas estrictas: esquema y tipo sin distinguir mayúsculas; exactamente un segmento con un GUID en formato «D»
/// (<c>xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx</c>, sin llaves) distinto de <see cref="Guid.Empty"/>; se tolera una barra
/// final y espacios exteriores. Se rechazan usuario, puerto, consulta, fragmento, escapes <c>%</c>, segmentos extra y
/// entradas de más de <see cref="MaxLength"/> caracteres. <see cref="TryParse(string?, out RackPulseDeepLink?)"/> nunca lanza.
/// </para>
/// </summary>
public static class RackPulseUriParser
{
    /// <summary>Longitud máxima aceptada (protege la activación por protocolo frente a entradas abusivas).</summary>
    public const int MaxLength = 256;

    private const string Prefix = RackPulseDeepLink.Scheme + "://";

    private static readonly (DeepLinkTarget Target, string Host)[] Hosts =
    {
        (DeepLinkTarget.Site, "site"),
        (DeepLinkTarget.Floor, "floor"),
        (DeepLinkTarget.Room, "room"),
        (DeepLinkTarget.Rack, "rack"),
        (DeepLinkTarget.Device, "device"),
        (DeepLinkTarget.Port, "port"),
    };

    /// <summary>Intenta interpretar un enlace.</summary>
    /// <param name="value">Texto del enlace.</param>
    /// <param name="link">Enlace validado, o nulo.</param>
    /// <returns>Verdadero si es un enlace RackPulse válido.</returns>
    public static bool TryParse(string? value, out RackPulseDeepLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (text.Length > MaxLength || !text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var rest = text.AsSpan(Prefix.Length);
        if (rest.Length > 0 && rest[^1] == '/') rest = rest[..^1];
        foreach (var c in rest)
        {
            if (c is '?' or '#' or '%' or '@' or ':' or '\\' || char.IsWhiteSpace(c) || char.IsControl(c)) return false;
        }

        var slash = rest.IndexOf('/');
        if (slash <= 0) return false;
        var host = rest[..slash];
        var idPart = rest[(slash + 1)..];
        if (idPart.IndexOf('/') >= 0) return false;

        DeepLinkTarget? target = null;
        foreach (var (t, h) in Hosts)
        {
            if (host.Equals(h, StringComparison.OrdinalIgnoreCase))
            {
                target = t;
                break;
            }
        }
        if (target is null) return false;
        if (!Guid.TryParseExact(idPart, "D", out var id) || id == Guid.Empty) return false;

        link = new RackPulseDeepLink(target.Value, id);
        return true;
    }

    /// <summary>Intenta interpretar un <see cref="Uri"/> (activación por protocolo).</summary>
    /// <param name="uri">URI recibido.</param>
    /// <param name="link">Enlace validado, o nulo.</param>
    /// <returns>Verdadero si es un enlace RackPulse válido.</returns>
    public static bool TryParse(Uri? uri, out RackPulseDeepLink? link)
    {
        link = null;
        return uri is not null && TryParse(uri.OriginalString, out link);
    }

    /// <summary>Formatea un enlace canónico (<c>rackpulse://rack/{guid}</c>, en minúsculas).</summary>
    /// <param name="target">Tipo de recurso.</param>
    /// <param name="id">Identificador (no vacío).</param>
    /// <returns>Texto del enlace.</returns>
    /// <exception cref="ArgumentException">Si <paramref name="id"/> es <see cref="Guid.Empty"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="target"/> no es un valor definido.</exception>
    public static string Build(DeepLinkTarget target, Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("El identificador del enlace no puede estar vacío.", nameof(id));
        return Prefix + HostOf(target) + "/" + id.ToString("D");
    }

    /// <summary>Formatea un enlace canónico.</summary>
    /// <param name="link">Enlace.</param>
    /// <returns>Texto del enlace.</returns>
    public static string Build(RackPulseDeepLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return Build(link.Target, link.Id);
    }

    /// <summary>Construye un <see cref="Uri"/> absoluto canónico.</summary>
    /// <param name="target">Tipo de recurso.</param>
    /// <param name="id">Identificador (no vacío).</param>
    /// <returns>URI del enlace.</returns>
    public static Uri BuildUri(DeepLinkTarget target, Guid id) => new(Build(target, id), UriKind.Absolute);

    private static string HostOf(DeepLinkTarget target)
    {
        foreach (var (t, h) in Hosts)
        {
            if (t == target) return h;
        }
        throw new ArgumentOutOfRangeException(nameof(target), target, "Tipo de enlace no soportado.");
    }
}
