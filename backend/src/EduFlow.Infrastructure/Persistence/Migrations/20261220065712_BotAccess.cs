using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EduFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BotAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Students_TenantId_TelegramChatId",
                table: "Students");

            migrationBuilder.AddColumn<DateTime>(
                name: "TelegramVerifiedAt",
                table: "Students",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Students_TenantId_TelegramChatId",
                table: "Students",
                columns: new[] { "TenantId", "TelegramChatId" },
                unique: true,
                filter: "\"TelegramVerifiedAt\" IS NOT NULL AND \"ArchivedAt\" IS NULL");
            migrationBuilder.Sql("""
                CREATE TABLE ef.bot_inbox (event_key text PRIMARY KEY, received timestamptz DEFAULT now());
                REVOKE ALL ON ef.bot_inbox FROM eduflow_runtime, PUBLIC;
                CREATE FUNCTION ef.bot_claim(k text) RETURNS boolean
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                BEGIN
                    DELETE FROM ef.bot_inbox WHERE received < now() - interval '3 minutes' AND event_key LIKE 'n:%';
                    INSERT INTO ef.bot_inbox(event_key) VALUES(k) ON CONFLICT DO NOTHING;
                    RETURN FOUND;
                END $$;
                REVOKE ALL ON FUNCTION ef.bot_claim(text) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION ef.bot_claim(text) TO eduflow_runtime;

                GRANT USAGE, CREATE ON SCHEMA ef TO eduflow_workspace;
                GRANT SELECT ("TenantId","TutorId","TelegramChatId","TelegramVerifiedAt","ArchivedAt")
                    ON "Students" TO eduflow_workspace;
                GRANT SELECT ("TenantId","TutorId","Code","Used","ExpiresAt")
                    ON "InviteLinks" TO eduflow_workspace;
                CREATE POLICY bot_lookup ON "Students" FOR SELECT TO eduflow_workspace
                    USING ("TelegramVerifiedAt" IS NOT NULL AND "ArchivedAt" IS NULL);
                CREATE POLICY bot_lookup ON "InviteLinks" FOR SELECT TO eduflow_workspace
                    USING (NOT "Used" AND "ExpiresAt" > now());
                CREATE FUNCTION ef.bot_jobs(chat bigint, digest text, reminders boolean)
                RETURNS TABLE ("TenantId" uuid, "UserId" uuid, "MemberId" uuid)
                LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                    SELECT m."TenantId", m."UserId", m."Id"
                    FROM public."TenantMembers" m
                    WHERE m."Role" = 'Owner' AND m."State" = 'Active' AND (
                        (digest <> '' AND EXISTS (SELECT FROM public."InviteLinks" i
                            WHERE i."TenantId" = m."TenantId" AND i."TutorId" = m."Id" AND i."Code" = digest))
                        OR (digest = '' AND EXISTS (SELECT FROM public."Students" s
                            WHERE s."TenantId" = m."TenantId" AND s."TutorId" = m."Id"
                            AND (reminders OR s."TelegramChatId" = chat))))
                $$;
                REVOKE ALL ON FUNCTION ef.bot_jobs(bigint,text,boolean) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION ef.bot_jobs(bigint,text,boolean) TO eduflow_runtime;
                ALTER FUNCTION ef.bot_jobs(bigint,text,boolean) OWNER TO eduflow_workspace;
                REVOKE CREATE ON SCHEMA ef FROM eduflow_workspace;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION ef.bot_jobs(bigint,text,boolean);
                DROP POLICY bot_lookup ON "Students";
                DROP POLICY bot_lookup ON "InviteLinks";
                REVOKE SELECT ("TenantId","TutorId","TelegramChatId","TelegramVerifiedAt","ArchivedAt")
                    ON "Students" FROM eduflow_workspace;
                REVOKE SELECT ("TenantId","TutorId","Code","Used","ExpiresAt")
                    ON "InviteLinks" FROM eduflow_workspace;
                DROP FUNCTION ef.bot_claim(text);
                DROP TABLE ef.bot_inbox;
                """);
            migrationBuilder.DropIndex(
                name: "IX_Students_TenantId_TelegramChatId",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "TelegramVerifiedAt",
                table: "Students");

            migrationBuilder.CreateIndex(
                name: "IX_Students_TenantId_TelegramChatId",
                table: "Students",
                columns: new[] { "TenantId", "TelegramChatId" });
        }
    }
}
