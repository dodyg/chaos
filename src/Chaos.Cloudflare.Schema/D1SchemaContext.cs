using Chaos.Cloudflare.Data;
using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Chaos.Cloudflare.Schema;

/// <summary>
/// The EF Core SQLite model of the Core row types for D1 (CLOUDFLARE.md 3.2, 3.3). It mirrors <c>ChaosDbContext</c>: same
/// tables, columns, keys, indexes, foreign keys and check rules, with the PostgreSQL specifics translated (jsonb to TEXT,
/// regular expression checks to GLOB, identity to AUTOINCREMENT). It is never run in the Worker; it only generates SQL.
/// </summary>
public sealed class D1SchemaContext : DbContext
{
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountLogin> AccountLogins => Set<AccountLogin>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<EmailCode> EmailCodes => Set<EmailCode>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<SyncStream> SyncStreams => Set<SyncStream>();
    public DbSet<SyncEntityRow> SyncEntities => Set<SyncEntityRow>();
    public DbSet<SyncChangeRow> SyncChanges => Set<SyncChangeRow>();
    public DbSet<SpaceMember> SpaceMembers => Set<SpaceMember>();
    public DbSet<SpaceInvite> SpaceInvites => Set<SpaceInvite>();
    public DbSet<AgentRow> Agents => Set<AgentRow>();
    public DbSet<BlobRow> Blobs => Set<BlobRow>();
    public DbSet<BlobObjectRow> BlobObjects => Set<BlobObjectRow>();
    public DbSet<BlobDeletionRow> BlobDeletions => Set<BlobDeletionRow>();
    public DbSet<AttachmentBlobBinding> AttachmentBlobBindings => Set<AttachmentBlobBinding>();
    public DbSet<BlobUploadRow> BlobUploads => Set<BlobUploadRow>();
    public DbSet<BlobPartRow> BlobParts => Set<BlobPartRow>();

    // Worker-only tables (CLOUDFLARE.md 3.4, 3.6): not in the PostgreSQL model.
    public DbSet<WebSessionRow> WebSessions => Set<WebSessionRow>();
    public DbSet<OAuthClientRow> OAuthClients => Set<OAuthClientRow>();
    public DbSet<OAuthAuthorizationRow> OAuthAuthorizations => Set<OAuthAuthorizationRow>();
    public DbSet<OAuthTokenRow> OAuthTokens => Set<OAuthTokenRow>();
    public DbSet<PendingLinkRow> PendingLinks => Set<PendingLinkRow>();
    public DbSet<StreamLeaseRow> StreamLeases => Set<StreamLeaseRow>();
    public DbSet<DeletedTokenRow> DeletedTokens => Set<DeletedTokenRow>();
    public DbSet<RateCounterRow> RateCounters => Set<RateCounterRow>();
    public DbSet<DevOutboxRow> DevOutbox => Set<DevOutboxRow>();

    /// <summary>The tables that exist only on the Worker.</summary>
    public static readonly string[] WorkerOnlyTables = ["DeletedTokens", "RateCounters", "DevOutbox", "OAuthAuthorizations", "OAuthClients", "OAuthTokens", "PendingLinks", "StreamLeases", "WebSessions"];

    private readonly string _path;

    public D1SchemaContext() : this("d1-schema-design.db")
    {
    }

    public D1SchemaContext(string path) => _path = path;

    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite("Data Source=" + _path);

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // uuid to lowercase "D" text; timestamptz to unix milliseconds UTC (3.3).
        builder.Properties<Guid>().HaveConversion<LowerGuid>().HaveColumnType("TEXT");
        builder.Properties<Guid?>().HaveConversion<LowerNullableGuid>().HaveColumnType("TEXT");
        builder.Properties<DateTimeOffset>().HaveConversion<UnixMillis>().HaveColumnType("INTEGER");
        builder.Properties<DateTimeOffset?>().HaveConversion<UnixMillisNullable>().HaveColumnType("INTEGER");
    }

    private static string InList(IEnumerable<string> values) => string.Join(", ", values.Select(v => $"'{v}'"));

    /// <summary>The SQLite form of <c>"col" ~ '^[0-9a-f]{64}$'</c>.</summary>
    private static string Sha256Check(string column) => $"length(\"{column}\") = 64 AND \"{column}\" NOT GLOB '*[^0-9a-f]*'";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(Account);
        modelBuilder.Entity<AccountLogin>(AccountLogin);
        modelBuilder.Entity<Device>(Device);
        modelBuilder.Entity<EmailCode>(EmailCode);
        modelBuilder.Entity<AuditEvent>(AuditEvent);
        modelBuilder.Entity<SyncStream>(SyncStream);
        modelBuilder.Entity<SyncEntityRow>(SyncEntity);
        modelBuilder.Entity<SyncChangeRow>(SyncChange);
        modelBuilder.Entity<SpaceMember>(SpaceMember);
        modelBuilder.Entity<SpaceInvite>(SpaceInvite);
        modelBuilder.Entity<AgentRow>(Agent);
        modelBuilder.Entity<BlobRow>(Blob);
        modelBuilder.Entity<BlobObjectRow>(BlobObject);
        modelBuilder.Entity<BlobDeletionRow>(BlobDeletion);
        modelBuilder.Entity<AttachmentBlobBinding>(AttachmentBlobBinding);
        modelBuilder.Entity<BlobUploadRow>(BlobUpload);
        modelBuilder.Entity<BlobPartRow>(BlobPart);
        modelBuilder.Entity<WebSessionRow>(WebSession);
        modelBuilder.Entity<OAuthClientRow>(OAuthClient);
        modelBuilder.Entity<OAuthAuthorizationRow>(OAuthAuthorization);
        modelBuilder.Entity<OAuthTokenRow>(OAuthToken);
        modelBuilder.Entity<PendingLinkRow>(PendingLink);
        modelBuilder.Entity<StreamLeaseRow>(StreamLease);
        modelBuilder.Entity<DeletedTokenRow>(DeletedToken);
        modelBuilder.Entity<RateCounterRow>(RateCounter);
        modelBuilder.Entity<DevOutboxRow>(DevOutboxMap);
    }

    private static void WebSession(EntityTypeBuilder<WebSessionRow> e)
    {
        e.ToTable("WebSessions", t => t.HasCheckConstraint("CK_WebSessions_Hashes", "length(\"TokenHash\") = 64 AND length(\"AntiforgeryHash\") = 64"));
        e.HasKey(x => x.TokenHash);
        e.HasIndex(x => x.AccountId).HasDatabaseName("IX_WebSessions_AccountId");
        e.HasIndex(x => x.ExpiresAt).HasDatabaseName("IX_WebSessions_ExpiresAt");
        e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Device>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void OAuthClient(EntityTypeBuilder<OAuthClientRow> e)
    {
        e.ToTable("OAuthClients");
        e.HasKey(x => x.ClientId);
    }

    private static void OAuthAuthorization(EntityTypeBuilder<OAuthAuthorizationRow> e)
    {
        e.ToTable("OAuthAuthorizations");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.HasIndex(x => x.CodeHash).IsUnique().HasFilter("\"CodeHash\" IS NOT NULL").HasDatabaseName("UX_OAuthAuthorizations_CodeHash");
        e.HasIndex(x => x.AccountId).HasDatabaseName("IX_OAuthAuthorizations_AccountId");
        e.HasOne<OAuthClientRow>().WithMany().HasForeignKey(x => x.ClientId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void OAuthToken(EntityTypeBuilder<OAuthTokenRow> e)
    {
        e.ToTable("OAuthTokens", t =>
        {
            t.HasCheckConstraint("CK_OAuthTokens_Kind", "\"Kind\" IN ('access', 'refresh')");
            t.HasCheckConstraint("CK_OAuthTokens_Hash", "length(\"TokenHash\") = 64");
        });
        e.HasKey(x => x.TokenHash);
        e.HasIndex(x => x.AuthorizationId).HasDatabaseName("IX_OAuthTokens_AuthorizationId");
        e.HasIndex(x => x.ExpiresAt).HasDatabaseName("IX_OAuthTokens_ExpiresAt");
        e.HasOne<OAuthAuthorizationRow>().WithMany().HasForeignKey(x => x.AuthorizationId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void PendingLink(EntityTypeBuilder<PendingLinkRow> e)
    {
        e.ToTable("PendingLinks");
        e.HasKey(x => x.Id);
        e.HasIndex(x => x.ExpiresAt).HasDatabaseName("IX_PendingLinks_ExpiresAt");
    }

    private static void RateCounter(EntityTypeBuilder<RateCounterRow> e)
    {
        e.ToTable("RateCounters");
        e.HasKey(x => x.Key);
        e.HasIndex(x => x.WindowStart).HasDatabaseName("IX_RateCounters_WindowStart");
    }

    private static void DeletedToken(EntityTypeBuilder<DeletedTokenRow> e)
    {
        e.ToTable("DeletedTokens", t => t.HasCheckConstraint("CK_DeletedTokens_Hash", "length(\"TokenHash\") = 64"));
        e.HasKey(x => x.TokenHash);
        e.HasIndex(x => x.ExpiresAt).HasDatabaseName("IX_DeletedTokens_ExpiresAt");
    }

    private static void StreamLease(EntityTypeBuilder<StreamLeaseRow> e)
    {
        e.ToTable("StreamLeases");
        e.HasKey(x => x.StreamId);
        e.HasOne<SyncStream>().WithMany().HasForeignKey(x => x.StreamId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void DevOutboxMap(EntityTypeBuilder<DevOutboxRow> e)
    {
        e.ToTable("DevOutbox");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedOnAdd();
    }

    private static void Account(EntityTypeBuilder<Account> e)
    {
        e.ToTable("Accounts", t =>
        {
            t.HasCheckConstraint("CK_Accounts_PrimaryEmail_Lower", "\"PrimaryEmail\" = lower(\"PrimaryEmail\")");
            t.HasCheckConstraint("CK_Accounts_StorageBytes", "\"StorageBytes\" >= 0");
        });
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).ValueGeneratedNever();
        e.Property(a => a.PrimaryEmail).IsRequired();
        e.Property(a => a.StorageBytes).HasDefaultValue(0L);
        e.Property(a => a.MembershipVersion).HasDefaultValue(0L);
        e.HasIndex(a => a.PrimaryEmail).IsUnique().HasDatabaseName("UX_Accounts_PrimaryEmail");
        e.HasIndex(a => a.ProfileId).IsUnique().HasFilter("\"ProfileId\" IS NOT NULL").HasDatabaseName("UX_Accounts_ProfileId");
        e.HasMany(a => a.Logins).WithOne().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasMany(a => a.Devices).WithOne().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void AccountLogin(EntityTypeBuilder<AccountLogin> e)
    {
        e.ToTable("AccountLogins", t => t.HasCheckConstraint("CK_AccountLogins_Provider", $"\"Provider\" IN ({InList(LoginProviders.All)})"));
        e.HasKey(l => new { l.Provider, l.Subject });
        e.HasIndex(l => l.AccountId).HasDatabaseName("IX_AccountLogins_AccountId");
    }

    private static void Device(EntityTypeBuilder<Device> e)
    {
        e.ToTable("Devices");
        e.HasKey(d => d.Id);
        e.Property(d => d.Id).ValueGeneratedNever();
        e.HasIndex(d => d.AccountId).HasDatabaseName("IX_Devices_AccountId");
    }

    private static void EmailCode(EntityTypeBuilder<EmailCode> e)
    {
        e.ToTable("EmailCodes", t =>
        {
            t.HasCheckConstraint("CK_EmailCodes_Email_Lower", "\"Email\" = lower(\"Email\")");
            t.HasCheckConstraint("CK_EmailCodes_Attempts", $"\"Attempts\" BETWEEN 0 AND {Chaos.Server.Data.EmailCode.MaxAttempts}");
        });
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).ValueGeneratedNever();
        e.Property(c => c.Attempts).HasDefaultValue(0);
        e.HasIndex(c => new { c.Email, c.CreatedAt }).IsDescending(false, true).HasDatabaseName("IX_EmailCodes_Email");
    }

    private static void SyncStream(EntityTypeBuilder<SyncStream> e)
    {
        e.ToTable("SyncStreams", t =>
        {
            t.HasCheckConstraint("CK_SyncStreams_Identity", "(\"Kind\" = 1 AND \"AccountId\" IS NOT NULL AND \"AccountId\" = \"Id\" AND \"SpaceId\" IS NULL) OR (\"Kind\" = 2 AND \"SpaceId\" IS NOT NULL AND \"SpaceId\" = \"Id\" AND \"AccountId\" IS NULL)");
            t.HasCheckConstraint("CK_SyncStreams_NextSeq", "\"NextSeq\" >= 1");
            t.HasCheckConstraint("CK_SyncStreams_Prune", "\"ChangesPrunedThroughSeq\" >= 0");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.NextSeq).HasDefaultValue(1L);
        e.Property(x => x.ChangesPrunedThroughSeq).HasDefaultValue(0L);
        e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void SyncEntity(EntityTypeBuilder<SyncEntityRow> e)
    {
        e.ToTable("SyncEntities", t => t.HasCheckConstraint("CK_SyncEntities_LastSeq", "\"LastSeq\" >= 0"));
        e.HasKey(x => new { x.AccountId, x.Kind, x.EntityKey });
        e.Property(x => x.AccountId).HasColumnName("StreamId");
        e.Property(x => x.Groups).HasColumnType("TEXT");
        e.HasIndex(x => new { x.Kind, x.EntityKey });
        e.HasOne<SyncStream>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void SyncChange(EntityTypeBuilder<SyncChangeRow> e)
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
    }

    private static void Blob(EntityTypeBuilder<BlobRow> e)
    {
        e.ToTable("Blobs", t =>
        {
            t.HasCheckConstraint("CK_Blobs_Sha256", Sha256Check("Sha256"));
            t.HasCheckConstraint("CK_Blobs_ByteSize", "\"ByteSize\" >= 0");
            t.HasCheckConstraint("CK_Blobs_State", $"\"State\" IN ({InList(BlobStates.All)})");
        });
        e.HasKey(x => new { x.StreamId, x.Sha256 });
        e.HasIndex(x => x.UnreferencedSince).HasDatabaseName("IX_Blobs_UnreferencedSince");
        e.HasOne<SyncStream>().WithMany().HasForeignKey(x => x.StreamId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<BlobObjectRow>().WithMany().HasForeignKey(x => x.ObjectId).OnDelete(DeleteBehavior.Restrict);
    }

    private static void BlobObject(EntityTypeBuilder<BlobObjectRow> e)
    {
        e.ToTable("BlobObjects", t =>
        {
            t.HasCheckConstraint("CK_BlobObjects_ByteSize", "\"ByteSize\" >= 0");
            t.HasCheckConstraint("CK_BlobObjects_State", $"\"State\" IN ({InList(BlobStates.All)})");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.HasIndex(x => x.AccountId).HasDatabaseName("IX_BlobObjects_AccountId");
    }

    private static void BlobDeletion(EntityTypeBuilder<BlobDeletionRow> e)
    {
        e.ToTable("BlobDeletions");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
    }

    private static void SpaceMember(EntityTypeBuilder<SpaceMember> e)
    {
        e.ToTable("SpaceMembers", t =>
        {
            t.HasCheckConstraint("CK_SpaceMembers_MemberKind", "\"MemberKind\" IN (1, 2)");
            t.HasCheckConstraint("CK_SpaceMembers_Role", "\"Role\" IN (1, 2, 3, 4)");
            t.HasCheckConstraint("CK_SpaceMembers_KindRole", "(\"MemberKind\" = 1 AND \"Role\" IN (1, 2, 3)) OR (\"MemberKind\" = 2 AND \"Role\" = 4)");
        });
        e.HasKey(m => new { m.SpaceId, m.MemberId });
        e.Property(m => m.AllowedContainers).HasColumnType("TEXT");
        e.HasIndex(m => m.AccountId).HasFilter("\"RemovedAt\" IS NULL").HasDatabaseName("IX_SpaceMembers_AccountId_Live");
        e.HasOne<SyncStream>().WithMany().HasForeignKey(m => m.SpaceId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Account>().WithMany().HasForeignKey(m => m.AccountId).OnDelete(DeleteBehavior.SetNull);
    }

    private static void SpaceInvite(EntityTypeBuilder<SpaceInvite> e)
    {
        e.ToTable("SpaceInvites", t =>
        {
            t.HasCheckConstraint("CK_SpaceInvites_Email_Lower", "\"Email\" IS NULL OR \"Email\" = lower(\"Email\")");
            t.HasCheckConstraint("CK_SpaceInvites_Role", "\"Role\" IN (2, 3)");
            t.HasCheckConstraint("CK_SpaceInvites_Uses", "\"Uses\" >= 0");
            t.HasCheckConstraint("CK_SpaceInvites_MaxUses", "\"MaxUses\" IS NULL OR \"MaxUses\" > 0");
        });
        e.HasKey(i => i.Id);
        e.Property(i => i.Id).ValueGeneratedNever();
        e.Property(i => i.Uses).HasDefaultValue(0);
        e.HasIndex(i => i.TokenHash).IsUnique().HasDatabaseName("UX_SpaceInvites_TokenHash");
        e.HasIndex(i => i.SpaceId).HasDatabaseName("IX_SpaceInvites_SpaceId");
        e.HasOne<SyncStream>().WithMany().HasForeignKey(i => i.SpaceId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void Agent(EntityTypeBuilder<AgentRow> e)
    {
        e.ToTable("Agents", t =>
        {
            t.HasCheckConstraint("CK_Agents_Name", $"length(\"Name\") BETWEEN 1 AND {Chaos.Sync.AgentLimits.MaxNameLength}");
            t.HasCheckConstraint("CK_Agents_Counters", $"\"AddsInWindow\" BETWEEN 0 AND {Chaos.Sync.AgentLimits.TasksAddedPerHour} AND \"ClaimsInWindow\" BETWEEN 0 AND {Chaos.Sync.AgentLimits.ClaimsPerHour}");
        });
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).ValueGeneratedNever();
        e.HasIndex(a => new { a.OwnerAccountId, a.RemovedAt }).HasDatabaseName("IX_Agents_Owner");
        e.HasOne<Account>().WithMany().HasForeignKey(a => a.OwnerAccountId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void AttachmentBlobBinding(EntityTypeBuilder<AttachmentBlobBinding> e)
    {
        e.ToTable("AttachmentBlobBindings", t => t.HasCheckConstraint("CK_AttachmentBlobBindings_Sha256", Sha256Check("Sha256")));
        e.HasKey(x => new { x.StreamId, x.AttachmentId });
        e.Property(x => x.AttachmentId).HasMaxLength(Chaos.Sync.SyncProtocol.MaxKeyLength);
        e.HasIndex(x => new { x.CustodianAccountId, x.Sha256 }).HasDatabaseName("IX_AttachmentBlobBindings_Custodian");
        e.HasOne<SyncStream>().WithMany().HasForeignKey(x => x.StreamId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Account>().WithMany().HasForeignKey(x => x.CustodianAccountId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void BlobUpload(EntityTypeBuilder<BlobUploadRow> e)
    {
        e.ToTable("BlobUploads", t =>
        {
            t.HasCheckConstraint("CK_BlobUploads_Sha256", Sha256Check("Sha256"));
            t.HasCheckConstraint("CK_BlobUploads_ByteSize", "\"ByteSize\" >= 0 AND \"PartCount\" >= 0");
        });
        e.HasKey(x => new { x.StreamId, x.Sha256 });
        e.HasIndex(x => x.UpdatedAt).HasDatabaseName("IX_BlobUploads_UpdatedAt");
        e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<SyncStream>().WithMany().HasForeignKey(x => x.StreamId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void BlobPart(EntityTypeBuilder<BlobPartRow> e)
    {
        e.ToTable("BlobParts", t => t.HasCheckConstraint("CK_BlobParts_PartIndex", "\"PartIndex\" >= 0 AND \"ByteSize\" > 0"));
        e.HasKey(x => new { x.StreamId, x.Sha256, x.PartIndex });
        e.HasOne<BlobUploadRow>().WithMany().HasForeignKey(x => new { x.StreamId, x.Sha256 }).OnDelete(DeleteBehavior.Cascade);
    }

    private static void AuditEvent(EntityTypeBuilder<AuditEvent> e)
    {
        e.ToTable("AuditEvents", t => t.HasCheckConstraint("CK_AuditEvents_Kind", $"\"Kind\" IN ({InList(AuditKinds.All)})"));
        e.HasKey(a => a.Id);
        e.Property(a => a.Id).ValueGeneratedOnAdd();
        e.HasIndex(a => new { a.AccountId, a.At }).HasDatabaseName("IX_AuditEvents_AccountId");
    }
}

public sealed class LowerGuid() : ValueConverter<Guid, string>(g => g.ToString("D"), s => Guid.Parse(s));

public sealed class LowerNullableGuid() : ValueConverter<Guid?, string?>(g => g == null ? null : g.Value.ToString("D"), s => s == null ? null : Guid.Parse(s));

public sealed class UnixMillis() : ValueConverter<DateTimeOffset, long>(d => d.ToUnixTimeMilliseconds(), l => DateTimeOffset.FromUnixTimeMilliseconds(l));

public sealed class UnixMillisNullable() : ValueConverter<DateTimeOffset?, long?>(d => d == null ? null : d.Value.ToUnixTimeMilliseconds(), l => l == null ? null : DateTimeOffset.FromUnixTimeMilliseconds(l.Value));
