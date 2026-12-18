using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EduFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TelegramOidcCredentials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NoticeRetryAt",
                table: "AccountAudits",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingNoticeEmail",
                table: "AccountAudits",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CredentialChallenges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Purpose = table.Column<string>(type: "text", nullable: false),
                    TokenHash = table.Column<string>(type: "text", nullable: false),
                    BrowserHash = table.Column<string>(type: "text", nullable: false),
                    IssuedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Target = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    LoginId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProtectedVerifier = table.Column<string>(type: "text", nullable: true),
                    NonceHash = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    Version = table.Column<long>(type: "bigint", rowVersion: true, nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CredentialChallenges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CredentialChallenges_AccountSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "AccountSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CredentialChallenges_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TelegramLogins",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Issuer = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, collation: "C"),
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, collation: "C"),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    Version = table.Column<long>(type: "bigint", rowVersion: true, nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelegramLogins", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelegramLogins_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PendingCredentialNotice",
                table: "AccountAudits",
                column: "OccurredAt",
                filter: "\"PendingNoticeEmail\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CredentialChallenges_ExpiresAt",
                table: "CredentialChallenges",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_CredentialChallenges_SessionId",
                table: "CredentialChallenges",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_CredentialChallenges_TokenHash",
                table: "CredentialChallenges",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CredentialChallenges_UserId",
                table: "CredentialChallenges",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_TelegramLogins_Issuer_Subject",
                table: "TelegramLogins",
                columns: new[] { "Issuer", "Subject" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelegramLogins_UserId",
                table: "TelegramLogins",
                column: "UserId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CredentialChallenges");

            migrationBuilder.DropTable(
                name: "TelegramLogins");

            migrationBuilder.DropIndex(
                name: "IX_PendingCredentialNotice",
                table: "AccountAudits");

            migrationBuilder.DropColumn(
                name: "NoticeRetryAt",
                table: "AccountAudits");

            migrationBuilder.DropColumn(
                name: "PendingNoticeEmail",
                table: "AccountAudits");
        }
    }
}
