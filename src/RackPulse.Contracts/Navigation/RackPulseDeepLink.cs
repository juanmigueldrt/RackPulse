namespace RackPulse.Contracts.Navigation;

// P2 · ORC-216 — Enlaces profundos rackpulse://<tipo>/<guid>. El parser/formateador puro vive en
// RackPulse.Core.Navigation.RackPulseUriParser; la activación por protocolo (Package.appxmanifest / AppInstance) y la
// navegación real son de la integración App (P2-B).

/// <summary>Tipo de recurso apuntado por un enlace <c>rackpulse://</c>.</summary>
public enum DeepLinkTarget
{
    /// <summary>Local (<c>rackpulse://site/{guid}</c>).</summary>
    Site,

    /// <summary>Planta (<c>rackpulse://floor/{guid}</c>).</summary>
    Floor,

    /// <summary>Sala (<c>rackpulse://room/{guid}</c>).</summary>
    Room,

    /// <summary>Rack (<c>rackpulse://rack/{guid}</c>).</summary>
    Rack,

    /// <summary>Equipo (<c>rackpulse://device/{guid}</c>).</summary>
    Device,

    /// <summary>Puerto (<c>rackpulse://port/{guid}</c>).</summary>
    Port
}

/// <summary>Enlace profundo ya validado.</summary>
/// <param name="Target">Tipo de recurso.</param>
/// <param name="Id">Identificador (nunca <see cref="Guid.Empty"/>).</param>
public sealed record RackPulseDeepLink(DeepLinkTarget Target, Guid Id)
{
    /// <summary>Esquema URI registrado por la app.</summary>
    public const string Scheme = "rackpulse";
}
