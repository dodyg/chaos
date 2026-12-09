using Chaos.Cloudflare.Schema;
using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Chaos.Server.Tests;

/// <summary>
/// The D1 model (CLOUDFLARE.md CF4) is a SQLite translation of the PostgreSQL model, kept by hand. This keeps the two from
/// drifting: the Core row tables, columns, keys, indexes, foreign keys and check constraint names must match. No database.
/// </summary>
public class D1SchemaParityTests
{
    private static IModel Postgres()
    {
        var builder = new DbContextOptionsBuilder<ChaosDbContext>();
        ChaosDbContext.Configure(builder, "Host=localhost;Database=chaos_design_time");
        using var db = new ChaosDbContext(builder.Options);
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static IModel Sqlite()
    {
        using var db = new D1SchemaContext();
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static Dictionary<string, IEntityType> Tables(IModel model, IEnumerable<string>? only = null)
    {
        var tables = model.GetEntityTypes().Where(t => t.GetTableName() is not null).ToDictionary(t => t.GetTableName()!);
        return only is null ? tables : tables.Where(pair => only.Contains(pair.Key)).ToDictionary();
    }

    private static string Table(IEntityType type) => type.GetTableName()!;

    private static IEnumerable<string> Columns(IEntityType type) => type.GetProperties().Select(p => p.GetColumnName()).Order();

    [Test]
    public async Task Every_core_table_of_the_postgres_model_exists_in_the_d1_model_and_nothing_else()
    {
        var d1 = Tables(Sqlite());
        var shared = d1.Keys.Where(name => !D1SchemaContext.WorkerOnlyTables.Contains(name)).ToList();
        var postgres = Tables(Postgres(), shared);

        await Assert.That(shared.Order()).IsEquivalentTo(postgres.Keys.Order());
        await Assert.That(shared.Count).IsEqualTo(17);
        // Everything that is in PostgreSQL's Core model (not OpenIddict's tables) is mapped for D1, and the Worker-only tables are the listed ones.
        await Assert.That(d1.Keys.Where(D1SchemaContext.WorkerOnlyTables.Contains).Order()).IsEquivalentTo(D1SchemaContext.WorkerOnlyTables.Order());
    }

    [Test]
    public async Task Columns_keys_indexes_foreign_keys_and_checks_match()
    {
        var d1 = Tables(Sqlite());
        var postgres = Tables(Postgres(), d1.Keys.Where(name => !D1SchemaContext.WorkerOnlyTables.Contains(name)));
        var differences = new List<string>();
        foreach (var (name, left) in postgres.OrderBy(pair => pair.Key))
        {
            var right = d1[name];
            Compare(differences, name, "columns", Columns(left), Columns(right));
            Compare(differences, name, "key", left.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName()), right.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName()));
            Compare(differences, name, "indexes",
                left.GetIndexes().Select(i => $"{i.GetDatabaseName()}|{i.IsUnique}|{string.Join(',', i.Properties.Select(p => p.GetColumnName()))}"),
                right.GetIndexes().Select(i => $"{i.GetDatabaseName()}|{i.IsUnique}|{string.Join(',', i.Properties.Select(p => p.GetColumnName()))}"));
            Compare(differences, name, "foreign keys",
                left.GetForeignKeys().Select(f => $"{string.Join(',', f.Properties.Select(p => p.GetColumnName()))}->{Table(f.PrincipalEntityType)}|{f.DeleteBehavior}"),
                right.GetForeignKeys().Select(f => $"{string.Join(',', f.Properties.Select(p => p.GetColumnName()))}->{Table(f.PrincipalEntityType)}|{f.DeleteBehavior}"));
            Compare(differences, name, "checks", left.GetCheckConstraints().Select(c => c.Name!), right.GetCheckConstraints().Select(c => c.Name!));
        }

        await Assert.That(differences).IsEmpty();
    }

    private static void Compare(List<string> differences, string table, string what, IEnumerable<string> postgres, IEnumerable<string> d1)
    {
        var left = postgres.Order().ToList();
        var right = d1.Order().ToList();
        if (!left.SequenceEqual(right))
        {
            differences.Add($"{table} {what}: postgres [{string.Join("; ", left)}] vs d1 [{string.Join("; ", right)}]");
        }
    }
}
