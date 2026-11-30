using System.Text;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;

namespace RackPulse.Tests;

/// <summary>Atajos comunes de las suites P3 (ORC-222 a ORC-229).</summary>
internal static class P3TestHelpers
{
    /// <summary>BOM UTF-8.</summary>
    public static readonly byte[] Utf8Bom = { 0xEF, 0xBB, 0xBF };

    /// <summary>Mensajes de Actividad en orden de inserción.</summary>
    public static async Task<List<string>> ActivityMessagesAsync(this SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync();
    }

    /// <summary>Número de entradas de Actividad.</summary>
    public static async Task<int> ActivityCountAsync(this SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.ActivityEntries.CountAsync();
    }

    /// <summary>Crea una organización (como administrador por defecto) y falla el test si no se pudo.</summary>
    public static async Task<OrganizationDto> NewOrganizationAsync(this SqliteTestFixture fx, string name)
    {
        var created = await fx.Get<IOrganizationService>().CreateOrganizationAsync(new CreateOrganizationRequest(name));
        Assert.True(created.Succeeded, created.ToString());
        return created.Value!;
    }

    /// <summary>Inicializa el contexto activo y cambia a la organización indicada.</summary>
    public static async Task SwitchOrganizationAsync(this SqliteTestFixture fx, OrganizationId id)
    {
        var active = fx.Get<IActiveOrganizationContext>();
        await active.InitializeAsync();
        var switched = await active.SwitchAsync(id);
        Assert.True(switched.Succeeded, switched.ToString());
    }

    /// <summary>Afirma un fallo con el código indicado.</summary>
    public static void AssertFails(CommandResult result, string code)
    {
        Assert.True(result.Failed, $"Se esperaba un fallo {code} y el comando tuvo éxito.");
        Assert.Equal(code, result.ErrorCode);
    }

    /// <summary>Parser RFC 4180 mínimo (separador configurable, comillas dobles, CRLF) sobre bytes UTF-8 con o sin BOM.</summary>
    public static List<List<string?>> ParseCsv(byte[] bytes, char delimiter = ';')
    {
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        var text = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        var rows = new List<List<string?>>();
        var row = new List<string?>();
        var field = new StringBuilder();
        var quoted = false;
        var wasQuoted = false;
        var i = 0;
        void EndField()
        {
            row.Add(field.Length == 0 && !wasQuoted ? null : field.ToString());
            field.Clear();
            wasQuoted = false;
        }
        while (i < text.Length)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                        continue;
                    }
                    quoted = false;
                    i++;
                    continue;
                }
                field.Append(c);
                i++;
                continue;
            }
            if (c == '"' && field.Length == 0)
            {
                quoted = true;
                wasQuoted = true;
                i++;
            }
            else if (c == delimiter)
            {
                EndField();
                i++;
            }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                EndField();
                rows.Add(row);
                row = new List<string?>();
                i += 2;
            }
            else
            {
                field.Append(c);
                i++;
            }
        }
        if (field.Length > 0 || row.Count > 0)
        {
            EndField();
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Directorio temporal único (el llamador lo borra).</summary>
    public static string NewTempDirectory(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests", $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Borra un directorio temporal sin fallar.</summary>
    public static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
