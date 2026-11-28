using Microsoft.EntityFrameworkCore.Design;

namespace RackPulse.Data.Persistence;

/// <summary>
/// Fábrica de tiempo de diseño para <c>dotnet ef migrations</c>. Usa la ruta de la variable
/// <c>RACKPULSE_DB_PATH</c> si existe; si no, <see cref="RackPulseDbPaths.DefaultDatabasePath"/>.
/// </summary>
public sealed class RackPulseDbContextFactory : IDesignTimeDbContextFactory<RackPulseDbContext>
{
    /// <summary>Variable de entorno que sobrescribe la ruta del archivo SQLite.</summary>
    public const string DatabasePathVariable = "RACKPULSE_DB_PATH";

    /// <inheritdoc />
    public RackPulseDbContext CreateDbContext(string[] args)
    {
        var path = Environment.GetEnvironmentVariable(DatabasePathVariable);
        return new RackPulseDbContext(RackPulseDbPaths.CreateOptions(string.IsNullOrWhiteSpace(path) ? null : path));
    }
}
