using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Chaos.Cloudflare.Schema.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Accounts",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    PrimaryEmail = table.Column<string>(type: "TEXT", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: true),
                    ProfileId = table.Column<string>(type: "TEXT", nullable: true),
                    PersonalSpaceId = table.Column<string>(type: "TEXT", nullable: true),
                    InboxId = table.Column<string>(type: "TEXT", nullable: true),
                    StorageBytes = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    MembershipVersion = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    DeletedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Accounts", x => x.Id);
                    table.CheckConstraint("CK_Accounts_PrimaryEmail_Lower", "\"PrimaryEmail\" = lower(\"PrimaryEmail\")");
                    table.CheckConstraint("CK_Accounts_StorageBytes", "\"StorageBytes\" >= 0");
                });

            migrationBuilder.CreateTable(
                name: "AuditEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    At = table.Column<long>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEvents", x => x.Id);
                    table.CheckConstraint("CK_AuditEvents_Kind", "\"Kind\" IN ('sign-in', 'device-added', 'device-revoked', 'account-deleted', 'quota', 'space-created', 'space-deleted', 'space-restored', 'member-added', 'member-removed', 'member-role', 'invite-created', 'invite-used', 'invite-revoked', 'agent-created', 'agent-paused', 'agent-removed', 'agent-reverted', 'move')");
                });

            migrationBuilder.CreateTable(
                name: "BlobDeletions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    StorageKey = table.Column<string>(type: "TEXT", nullable: false),
                    NotBefore = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlobDeletions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BlobObjects",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    ByteSize = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    StorageKey = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlobObjects", x => x.Id);
                    table.CheckConstraint("CK_BlobObjects_ByteSize", "\"ByteSize\" >= 0");
                    table.CheckConstraint("CK_BlobObjects_State", "\"State\" IN ('Clean', 'Blocked')");
                });

            migrationBuilder.CreateTable(
                name: "EmailCodes",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Email = table.Column<string>(type: "TEXT", nullable: false),
                    CodeHash = table.Column<string>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    ConsumedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailCodes", x => x.Id);
                    table.CheckConstraint("CK_EmailCodes_Attempts", "\"Attempts\" BETWEEN 0 AND 5");
                    table.CheckConstraint("CK_EmailCodes_Email_Lower", "\"Email\" = lower(\"Email\")");
                });

            migrationBuilder.CreateTable(
                name: "AccountLogins",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "TEXT", nullable: false),
                    Subject = table.Column<string>(type: "TEXT", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    Email = table.Column<string>(type: "TEXT", nullable: true),
                    LinkedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountLogins", x => new { x.Provider, x.Subject });
                    table.CheckConstraint("CK_AccountLogins_Provider", "\"Provider\" IN ('email', 'google', 'microsoft', 'apple', 'github')");
                    table.ForeignKey(
                        name: "FK_AccountLogins_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Agents",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    OwnerAccountId = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    PausedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    RemovedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ClientId = table.Column<string>(type: "TEXT", nullable: true),
                    RateWindowStart = table.Column<long>(type: "INTEGER", nullable: true),
                    AddsInWindow = table.Column<int>(type: "INTEGER", nullable: false),
                    ClaimsInWindow = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Agents", x => x.Id);
                    table.CheckConstraint("CK_Agents_Counters", "\"AddsInWindow\" BETWEEN 0 AND 60 AND \"ClaimsInWindow\" BETWEEN 0 AND 30");
                    table.CheckConstraint("CK_Agents_Name", "length(\"Name\") BETWEEN 1 AND 100");
                    table.ForeignKey(
                        name: "FK_Agents_Accounts_OwnerAccountId",
                        column: x => x.OwnerAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Devices",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Platform = table.Column<string>(type: "TEXT", nullable: false),
                    ClientVersion = table.Column<string>(type: "TEXT", nullable: false),
                    ClientSchema = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LastSeenAt = table.Column<long>(type: "INTEGER", nullable: false),
                    RevokedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Devices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Devices_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SyncStreams",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<short>(type: "INTEGER", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: true),
                    SpaceId = table.Column<string>(type: "TEXT", nullable: true),
                    NextSeq = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 1L),
                    ChangesPrunedThroughSeq = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    DeletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    PurgeAfter = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncStreams", x => x.Id);
                    table.CheckConstraint("CK_SyncStreams_Identity", "(\"Kind\" = 1 AND \"AccountId\" IS NOT NULL AND \"AccountId\" = \"Id\" AND \"SpaceId\" IS NULL) OR (\"Kind\" = 2 AND \"SpaceId\" IS NOT NULL AND \"SpaceId\" = \"Id\" AND \"AccountId\" IS NULL)");
                    table.CheckConstraint("CK_SyncStreams_NextSeq", "\"NextSeq\" >= 1");
                    table.CheckConstraint("CK_SyncStreams_Prune", "\"ChangesPrunedThroughSeq\" >= 0");
                    table.ForeignKey(
                        name: "FK_SyncStreams_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttachmentBlobBindings",
                columns: table => new
                {
                    StreamId = table.Column<string>(type: "TEXT", nullable: false),
                    AttachmentId = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    CustodianAccountId = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttachmentBlobBindings", x => new { x.StreamId, x.AttachmentId });
                    table.CheckConstraint("CK_AttachmentBlobBindings_Sha256", "length(\"Sha256\") = 64 AND \"Sha256\" NOT GLOB '*[^0-9a-f]*'");
                    table.ForeignKey(
                        name: "FK_AttachmentBlobBindings_Accounts_CustodianAccountId",
                        column: x => x.CustodianAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AttachmentBlobBindings_SyncStreams_StreamId",
                        column: x => x.StreamId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Blobs",
                columns: table => new
                {
                    StreamId = table.Column<string>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    ObjectId = table.Column<string>(type: "TEXT", nullable: false),
                    ByteSize = table.Column<long>(type: "INTEGER", nullable: false),
                    State = table.Column<string>(type: "TEXT", nullable: false),
                    Detail = table.Column<string>(type: "TEXT", nullable: true),
                    StorageKey = table.Column<string>(type: "TEXT", nullable: false),
                    WrappedKey = table.Column<byte[]>(type: "BLOB", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UnreferencedSince = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Blobs", x => new { x.StreamId, x.Sha256 });
                    table.CheckConstraint("CK_Blobs_ByteSize", "\"ByteSize\" >= 0");
                    table.CheckConstraint("CK_Blobs_Sha256", "length(\"Sha256\") = 64 AND \"Sha256\" NOT GLOB '*[^0-9a-f]*'");
                    table.CheckConstraint("CK_Blobs_State", "\"State\" IN ('Clean', 'Blocked')");
                    table.ForeignKey(
                        name: "FK_Blobs_BlobObjects_ObjectId",
                        column: x => x.ObjectId,
                        principalTable: "BlobObjects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Blobs_SyncStreams_StreamId",
                        column: x => x.StreamId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BlobUploads",
                columns: table => new
                {
                    StreamId = table.Column<string>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: false),
                    ByteSize = table.Column<long>(type: "INTEGER", nullable: false),
                    PartCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlobUploads", x => new { x.StreamId, x.Sha256 });
                    table.CheckConstraint("CK_BlobUploads_ByteSize", "\"ByteSize\" >= 0 AND \"PartCount\" >= 0");
                    table.CheckConstraint("CK_BlobUploads_Sha256", "length(\"Sha256\") = 64 AND \"Sha256\" NOT GLOB '*[^0-9a-f]*'");
                    table.ForeignKey(
                        name: "FK_BlobUploads_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BlobUploads_SyncStreams_StreamId",
                        column: x => x.StreamId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SpaceInvites",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    SpaceId = table.Column<string>(type: "TEXT", nullable: false),
                    TokenHash = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Email = table.Column<string>(type: "TEXT", nullable: true),
                    Role = table.Column<short>(type: "INTEGER", nullable: false),
                    CreatedByMemberId = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: true),
                    RevokedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    MaxUses = table.Column<int>(type: "INTEGER", nullable: true),
                    Uses = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    LastUsedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpaceInvites", x => x.Id);
                    table.CheckConstraint("CK_SpaceInvites_Email_Lower", "\"Email\" IS NULL OR \"Email\" = lower(\"Email\")");
                    table.CheckConstraint("CK_SpaceInvites_MaxUses", "\"MaxUses\" IS NULL OR \"MaxUses\" > 0");
                    table.CheckConstraint("CK_SpaceInvites_Role", "\"Role\" IN (2, 3)");
                    table.CheckConstraint("CK_SpaceInvites_Uses", "\"Uses\" >= 0");
                    table.ForeignKey(
                        name: "FK_SpaceInvites_SyncStreams_SpaceId",
                        column: x => x.SpaceId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SpaceMembers",
                columns: table => new
                {
                    SpaceId = table.Column<string>(type: "TEXT", nullable: false),
                    MemberId = table.Column<string>(type: "TEXT", nullable: false),
                    MemberKind = table.Column<short>(type: "INTEGER", nullable: false),
                    AccountId = table.Column<string>(type: "TEXT", nullable: true),
                    Role = table.Column<short>(type: "INTEGER", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", nullable: false),
                    JoinedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    InvitedByMemberId = table.Column<string>(type: "TEXT", nullable: true),
                    RemovedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    AllowedContainers = table.Column<string>(type: "TEXT", nullable: true),
                    GitHubLogin = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpaceMembers", x => new { x.SpaceId, x.MemberId });
                    table.CheckConstraint("CK_SpaceMembers_KindRole", "(\"MemberKind\" = 1 AND \"Role\" IN (1, 2, 3)) OR (\"MemberKind\" = 2 AND \"Role\" = 4)");
                    table.CheckConstraint("CK_SpaceMembers_MemberKind", "\"MemberKind\" IN (1, 2)");
                    table.CheckConstraint("CK_SpaceMembers_Role", "\"Role\" IN (1, 2, 3, 4)");
                    table.ForeignKey(
                        name: "FK_SpaceMembers_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SpaceMembers_SyncStreams_SpaceId",
                        column: x => x.SpaceId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SyncChanges",
                columns: table => new
                {
                    StreamId = table.Column<string>(type: "TEXT", nullable: false),
                    Seq = table.Column<long>(type: "INTEGER", nullable: false),
                    ChangeId = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    EntityKey = table.Column<string>(type: "TEXT", nullable: false),
                    Op = table.Column<string>(type: "TEXT", nullable: false),
                    Groups = table.Column<string>(type: "TEXT", nullable: false),
                    OriginDevice = table.Column<string>(type: "TEXT", nullable: true),
                    ActorId = table.Column<string>(type: "TEXT", nullable: true),
                    PreviousGroups = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncChanges", x => new { x.StreamId, x.Seq });
                    table.CheckConstraint("CK_SyncChanges_Op", "\"Op\" IN ('upsert', 'purge', 'moved')");
                    table.CheckConstraint("CK_SyncChanges_Seq", "\"Seq\" >= 1");
                    table.ForeignKey(
                        name: "FK_SyncChanges_SyncStreams_StreamId",
                        column: x => x.StreamId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SyncEntities",
                columns: table => new
                {
                    StreamId = table.Column<string>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", nullable: false),
                    EntityKey = table.Column<string>(type: "TEXT", nullable: false),
                    Groups = table.Column<string>(type: "TEXT", nullable: false),
                    PurgedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    MovedTo = table.Column<string>(type: "TEXT", nullable: true),
                    LastSeq = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncEntities", x => new { x.StreamId, x.Kind, x.EntityKey });
                    table.CheckConstraint("CK_SyncEntities_LastSeq", "\"LastSeq\" >= 0");
                    table.ForeignKey(
                        name: "FK_SyncEntities_SyncStreams_StreamId",
                        column: x => x.StreamId,
                        principalTable: "SyncStreams",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "BlobParts",
                columns: table => new
                {
                    StreamId = table.Column<string>(type: "TEXT", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", nullable: false),
                    PartIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    ByteSize = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlobParts", x => new { x.StreamId, x.Sha256, x.PartIndex });
                    table.CheckConstraint("CK_BlobParts_PartIndex", "\"PartIndex\" >= 0 AND \"ByteSize\" > 0");
                    table.ForeignKey(
                        name: "FK_BlobParts_BlobUploads_StreamId_Sha256",
                        columns: x => new { x.StreamId, x.Sha256 },
                        principalTable: "BlobUploads",
                        principalColumns: new[] { "StreamId", "Sha256" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountLogins_AccountId",
                table: "AccountLogins",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "UX_Accounts_PrimaryEmail",
                table: "Accounts",
                column: "PrimaryEmail",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_Accounts_ProfileId",
                table: "Accounts",
                column: "ProfileId",
                unique: true,
                filter: "\"ProfileId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Agents_Owner",
                table: "Agents",
                columns: new[] { "OwnerAccountId", "RemovedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AttachmentBlobBindings_Custodian",
                table: "AttachmentBlobBindings",
                columns: new[] { "CustodianAccountId", "Sha256" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvents_AccountId",
                table: "AuditEvents",
                columns: new[] { "AccountId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_BlobObjects_AccountId",
                table: "BlobObjects",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_ObjectId",
                table: "Blobs",
                column: "ObjectId");

            migrationBuilder.CreateIndex(
                name: "IX_Blobs_UnreferencedSince",
                table: "Blobs",
                column: "UnreferencedSince");

            migrationBuilder.CreateIndex(
                name: "IX_BlobUploads_AccountId",
                table: "BlobUploads",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_BlobUploads_UpdatedAt",
                table: "BlobUploads",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Devices_AccountId",
                table: "Devices",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailCodes_Email",
                table: "EmailCodes",
                columns: new[] { "Email", "CreatedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_SpaceInvites_SpaceId",
                table: "SpaceInvites",
                column: "SpaceId");

            migrationBuilder.CreateIndex(
                name: "UX_SpaceInvites_TokenHash",
                table: "SpaceInvites",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SpaceMembers_AccountId_Live",
                table: "SpaceMembers",
                column: "AccountId",
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SyncChanges_CreatedAt",
                table: "SyncChanges",
                columns: new[] { "StreamId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "UX_SyncChanges_ChangeId",
                table: "SyncChanges",
                columns: new[] { "StreamId", "ChangeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncEntities_Kind_EntityKey",
                table: "SyncEntities",
                columns: new[] { "Kind", "EntityKey" });

            migrationBuilder.CreateIndex(
                name: "IX_SyncStreams_AccountId",
                table: "SyncStreams",
                column: "AccountId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountLogins");

            migrationBuilder.DropTable(
                name: "Agents");

            migrationBuilder.DropTable(
                name: "AttachmentBlobBindings");

            migrationBuilder.DropTable(
                name: "AuditEvents");

            migrationBuilder.DropTable(
                name: "BlobDeletions");

            migrationBuilder.DropTable(
                name: "BlobParts");

            migrationBuilder.DropTable(
                name: "Blobs");

            migrationBuilder.DropTable(
                name: "Devices");

            migrationBuilder.DropTable(
                name: "EmailCodes");

            migrationBuilder.DropTable(
                name: "SpaceInvites");

            migrationBuilder.DropTable(
                name: "SpaceMembers");

            migrationBuilder.DropTable(
                name: "SyncChanges");

            migrationBuilder.DropTable(
                name: "SyncEntities");

            migrationBuilder.DropTable(
                name: "BlobUploads");

            migrationBuilder.DropTable(
                name: "BlobObjects");

            migrationBuilder.DropTable(
                name: "SyncStreams");

            migrationBuilder.DropTable(
                name: "Accounts");
        }
    }
}
