using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace NsgVaultSync.Web.Data;

/// <summary>
/// Brings an existing database up to the model without migrations: <c>EnsureCreated</c> only builds a new database, so what a later version adds
/// is added here from the model's own create script: new tables (with their indexes) and new columns of existing tables (with their indexes).
/// Nothing existing is changed or dropped. A NOT NULL column gets the default of its type (0, ''), since the rows that are there need a value.
/// </summary>
public static partial class SchemaUpgrader
{
    public static async Task<IReadOnlyList<string>> UpgradeAsync(AppDbContext db, CancellationToken ct = default)
    {
        var tables = await ColumnsAsync(db, ct);
        var changed = new List<string>();
        var statements = db.Database.GenerateCreateScript()
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var newTables = new List<string>();
        var touched = new List<string>();
        foreach (var sql in statements.Where(s => s.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)))
        {
            var table = NameAfter(sql, "CREATE TABLE");
            if (!tables.TryGetValue(table, out var existing))
            {
                await db.Database.ExecuteSqlRawAsync(sql, ct);
                newTables.Add(table);
                changed.Add(table);
                continue;
            }

            // The columns of the model that the table does not have yet.
            foreach (Match column in ColumnRegex().Matches(sql))
            {
                var name = column.Groups[1].Value;
                if (existing.Contains(name)) continue;
                var type = column.Groups[2].Value;
                var notNull = column.Groups[3].Success;
                var definition = notNull ? $"{type} NOT NULL DEFAULT {(type == "TEXT" ? "''" : "0")}" : type;
                // The names come from the model's own script, not from outside.
                var alter = $"ALTER TABLE \"{table}\" ADD COLUMN \"{name}\" {definition}";
                await db.Database.ExecuteSqlRawAsync(alter, ct);
                changed.Add($"{table}.{name}");
                if (!touched.Contains(table)) touched.Add(table);
            }
        }

        // The indexes of new tables, and those of changed tables that are missing.
        foreach (var sql in statements.Where(s => s.Contains(" INDEX ", StringComparison.OrdinalIgnoreCase)))
        {
            var table = NameAfter(sql, " ON ");
            if (newTables.Contains(table, StringComparer.OrdinalIgnoreCase)) { await db.Database.ExecuteSqlRawAsync(sql, ct); continue; }
            if (!touched.Contains(table, StringComparer.OrdinalIgnoreCase)) continue;
            var guarded = Regex.Replace(sql, @"^CREATE (UNIQUE )?INDEX ", m => m.Value + "IF NOT EXISTS ", RegexOptions.IgnoreCase);
            await db.Database.ExecuteSqlRawAsync(guarded, ct);
        }

        return changed;
    }

    /// <summary>The tables of the database with their columns.</summary>
    private static async Task<Dictionary<string, HashSet<string>>> ColumnsAsync(AppDbContext db, CancellationToken ct)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
        var names = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
        }

        foreach (var name in names)
        {
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info(\"{name.Replace("\"", "\"\"")}\")";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) columns.Add(reader.GetString(1));
            result[name] = columns;
        }

        return result;
    }

    /// <summary>The quoted name after a keyword: <c>CREATE TABLE "Comparisons" (</c> → Comparisons.</summary>
    private static string NameAfter(string sql, string keyword)
    {
        var at = sql.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) + keyword.Length;
        var start = sql.IndexOf('"', at) + 1;
        return sql[start..sql.IndexOf('"', start)];
    }

    // A column line of EF's create script: "Name" TYPE [NOT NULL] … (the constraint lines start with CONSTRAINT).
    [GeneratedRegex(@"^\s*""([^""]+)""\s+(INTEGER|TEXT|REAL|BLOB|NUMERIC)(\s+NOT NULL)?", RegexOptions.Multiline)]
    private static partial Regex ColumnRegex();
}
