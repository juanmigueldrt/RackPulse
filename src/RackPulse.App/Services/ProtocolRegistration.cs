using Microsoft.Win32;
using RackPulse.Contracts.Navigation;
using RackPulse.Core.Navigation;

namespace RackPulse.App.Services;

/// <summary>Resultado del registro del protocolo <c>rackpulse://</c>.</summary>
/// <param name="Succeeded">Verdadero si la clave queda apuntando al ejecutable actual.</param>
/// <param name="Changed">Verdadero si se escribió algo (falso si ya estaba al día o si falló).</param>
/// <param name="ExecutablePath">Ruta del ejecutable registrado, o nula si no se pudo determinar.</param>
/// <param name="Error">Mensaje del fallo, o nulo.</param>
public sealed record ProtocolRegistrationResult(bool Succeeded, bool Changed, string? ExecutablePath, string? Error)
{
    /// <summary>Crea un resultado de fallo.</summary>
    /// <param name="exePath">Ruta del ejecutable, si se conoce.</param>
    /// <param name="error">Mensaje.</param>
    /// <returns>Resultado.</returns>
    public static ProtocolRegistrationResult Fail(string? exePath, string error) => new(false, false, exePath, error);
}

/// <summary>
/// P2 · ORC-216 — Registro del protocolo <c>rackpulse://</c> para la app WinUI 3 <em>unpackaged</em>
/// (<c>WindowsPackageType=None</c>): no hay <c>Package.appxmanifest</c>, así que se escribe en
/// <c>HKCU\Software\Classes\rackpulse</c> (por usuario, sin elevación).
/// <para>
/// Es idempotente (solo escribe los valores que difieren) y nunca lanza: cualquier fallo vuelve en
/// <see cref="ProtocolRegistrationResult.Error"/> para no impedir el arranque ni AutoVerify.
/// </para>
/// </summary>
public static class ProtocolRegistration
{
    /// <summary>Clave relativa a <c>HKEY_CURRENT_USER</c>.</summary>
    public const string ClassesKeyPath = @"Software\Classes\" + RackPulseDeepLink.Scheme;

    /// <summary>Valor por defecto de la clave del protocolo.</summary>
    public const string ProtocolDescription = "URL:RackPulse Protocol";

    /// <summary>
    /// Registra (o actualiza) el protocolo apuntando al ejecutable actual. Seguro de llamar en cada arranque.
    /// </summary>
    /// <param name="executablePath">Ruta del ejecutable; nula = <see cref="Environment.ProcessPath"/>.</param>
    /// <returns>Resultado limpio (nunca lanza).</returns>
    public static ProtocolRegistrationResult EnsureRegistered(string? executablePath = null)
    {
        string? exe = null;
        try
        {
            exe = ResolveExecutablePath(executablePath);
            if (exe is null)
            {
                return ProtocolRegistrationResult.Fail(null, "No se pudo determinar la ruta del ejecutable.");
            }

            if (!OperatingSystem.IsWindows())
            {
                return ProtocolRegistrationResult.Fail(exe, "El registro de protocolo solo está disponible en Windows.");
            }

            var command = BuildOpenCommand(exe);
            var icon = BuildDefaultIcon(exe);
            var changed = false;

            using var root = Registry.CurrentUser.CreateSubKey(ClassesKeyPath, writable: true);
            if (root is null)
            {
                return ProtocolRegistrationResult.Fail(exe, $"No se pudo abrir HKCU\\{ClassesKeyPath}.");
            }

            changed |= SetIfDifferent(root, string.Empty, ProtocolDescription);
            changed |= SetIfDifferent(root, "URL Protocol", string.Empty);

            using (var iconKey = root.CreateSubKey("DefaultIcon", writable: true))
            {
                if (iconKey is not null)
                {
                    changed |= SetIfDifferent(iconKey, string.Empty, icon);
                }
            }

            using (var commandKey = root.CreateSubKey(@"shell\open\command", writable: true))
            {
                if (commandKey is null)
                {
                    return ProtocolRegistrationResult.Fail(exe, "No se pudo crear shell\\open\\command.");
                }

                changed |= SetIfDifferent(commandKey, string.Empty, command);
            }

            return new ProtocolRegistrationResult(true, changed, exe, null);
        }
        catch (Exception ex)
        {
            // UnauthorizedAccessException, SecurityException, IOException… nunca deben impedir el arranque.
            System.Diagnostics.Debug.WriteLine($"ProtocolRegistration: {ex.GetType().Name}: {ex.Message}");
            return ProtocolRegistrationResult.Fail(exe, ex.Message);
        }
    }

    /// <summary>Indica si el protocolo ya apunta al ejecutable indicado (o al actual). Nunca lanza.</summary>
    /// <param name="executablePath">Ruta del ejecutable; nula = el actual.</param>
    /// <returns>Verdadero si el comando registrado coincide.</returns>
    public static bool IsRegistered(string? executablePath = null)
    {
        try
        {
            var exe = ResolveExecutablePath(executablePath);
            if (exe is null || !OperatingSystem.IsWindows())
            {
                return false;
            }

            using var commandKey = Registry.CurrentUser.OpenSubKey(ClassesKeyPath + @"\shell\open\command", writable: false);
            return commandKey?.GetValue(string.Empty) is string value
                && string.Equals(value, BuildOpenCommand(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProtocolRegistration.IsRegistered: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Busca en los argumentos de línea de comandos el primero con esquema <c>rackpulse://</c> y lo interpreta con
    /// <see cref="RackPulseUriParser.TryParse(string?, out RackPulseDeepLink?)"/>. Nunca lanza.
    /// </summary>
    /// <param name="args">Argumentos (con o sin la ruta del ejecutable en la posición 0).</param>
    /// <returns>El enlace válido, o nulo si no hay ninguno (o el primero con el esquema no es válido).</returns>
    public static RackPulseDeepLink? ExtractDeepLinkFromArgs(IEnumerable<string?>? args)
    {
        if (args is null)
        {
            return null;
        }

        try
        {
            foreach (var raw in args)
            {
                var candidate = raw?.Trim().Trim('"').Trim();
                if (string.IsNullOrEmpty(candidate)
                    || !candidate.StartsWith(RackPulseDeepLink.Scheme + "://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Solo el primer argumento con el esquema cuenta: un enlace malformado no se sustituye por otro.
                return RackPulseUriParser.TryParse(candidate, out var link) ? link : null;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProtocolRegistration.ExtractDeepLinkFromArgs: {ex.Message}");
        }

        return null;
    }

    /// <summary>Sobrecarga para el <c>string[]</c> de <c>Environment.GetCommandLineArgs()</c> o de <c>OnLaunched</c>.</summary>
    /// <param name="args">Argumentos.</param>
    /// <returns>El enlace válido, o nulo.</returns>
    public static RackPulseDeepLink? ExtractDeepLinkFromArgs(string[]? args) => ExtractDeepLinkFromArgs((IEnumerable<string?>?)args);

    /// <summary>
    /// Variante para la cadena única de <c>LaunchActivatedEventArgs.Arguments</c> (WinUI la entrega sin trocear).
    /// Tolera comillas y argumentos separados por espacios.
    /// </summary>
    /// <param name="arguments">Línea de argumentos.</param>
    /// <returns>El enlace válido, o nulo.</returns>
    public static RackPulseDeepLink? ExtractDeepLinkFromCommandLine(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return null;
        }

        var tokens = arguments.Split(new[] { ' ', '\t', '"' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ExtractDeepLinkFromArgs(tokens);
    }

    /// <summary>
    /// P3 · ORC-225: token del primer argumento <c>rackpulse://invite?token=…</c> (no es un enlace con GUID, así que
    /// <see cref="ExtractDeepLinkFromArgs(IEnumerable{string?}?)"/> no lo reconoce). Nunca lanza.
    /// </summary>
    /// <param name="args">Argumentos.</param>
    /// <returns>El token, o nulo.</returns>
    public static string? ExtractInvitationTokenFromArgs(IEnumerable<string?>? args)
    {
        if (args is null)
        {
            return null;
        }

        try
        {
            foreach (var raw in args)
            {
                var candidate = raw?.Trim().Trim('"').Trim();
                if (RackPulse.Contracts.Users.InvitationLinks.TryParseToken(candidate, out var token))
                {
                    return token;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProtocolRegistration.ExtractInvitationTokenFromArgs: {ex.Message}");
        }

        return null;
    }

    /// <summary>Variante de <see cref="ExtractInvitationTokenFromArgs"/> para <c>LaunchActivatedEventArgs.Arguments</c>.</summary>
    /// <param name="arguments">Línea de argumentos.</param>
    /// <returns>El token, o nulo.</returns>
    public static string? ExtractInvitationTokenFromCommandLine(string? arguments)
        => string.IsNullOrWhiteSpace(arguments)
            ? null
            : ExtractInvitationTokenFromArgs(arguments.Split(new[] { ' ', '\t', '"' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Valor de <c>shell\open\command</c>: <c>"&lt;exe&gt;" "%1"</c>.</summary>
    /// <param name="exePath">Ruta del ejecutable.</param>
    /// <returns>Comando.</returns>
    public static string BuildOpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";

    /// <summary>Valor de <c>DefaultIcon</c>: <c>&lt;exe&gt;,0</c>.</summary>
    /// <param name="exePath">Ruta del ejecutable.</param>
    /// <returns>Icono.</returns>
    public static string BuildDefaultIcon(string exePath) => $"{exePath},0";

    private static string? ResolveExecutablePath(string? explicitPath)
    {
        var path = explicitPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = Environment.ProcessPath;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            // Último recurso: <BaseDirectory>\RackPulse.App.exe.
            var candidate = Path.Combine(AppContext.BaseDirectory, "RackPulse.App.exe");
            path = File.Exists(candidate) ? candidate : null;
        }

        if (path is null)
        {
            return null;
        }

        path = Path.GetFullPath(path);

        // Con «dotnet RackPulse.App.dll» el proceso es dotnet.exe: no se registraría la app sino el host.
        if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var candidate = Path.Combine(AppContext.BaseDirectory, "RackPulse.App.exe");
            return File.Exists(candidate) ? candidate : null;
        }

        return path;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool SetIfDifferent(RegistryKey key, string name, string value)
    {
        if (key.GetValue(name) is string current && string.Equals(current, value, StringComparison.Ordinal)
            && key.GetValueKind(name) == RegistryValueKind.String)
        {
            return false;
        }

        key.SetValue(name, value, RegistryValueKind.String);
        return true;
    }
}
