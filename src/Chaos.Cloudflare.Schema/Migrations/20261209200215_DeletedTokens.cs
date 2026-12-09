using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Chaos.Cloudflare.Schema.Migrations
{
    /// <inheritdoc />
    public partial class DeletedTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DeletedTokens",
                columns: table => new
                {
                    TokenHash = table.Column<string>(type: "TEXT", nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeletedTokens", x => x.TokenHash);
                    table.CheckConstraint("CK_DeletedTokens_Hash", "length(\"TokenHash\") = 64");
                });

            migrationBuilder.CreateIndex(
                name: "IX_DeletedTokens_ExpiresAt",
                table: "DeletedTokens",
                column: "ExpiresAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DeletedTokens");
        }
    }
}
