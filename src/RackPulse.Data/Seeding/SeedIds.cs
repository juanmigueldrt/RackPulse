using System.Security.Cryptography;
using System.Text;

namespace RackPulse.Data.Seeding;

/// <summary>
/// GUID deterministas idénticos a los del mock de la Fase 1 (SHA-256 truncado a 128 bits), para que los
/// <c>RackId</c>, <c>PortId</c>, <c>OutletId</c>… persistidos sean los mismos que ya usa la UI aprobada en GATE-01.
/// </summary>
internal static class SeedIds
{
    /// <summary>Prefijo de <c>MockDataSeed</c> (racks, equipos, puertos frontales, rosetas, equipos finales).</summary>
    private const string NetworkPrefix = "rackpulse/";

    /// <summary>Prefijo de <c>MockWorkspaceStore</c> (locales, plantas, puertos traseros, redes, usuarios…).</summary>
    private const string WorkspacePrefix = "rackpulse/workspace/";

    /// <summary>Prefijo propio para filas que el mock no identificaba (conexiones, asignaciones).</summary>
    private const string DataPrefix = "rackpulse/data/";

    /// <summary>GUID con el prefijo de <c>MockDataSeed.Det</c>.</summary>
    public static Guid Network(string key) => Hash(NetworkPrefix + key);

    /// <summary>GUID con el prefijo de <c>MockWorkspaceStore.Det</c>.</summary>
    public static Guid Workspace(string key) => Hash(WorkspacePrefix + key);

    /// <summary>GUID con el prefijo propio de RackPulse.Data.</summary>
    public static Guid Data(string key) => Hash(DataPrefix + key);

    private static Guid Hash(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return new Guid(hash.AsSpan(0, 16));
    }
}
