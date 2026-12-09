using Chaos.Cloudflare.Schema;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Tests;

/// <summary>
/// Freshness and validity of what <c>Chaos.Cloudflare.Schema</c> generates (CLOUDFLARE.md CF4): the committed
/// <c>D1Queries.g.cs</c> equals a fresh generation, the committed migrations build the schema the model describes, and every
/// generated query runs against that schema. No PostgreSQL needed.
/// </summary>
public class D1GeneratedTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Chaos.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Chaos.slnx was not found above the test output.");
    }

    private static SqliteConnection Migrated()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var folder = Path.Combine(Root(), "src", "Chaos.Cloudflare", "migrations");
        foreach (var file in Directory.GetFiles(folder, "*.sql").Order(StringComparer.Ordinal))
        {
            foreach (var statement in File.ReadAllText(file).Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                using var command = connection.CreateCommand();
                command.CommandText = statement;
                command.ExecuteNonQuery();
            }
        }

        return connection;
    }

    private static Dictionary<string, string> Columns(SqliteConnection connection)
    {
        var tables = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
        }

        var result = new Dictionary<string, string>();
        foreach (var table in tables)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT name, type, \"notnull\", pk FROM pragma_table_info('{table}') ORDER BY name";
            using var reader = command.ExecuteReader();
            var columns = new List<string>();
            while (reader.Read())
            {
                columns.Add($"{reader.GetString(0)} {reader.GetString(1)} {reader.GetInt32(2)} {reader.GetInt32(3)}");
            }

            result[table] = string.Join("; ", columns);
        }

        return result;
    }

    [Test]
    public async Task The_committed_query_file_equals_a_fresh_generation()
    {
        var committed = File.ReadAllText(Path.Combine(Root(), "src", "Chaos.Cloudflare", "Data", "D1Queries.g.cs")).Replace("\r\n", "\n");

        await Assert.That(committed).IsEqualTo(QueryGenerator.Generate());
    }

    [Test]
    public async Task The_committed_migrations_build_the_schema_the_model_describes()
    {
        using var migrated = Migrated();
        using var modelled = new SqliteConnection("Data Source=:memory:");
        modelled.Open();
        using (var db = new D1SchemaContext())
        {
            var script = db.Database.GenerateCreateScript();
            foreach (var statement in script.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                using var command = modelled.CreateCommand();
                command.CommandText = statement;
                command.ExecuteNonQuery();
            }
        }

        await Assert.That(Columns(migrated)).IsEquivalentTo(Columns(modelled));
    }

    [Test]
    public async Task Every_generated_query_runs_against_the_migrated_schema()
    {
        using var connection = Migrated();
        var failures = new List<string>();
        foreach (var (name, sql, parameters) in QueryGenerator.Queries())
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                for (var i = 1; i <= parameters; i++)
                {
                    command.Parameters.AddWithValue("?" + i, i == parameters && sql.Contains("LIMIT ?" + i) ? 10L : "[]");
                }

                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                }
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 19 && error.Message.Contains("FOREIGN KEY", StringComparison.Ordinal))
            {
                // An insert with made-up keys: the statement parsed and ran as far as the constraint, which is all this test checks.
            }
            catch (SqliteException error)
            {
                failures.Add($"{name}: {error.Message}");
            }
        }

        await Assert.That(failures).IsEmpty();
    }
}
