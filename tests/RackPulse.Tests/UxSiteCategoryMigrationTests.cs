using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Tests;

/// <summary>
/// ORC-236 — Migración <c>UxSiteCategory</c>: columna <c>Sites.Category</c> TEXT NULL (máx. 32) sobre SQLite en memoria,
/// sin romper la integridad ni las claves ajenas de la base demo.
/// </summary>
public sealed class UxSiteCategoryMigrationTests
{
    private const string MigrationSuffix = "_UxSiteCategory";
    private const string P3Migration = "20261130072120_P3SchemaUpdate";

    /// <summary>
    /// Upgrade real P3SchemaUpdate → UxSiteCategory sobre un archivo SQLite con datos: solo queda pendiente UxSiteCategory,
    /// los locales existentes conservan sus datos con <c>Category</c> NULL y la base sigue íntegra (integrity_check = ok,
    /// foreign_key_check sin filas).
    /// </summary>
    [Fact]
    public async Task Migration_UxSiteCategory_UpgradesPopulatedP3Database_KeepsDataAndIntegrity()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"ux-site-category-{Guid.NewGuid():N}.db");
        const string site = "11111111-1111-1111-1111-111111111111";
        const string floor = "22222222-2222-2222-2222-222222222222";
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);

            // 1) Base «P3»: migraciones hasta P3SchemaUpdate y datos con el esquema de entonces.
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(P3Migration);
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                // UxSiteCategory es la primera pendiente; detrás van las migraciones posteriores (OutletPinAngle…).
                Assert.NotEmpty(pending);
                Assert.EndsWith(MigrationSuffix, pending[0], StringComparison.Ordinal);
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = $$"""
                    INSERT INTO Sites (Id, Name, Address, City, Status, Latitude, Longitude, Notes, SortOrder) VALUES ('{{site}}', 'Sede', 'Calle 1', 'Madrid', 'Operativo', 40.4, -3.7, 'nota', 0);
                    INSERT INTO Floors (Id, SiteId, Name, Level, PlanWidthPx, PlanHeightPx, PxPerMeter) VALUES ('{{floor}}', '{{site}}', 'P0', 0, 800, 600, 20);
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // 2) Upgrade: se aplica únicamente UxSiteCategory.
            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                var p3Index = applied.IndexOf(P3Migration);
                Assert.True(p3Index >= 0 && p3Index + 1 < applied.Count);
                Assert.EndsWith(MigrationSuffix, applied[p3Index + 1], StringComparison.Ordinal);

                var migrated = await db.Sites.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == Guid.Parse(site));
                Assert.Equal("Sede", migrated.Name);
                Assert.Equal("nota", migrated.Notes);
                Assert.Null(migrated.Category);
                Assert.Equal(1, await db.Floors.IgnoreQueryFilters().CountAsync());
            }

            // 3) Integridad del archivo migrado.
            await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                await connection.OpenAsync();
                var columns = await QueryRowsAsync(connection, "SELECT name, type, \"notnull\" FROM pragma_table_info('Sites')");
                var category = Assert.Single(columns, c => c[0] == "Category");
                Assert.Equal("0", category[2]);
                Assert.Equal(new[] { "ok" }, (await QueryRowsAsync(connection, "PRAGMA integrity_check")).Select(r => r[0]));
                Assert.Empty(await QueryRowsAsync(connection, "PRAGMA foreign_key_check"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task MigrateAsync_AppliesUxSiteCategory_AddsNullableCategoryColumn_AndKeepsIntegrity()
    {
        // SqliteTestFixture: base en memoria compartida + Database.MigrateAsync() + semilla demo.
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using (var db = fx.CreateDbContext())
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Contains(applied, m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
            Assert.Equal(db.Database.GetMigrations().Count(), applied.Count);
        }

        // Columna Sites.Category: existe, es TEXT y admite NULL (notnull = 0).
        var columns = await QueryRowsAsync(fx.Connection, "SELECT name, type, \"notnull\" FROM pragma_table_info('Sites')");
        var category = Assert.Single(columns, c => c[0] == "Category");
        Assert.Equal("TEXT", category[1], ignoreCase: true);
        Assert.Equal("0", category[2]);

        // Los locales sembrados quedan sin categoría y se pueden guardar con y sin ella.
        await using (var db = fx.CreateDbContext())
        {
            Assert.All(await db.Sites.AsNoTracking().ToListAsync(), s => Assert.Null(s.Category));
            var site = new SiteEntity
            {
                Id = Guid.NewGuid(),
                Name = "Migración ORC-236",
                Address = "Calle 1",
                City = "Madrid",
                Status = "Operativo",
                Category = SiteCategoryCatalog.BarCafe,
            };
            db.Sites.Add(site);
            db.Sites.Add(new SiteEntity { Id = Guid.NewGuid(), Name = "Migración ORC-236 sin categoría", Address = "Calle 2", City = "Madrid", Status = "Operativo" });
            await db.SaveChangesAsync();
        }

        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal("BarCafe", (await db.Sites.AsNoTracking().SingleAsync(s => s.Name == "Migración ORC-236")).Category);
            Assert.Null((await db.Sites.AsNoTracking().SingleAsync(s => s.Name == "Migración ORC-236 sin categoría")).Category);
            var maxLength = db.Model.FindEntityType(typeof(SiteEntity))!.FindProperty(nameof(SiteEntity.Category))!;
            Assert.Equal(SiteCategoryCatalog.MaxLength, maxLength.GetMaxLength());
            Assert.True(maxLength.IsNullable);
        }

        // Un valor con NULL explícito por SQL también es válido.
        await using (var cmd = fx.Connection.CreateCommand())
        {
            cmd.CommandText = "UPDATE Sites SET Category = NULL WHERE Name = 'Migración ORC-236'";
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }

        Assert.Equal(new[] { "ok" }, (await QueryRowsAsync(fx.Connection, "PRAGMA integrity_check")).Select(r => r[0]));
        Assert.Empty(await QueryRowsAsync(fx.Connection, "PRAGMA foreign_key_check"));
    }

    [Fact]
    public async Task CommandService_PersistsCategory_ThroughTheMigratedColumn()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var created = await sites.CreateSiteAsync(new SiteDraft("Oficina ORC-236", "Gran Vía 1", "Madrid", "Operativo", new GeoPoint(40.42, -3.70),
            Category: "Office"));
        Assert.True(created.Succeeded, created.ToString());

        var rows = await QueryRowsAsync(fx.Connection, "SELECT Category FROM Sites WHERE Name = 'Oficina ORC-236'");
        Assert.Equal("Office", Assert.Single(rows)[0]);

        // Valor desconocido demasiado largo: se recorta a 32 caracteres.
        var longValue = new string('x', 40);
        var updated = await sites.UpdateSiteAsync(created.Value!.Id, new SiteDraft("Oficina ORC-236", "Gran Vía 1", "Madrid", "Operativo", new GeoPoint(40.42, -3.70),
            Category: longValue));
        Assert.True(updated.Succeeded, updated.ToString());
        Assert.Equal(SiteCategoryCatalog.MaxLength, updated.Value!.Category!.Length);
    }

    private static async Task<List<string?[]>> QueryRowsAsync(SqliteConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string?[]>();
        while (await reader.ReadAsync())
        {
            var row = new string?[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                row[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
            rows.Add(row);
        }

        return rows;
    }
}
