using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace RackPulse.Data.Persistence;

/// <summary>Rutas y opciones SQLite por defecto de RackPulse.</summary>
public static class RackPulseDbPaths
{
    /// <summary>Nombre de la carpeta de datos de la app.</summary>
    public const string AppFolderName = "RackPulse";

    /// <summary>Nombre del archivo de base de datos.</summary>
    public const string DatabaseFileName = "rackpulse.db";

    /// <summary>Carpeta de datos: <c>%LocalApplicationData%\RackPulse</c>.</summary>
    public static string DefaultDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppFolderName);

    /// <summary>Ruta por defecto: <c>%LocalApplicationData%\RackPulse\rackpulse.db</c>.</summary>
    public static string DefaultDatabasePath => Path.Combine(DefaultDataDirectory, DatabaseFileName);

    /// <summary>Garantiza que existe la carpeta que contendrá el archivo y devuelve la ruta completa.</summary>
    /// <param name="databasePath">Ruta del archivo, o nulo para la ruta por defecto.</param>
    /// <returns>Ruta absoluta del archivo de base de datos.</returns>
    public static string EnsureDatabaseDirectory(string? databasePath = null)
    {
        var path = Path.GetFullPath(databasePath ?? DefaultDatabasePath);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        return path;
    }

    /// <summary>Cadena de conexión SQLite para un archivo (crea la carpeta si falta).</summary>
    /// <param name="databasePath">Ruta del archivo, o nulo para la ruta por defecto.</param>
    /// <returns>Cadena de conexión.</returns>
    public static string BuildConnectionString(string? databasePath = null)
        => new SqliteConnectionStringBuilder
        {
            DataSource = EnsureDatabaseDirectory(databasePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
        }.ToString();

    /// <summary>Configura un <see cref="DbContextOptionsBuilder"/> para SQLite en archivo.</summary>
    /// <param name="builder">Constructor de opciones.</param>
    /// <param name="databasePath">Ruta del archivo, o nulo para la ruta por defecto.</param>
    /// <returns>El mismo constructor.</returns>
    public static DbContextOptionsBuilder UseRackPulseSqlite(this DbContextOptionsBuilder builder, string? databasePath = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseSqlite(BuildConnectionString(databasePath), SqliteOptions);
    }

    /// <summary>Configura un <see cref="DbContextOptionsBuilder"/> sobre una conexión SQLite ya creada (p. ej. <c>:memory:</c> abierta).</summary>
    /// <param name="builder">Constructor de opciones.</param>
    /// <param name="connection">Conexión SQLite; el llamador gestiona su ciclo de vida.</param>
    /// <returns>El mismo constructor.</returns>
    public static DbContextOptionsBuilder UseRackPulseSqlite(this DbContextOptionsBuilder builder, SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(connection);
        return builder.UseSqlite(connection, SqliteOptions);
    }

    /// <summary>Opciones de contexto para un archivo SQLite.</summary>
    /// <param name="databasePath">Ruta del archivo, o nulo para la ruta por defecto.</param>
    /// <returns>Opciones listas para <see cref="RackPulseDbContext"/>.</returns>
    public static DbContextOptions<RackPulseDbContext> CreateOptions(string? databasePath = null)
        => ((DbContextOptionsBuilder<RackPulseDbContext>)new DbContextOptionsBuilder<RackPulseDbContext>().UseRackPulseSqlite(databasePath)).Options;

    /// <summary>Opciones de contexto sobre una conexión SQLite existente.</summary>
    /// <param name="connection">Conexión abierta (p. ej. <c>Data Source=:memory:</c>).</param>
    /// <returns>Opciones listas para <see cref="RackPulseDbContext"/>.</returns>
    public static DbContextOptions<RackPulseDbContext> CreateOptions(SqliteConnection connection)
        => ((DbContextOptionsBuilder<RackPulseDbContext>)new DbContextOptionsBuilder<RackPulseDbContext>().UseRackPulseSqlite(connection)).Options;

    private static void SqliteOptions(Microsoft.EntityFrameworkCore.Infrastructure.SqliteDbContextOptionsBuilder sqlite)
        => sqlite.MigrationsAssembly(typeof(RackPulseDbContext).Assembly.GetName().Name);
}
