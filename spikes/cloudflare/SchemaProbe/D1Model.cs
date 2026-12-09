using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace SchemaProbe;

/// <summary>EF Core SQLite model of three real Chaos row types, mapped the way CLOUDFLARE.md section 3.3 says.</summary>
public sealed class D1Context : DbContext
{
    public DbSet<SyncStream> SyncStreams => Set<SyncStream>();
    public DbSet<SyncChangeRow> SyncChanges => Set<SyncChangeRow>();
    public DbSet<SpaceMember> SpaceMembers => Set<SpaceMember>();

    private readonly string _path;
    public D1Context() : this("schema-probe.db") { }
    public D1Context(string path) => _path = path;
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseSqlite("Data Source=" + _path);

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // uuid -> lowercase "D" text; timestamptz -> unix milliseconds UTC.
        b.Properties<Guid>().HaveConversion<LowerGuid>().HaveColumnType("TEXT");
        b.Properties<Guid?>().HaveConversion<LowerNullableGuid>().HaveColumnType("TEXT");
        b.Properties<DateTimeOffset>().HaveConversion<UnixMillis>().HaveColumnType("INTEGER");
        b.Properties<DateTimeOffset?>().HaveConversion<UnixMillisNullable>().HaveColumnType("INTEGER");
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<SyncStream>(e =>
        {
            e.ToTable("SyncStreams", t =>
            {
                t.HasCheckConstraint("CK_SyncStreams_NextSeq", "\"NextSeq\" >= 1");
                t.HasCheckConstraint("CK_SyncStreams_Prune", "\"ChangesPrunedThroughSeq\" >= 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.NextSeq).HasDefaultValue(1L);
            e.Property(x => x.ChangesPrunedThroughSeq).HasDefaultValue(0L);
        });
        m.Entity<SyncChangeRow>(e =>
        {
            e.ToTable("SyncChanges", t =>
            {
                t.HasCheckConstraint("CK_SyncChanges_Seq", "\"Seq\" >= 1");
                t.HasCheckConstraint("CK_SyncChanges_Op", "\"Op\" IN ('upsert', 'purge', 'moved')");
            });
            e.HasKey(x => new { x.AccountId, x.Seq });
            e.Property(x => x.AccountId).HasColumnName("StreamId");
            e.Property(x => x.Seq).ValueGeneratedNever();
            e.Property(x => x.PreviousGroups).HasColumnType("TEXT");
            e.Property(x => x.Groups).HasColumnType("TEXT");
            e.HasIndex(x => new { x.AccountId, x.ChangeId }).IsUnique().HasDatabaseName("UX_SyncChanges_ChangeId");
            e.HasIndex(x => new { x.AccountId, x.CreatedAt }).HasDatabaseName("IX_SyncChanges_CreatedAt");
            e.HasOne<SyncStream>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<SpaceMember>(e => { e.HasKey(x => new { x.SpaceId, x.MemberId }); });
    }
}

public sealed class LowerGuid() : ValueConverter<Guid, string>(g => g.ToString("D"), s => Guid.Parse(s));
public sealed class LowerNullableGuid() : ValueConverter<Guid?, string?>(g => g == null ? null : g.Value.ToString("D"), s => s == null ? null : Guid.Parse(s));
public sealed class UnixMillis() : ValueConverter<DateTimeOffset, long>(d => d.ToUnixTimeMilliseconds(), l => DateTimeOffset.FromUnixTimeMilliseconds(l));
public sealed class UnixMillisNullable() : ValueConverter<DateTimeOffset?, long?>(d => d == null ? null : d.Value.ToUnixTimeMilliseconds(), l => l == null ? null : DateTimeOffset.FromUnixTimeMilliseconds(l.Value));

public sealed class D1ContextFactory : IDesignTimeDbContextFactory<D1Context>
{
    public D1Context CreateDbContext(string[] args) => new();
}
