using System.Globalization;
using System.Text;
using RackPulse.Data.Persistence;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// Registro local de errores no controlados (<c>%LocalAppData%\RackPulse\logs\errors.log</c>). Antes un error que
/// escapaba de un manejador de eventos cerraba la aplicación sin dejar rastro; ahora queda escrito con su traza y
/// la aplicación sigue abierta. Nunca lanza: registrar un error no puede provocar otro.
/// </summary>
internal static class ErrorLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    /// <summary>Ruta del archivo de registro.</summary>
    public static string FilePath => Path.Combine(RackPulseDbPaths.DefaultDataDirectory, "logs", "errors.log");

    /// <summary>Anota un error con su origen y su traza completa.</summary>
    /// <param name="source">De dónde viene («UI», «Task», «AppDomain»…).</param>
    /// <param name="exception">Excepción, o nulo si solo hay mensaje.</param>
    /// <param name="message">Mensaje adicional.</param>
    public static void Write(string source, Exception? exception, string? message = null)
    {
        try
        {
            var entry = new StringBuilder()
                .Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append("] ")
                .Append(source);
            if (exception is not null)
            {
                entry.Append(" · 0x").Append(exception.HResult.ToString("X8", CultureInfo.InvariantCulture));
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                entry.Append(" · ").Append(message);
            }

            entry.AppendLine();
            if (exception is not null)
            {
                entry.AppendLine(exception.ToString());
            }

            entry.AppendLine();
            System.Diagnostics.Debug.WriteLine(entry.ToString());

            lock (Gate)
            {
                var path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                // El registro no crece sin límite: al pasar de 1 MB se conserva una sola copia anterior.
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                File.AppendAllText(path, entry.ToString());
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ErrorLog: no se pudo escribir el registro: {ex.Message}");
        }
    }
}
