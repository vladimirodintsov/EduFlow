using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EduFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TenantIsolation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ActiveMemberId",
                table: "AccountSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ActiveTenantId",
                table: "AccountSessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "WorkspaceVersion",
                table: "AccountSessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.DropIndex(
                name: "IX_TenantMembers_TenantId_Id_UserId",
                table: "TenantMembers");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_TenantMembers_TenantId_Id_UserId",
                table: "TenantMembers",
                columns: new[] { "TenantId", "Id", "UserId" });

            migrationBuilder.CreateIndex(
                name: "IX_AccountSessions_ActiveTenantId_ActiveMemberId_UserId",
                table: "AccountSessions",
                columns: new[] { "ActiveTenantId", "ActiveMemberId", "UserId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Session_Workspace",
                table: "AccountSessions",
                sql: "(\"ActiveTenantId\" IS NULL) = (\"ActiveMemberId\" IS NULL) AND \"WorkspaceVersion\" >= 0");

            migrationBuilder.AddForeignKey(
                name: "FK_AccountSessions_TenantMembers_ActiveTenantId_ActiveMemberId~",
                table: "AccountSessions",
                columns: new[] { "ActiveTenantId", "ActiveMemberId", "UserId" },
                principalTable: "TenantMembers",
                principalColumns: new[] { "TenantId", "Id", "UserId" },
                onDelete: ReferentialAction.Restrict);


            migrationBuilder.Sql("""
                INSERT INTO "Tutors" ("Id", "TenantId", "Name")
                    SELECT m."Id", m."TenantId", t."Name"
                    FROM "TenantMembers" m JOIN "Tenants" t ON t."Id" = m."TenantId"
                    WHERE m."Role" = 'Owner' AND m."State" = 'Active' AND t."State" = 'Active'
                    ON CONFLICT ("Id") DO NOTHING;

                GRANT USAGE ON SCHEMA ef TO eduflow_accounts;
                GRANT USAGE, CREATE ON SCHEMA ef TO eduflow_workspace;

                REVOKE ALL ON "Users", "AccountSessions", "AccountChallenges", "AccountAudits",
                    "CredentialChallenges", "TelegramLogins" FROM eduflow_runtime;
                GRANT SELECT, INSERT, UPDATE ON "Users" TO eduflow_accounts;
                GRANT SELECT, INSERT, UPDATE, DELETE ON "AccountSessions", "AccountChallenges",
                    "AccountAudits", "CredentialChallenges", "TelegramLogins" TO eduflow_accounts;

                REVOKE INSERT, UPDATE ON "Tenants", "TenantMembers" FROM eduflow_runtime;
                GRANT UPDATE ("CutoffHours") ON "Tenants" TO eduflow_runtime;
                -- A3's assignment trigger takes FOR SHARE on the member row.
                GRANT UPDATE ("Version") ON "TenantMembers" TO eduflow_runtime;
                GRANT SELECT, INSERT ON "Tenants", "TenantMembers", "Tutors" TO eduflow_workspace;
                GRANT UPDATE ("State") ON "Tenants" TO eduflow_workspace;
                GRANT UPDATE ("Version") ON "TenantMembers" TO eduflow_workspace;

                CREATE FUNCTION ef.list_workspaces(account_id uuid)
                RETURNS TABLE ("MembershipId" uuid, "TenantId" uuid, "Name" text, "Role" text)
                LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                    SELECT m."Id", t."Id", t."Name", m."Role"
                    FROM public."TenantMembers" m JOIN public."Tenants" t ON t."Id" = m."TenantId"
                    WHERE m."UserId" = account_id AND m."State" = 'Active' AND t."State" = 'Active'
                $$;

                CREATE FUNCTION ef.lock_workspace(account_id uuid, member_id uuid)
                RETURNS TABLE ("MembershipId" uuid, "TenantId" uuid, "Name" text, "Role" text)
                LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                    SELECT m."Id", t."Id", t."Name", m."Role"
                    FROM public."TenantMembers" m JOIN public."Tenants" t ON t."Id" = m."TenantId"
                    WHERE m."Id" = member_id AND m."UserId" = account_id
                      AND m."State" = 'Active' AND t."State" = 'Active'
                    FOR NO KEY UPDATE OF t FOR SHARE OF m
                $$;

                CREATE FUNCTION ef.provision_workspace(account_id uuid, workspace_name text)
                RETURNS TABLE ("TenantId" uuid, "Created" boolean)
                LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                DECLARE tenant_id uuid;
                DECLARE member_id uuid;
                BEGIN
                    SELECT t."Id" INTO tenant_id FROM public."Tenants" t WHERE t."ProvisionedForUserId" = account_id;
                    IF FOUND THEN
                        RETURN QUERY SELECT w."TenantId", false FROM ef.list_workspaces(account_id) w
                        WHERE w."TenantId" = tenant_id AND w."Role" = 'Owner';
                        RETURN;
                    END IF;

                    tenant_id := gen_random_uuid();
                    member_id := gen_random_uuid();
                    INSERT INTO public."Tenants" ("Id", "Name", "State", "ProvisionedForUserId")
                        VALUES (tenant_id, workspace_name, 'Draft', account_id);
                    INSERT INTO public."TenantMembers" ("Id", "TenantId", "UserId", "Role", "State")
                        VALUES (member_id, tenant_id, account_id, 'Owner', 'Active');
                    INSERT INTO public."Tutors" ("Id", "TenantId", "Name")
                        VALUES (member_id, tenant_id, workspace_name);
                    UPDATE public."Tenants" SET "State" = 'Active' WHERE "Id" = tenant_id;
                    RETURN QUERY SELECT tenant_id, true;
                END $$;

                REVOKE ALL ON FUNCTION ef.list_workspaces(uuid), ef.lock_workspace(uuid, uuid),
                    ef.provision_workspace(uuid, text) FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION ef.list_workspaces(uuid),
                    ef.provision_workspace(uuid, text) TO eduflow_accounts;
                GRANT EXECUTE ON FUNCTION ef.lock_workspace(uuid, uuid) TO eduflow_accounts, eduflow_runtime;
                ALTER FUNCTION ef.list_workspaces(uuid) OWNER TO eduflow_workspace;
                ALTER FUNCTION ef.lock_workspace(uuid, uuid) OWNER TO eduflow_workspace;
                ALTER FUNCTION ef.provision_workspace(uuid, text) OWNER TO eduflow_workspace;
                REVOKE CREATE ON SCHEMA ef FROM eduflow_workspace;
                """);

            foreach (var table in Tables)
            {
                var tenantColumn = table == "Tenants" ? "Id" : "TenantId";
                var match = $""" "{tenantColumn}" = NULLIF(pg_catalog.current_setting('app.tenant_id', true), '')::uuid """;
                migrationBuilder.Sql($"""
                    ALTER TABLE "{table}" ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE "{table}" FORCE ROW LEVEL SECURITY;
                    CREATE POLICY tenant_scope ON "{table}" TO eduflow_runtime
                        USING ({match}) WITH CHECK ({match});
                    """);
            }

            // Only the workspace functions run as this NOLOGIN role. No business tables are granted.
            foreach (var table in new[] { "Tenants", "TenantMembers", "Tutors" })
                migrationBuilder.Sql($"""
                    CREATE POLICY workspace_read ON "{table}" FOR SELECT TO eduflow_workspace USING (true);
                    CREATE POLICY workspace_create ON "{table}" FOR INSERT TO eduflow_workspace WITH CHECK (true);
                    """);

            foreach (var table in new[] { "Tenants", "TenantMembers" })
                migrationBuilder.Sql($"""
                    CREATE POLICY workspace_lock ON "{table}" FOR UPDATE TO eduflow_workspace
                        USING (true) WITH CHECK (true);
                    """);
        }

        private static readonly string[] Tables =
            ["Tenants", "TenantMembers", "Tutors", "Students", "ScheduleTemplates", "Lessons", "InviteLinks"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
                migrationBuilder.Sql($"""
                    DROP POLICY IF EXISTS workspace_lock ON "{table}";
                    DROP POLICY IF EXISTS workspace_create ON "{table}";
                    DROP POLICY IF EXISTS workspace_read ON "{table}";
                    DROP POLICY tenant_scope ON "{table}";
                    ALTER TABLE "{table}" NO FORCE ROW LEVEL SECURITY;
                    ALTER TABLE "{table}" DISABLE ROW LEVEL SECURITY;
                    """);

            migrationBuilder.Sql("""
                DROP FUNCTION ef.provision_workspace(uuid, text), ef.list_workspaces(uuid),
                    ef.lock_workspace(uuid, uuid);
                REVOKE USAGE ON SCHEMA ef FROM eduflow_workspace, eduflow_accounts;
                REVOKE ALL ON "Tenants", "TenantMembers", "Tutors" FROM eduflow_workspace;
                REVOKE UPDATE ("State") ON "Tenants" FROM eduflow_workspace;
                REVOKE UPDATE ("Version") ON "TenantMembers" FROM eduflow_workspace;
                REVOKE UPDATE ("CutoffHours") ON "Tenants" FROM eduflow_runtime;
                REVOKE UPDATE ("Version") ON "TenantMembers" FROM eduflow_runtime;
                GRANT INSERT, UPDATE ON "Tenants", "TenantMembers" TO eduflow_runtime;
                REVOKE ALL ON "Users", "AccountSessions", "AccountChallenges", "AccountAudits",
                    "CredentialChallenges", "TelegramLogins" FROM eduflow_accounts;
                GRANT SELECT, INSERT, UPDATE ON "Users" TO eduflow_runtime;
                GRANT SELECT, INSERT, UPDATE, DELETE ON "AccountSessions", "AccountChallenges", "AccountAudits",
                    "CredentialChallenges", "TelegramLogins" TO eduflow_runtime;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_AccountSessions_TenantMembers_ActiveTenantId_ActiveMemberId~",
                table: "AccountSessions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_TenantMembers_TenantId_Id_UserId",
                table: "TenantMembers");

            migrationBuilder.DropIndex(
                name: "IX_AccountSessions_ActiveTenantId_ActiveMemberId_UserId",
                table: "AccountSessions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Session_Workspace",
                table: "AccountSessions");

            migrationBuilder.CreateIndex(
                name: "IX_TenantMembers_TenantId_Id_UserId",
                table: "TenantMembers",
                columns: new[] { "TenantId", "Id", "UserId" },
                unique: true);

            migrationBuilder.DropColumn(
                name: "ActiveMemberId",
                table: "AccountSessions");

            migrationBuilder.DropColumn(
                name: "ActiveTenantId",
                table: "AccountSessions");

            migrationBuilder.DropColumn(
                name: "WorkspaceVersion",
                table: "AccountSessions");
        }
    }
}
