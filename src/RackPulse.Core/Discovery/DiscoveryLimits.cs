namespace RackPulse.Core.Discovery;

/// <summary>Límites del descubrimiento (un barrido nunca debe parecer un ataque a la red).</summary>
public static class DiscoveryLimits
{
    /// <summary>Máximo de hosts por barrido (un /22).</summary>
    public const int MaxHostsPerScan = 1024;

    /// <summary>Sondeos simultáneos.</summary>
    public const int MaxParallelism = 32;

    /// <summary>Tiempo de espera por host en milisegundos.</summary>
    public const int ProbeTimeoutMs = 750;
}
