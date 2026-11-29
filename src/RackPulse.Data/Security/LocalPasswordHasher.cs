using System.Security.Cryptography;
using System.Text;
using RackPulse.Contracts;

namespace RackPulse.Data.Security;

/// <summary>
/// Hash local de contraseñas con PBKDF2-SHA256 (P1 · ORC-210). Formato: <c>PBKDF2-SHA256$iteraciones$salBase64$hashBase64</c>.
/// <para>
/// Contraseñas de la demo (sembradas y aplicadas a usuarios sin contraseña de bases existentes), por rol:
/// Propietario y Administrador → <c>admin</c>; Técnico (editor) → <c>editor</c>; Lector → <c>viewer</c>.
/// Se inicia sesión con el correo, el nombre completo o el alias (parte local del correo, p. ej. <c>laura.gomez</c>).
/// </para>
/// </summary>
public static class LocalPasswordHasher
{
    /// <summary>Prefijo del formato.</summary>
    public const string Scheme = "PBKDF2-SHA256";

    /// <summary>Iteraciones por defecto (app local de escritorio; suficiente frente a un archivo SQLite copiado).</summary>
    public const int DefaultIterations = 100_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    private static readonly Dictionary<string, string> DemoHashCache = new(StringComparer.Ordinal);
    private static readonly object DemoHashLock = new();

    /// <summary>Contraseña demo de un rol.</summary>
    /// <param name="role">Rol.</param>
    /// <returns>La contraseña documentada.</returns>
    public static string DemoPasswordFor(UserRole role) => role switch
    {
        UserRole.Owner or UserRole.Admin => "admin",
        UserRole.Technician => "editor",
        _ => "viewer",
    };

    /// <summary>Hash demo de un rol (calculado una vez por proceso y reutilizado: la semilla no paga PBKDF2 por usuario).</summary>
    /// <param name="role">Rol.</param>
    /// <returns>El hash.</returns>
    public static string DemoHashFor(UserRole role)
    {
        var password = DemoPasswordFor(role);
        lock (DemoHashLock)
        {
            if (!DemoHashCache.TryGetValue(password, out var hash))
            {
                hash = Hash(password);
                DemoHashCache[password] = hash;
            }
            return hash;
        }
    }

    /// <summary>Calcula el hash de una contraseña con sal aleatoria.</summary>
    /// <param name="password">Contraseña.</param>
    /// <param name="iterations">Iteraciones.</param>
    /// <returns>El hash en el formato del esquema.</returns>
    public static string Hash(string password, int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return $"{Scheme}${iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>Comprueba una contraseña contra un hash (comparación en tiempo constante).</summary>
    /// <param name="password">Contraseña.</param>
    /// <param name="stored">Hash guardado, o nulo.</param>
    /// <returns>Verdadero si coincide.</returns>
    public static bool Verify(string password, string? stored)
    {
        if (password is null || string.IsNullOrWhiteSpace(stored)) return false;
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme || !int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
