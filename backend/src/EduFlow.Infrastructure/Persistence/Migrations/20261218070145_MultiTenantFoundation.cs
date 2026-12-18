using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EduFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MultiTenantFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE "Tutors", "Students", "Lessons", "InviteLinks", "ScheduleTemplates" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT FROM "Tutors" UNION ALL SELECT FROM "Students" UNION ALL
                               SELECT FROM "Lessons" UNION ALL SELECT FROM "InviteLinks" UNION ALL
                               SELECT FROM "ScheduleTemplates") THEN
                        RAISE EXCEPTION 'A3 requires verified ownership mapping for non-empty A2 data. Use a fresh synthetic database.'
                                USING ERRCODE='EA301';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_InviteLinks_Students_StudentId",
                table: "InviteLinks");

            migrationBuilder.DropForeignKey(
                name: "FK_Lessons_Students_StudentId",
                table: "Lessons");

            migrationBuilder.DropForeignKey(
                name: "FK_Lessons_Tutors_TutorId",
                table: "Lessons");

            migrationBuilder.DropForeignKey(
                name: "FK_ScheduleTemplates_Tutors_TutorId",
                table: "ScheduleTemplates");

            migrationBuilder.DropForeignKey(
                name: "FK_Students_Tutors_TutorId",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Students_TelegramChatId",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Students_TutorId",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_ScheduleTemplates_TutorId",
                table: "ScheduleTemplates");

            migrationBuilder.DropIndex(
                name: "IX_Lessons_StudentId",
                table: "Lessons");

            migrationBuilder.DropIndex(
                name: "IX_Lessons_TutorId_Date",
                table: "Lessons");

            migrationBuilder.DropIndex(
                name: "IX_InviteLinks_Code",
                table: "InviteLinks");

            migrationBuilder.DropIndex(
                name: "IX_InviteLinks_StudentId",
                table: "InviteLinks");

            migrationBuilder.DropColumn(
                name: "BotApiToken",
                table: "Tutors");

            migrationBuilder.DropColumn(
                name: "DefaultCancelCutoffHours",
                table: "Tutors");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Students");

            migrationBuilder.AlterColumn<DateTime>(
                name: "ExpiresAt",
                table: "InviteLinks",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp without time zone");

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "Tutors",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp without time zone");

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Tutors",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "Tutors",
                type: "bigint",
                rowVersion: true,
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "Students",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp without time zone");

            migrationBuilder.AddColumn<DateTime>(
                name: "ArchivedAt",
                table: "Students",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Students",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "Students",
                type: "bigint",
                rowVersion: true,
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "ScheduleTemplates",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp without time zone");

            migrationBuilder.AddColumn<DateTime>(
                name: "ArchivedAt",
                table: "ScheduleTemplates",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "ScheduleTemplates",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "ScheduleTemplates",
                type: "bigint",
                rowVersion: true,
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "Lessons",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp without time zone");

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Lessons",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "Lessons",
                type: "bigint",
                rowVersion: true,
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "InviteLinks",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()",
                oldClrType: typeof(DateTime),
                oldType: "timestamp without time zone");

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "InviteLinks",
                type: "uuid",
                nullable: false);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "InviteLinks",
                type: "bigint",
                rowVersion: true,
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Tutors_TenantId_Id",
                table: "Tutors",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Students_TenantId_Id",
                table: "Students",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_ScheduleTemplates_TenantId_Id",
                table: "ScheduleTemplates",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Lessons_TenantId_Id",
                table: "Lessons",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.AddUniqueConstraint(
                name: "AK_InviteLinks_TenantId_Id",
                table: "InviteLinks",
                columns: new[] { "TenantId", "Id" });

            migrationBuilder.CreateTable(
                name: "Tenants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    CurrencyCode = table.Column<string>(type: "text", nullable: false, defaultValue: "RUB"),
                    Zone = table.Column<string>(type: "text", nullable: false, defaultValue: "Etc/UTC"),
                    CutoffHours = table.Column<int>(type: "integer", nullable: false, defaultValue: 24),
                    LateFeeMode = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    NoShowPct = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    RequestTTL = table.Column<TimeSpan>(type: "interval", nullable: false, defaultValue: new TimeSpan(0, 2, 0, 0, 0)),
                    State = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    Version = table.Column<long>(type: "bigint", rowVersion: true, nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tenants", x => x.Id);
                    table.CheckConstraint("CK_Tenant_Currency", "\"CurrencyCode\" = 'RUB'");
                    table.CheckConstraint("CK_Tenant_Cutoff", "\"CutoffHours\" >= 0");
                    table.CheckConstraint("CK_Tenant_Fee", "\"LateFeeMode\" IN (0,100)");
                    table.CheckConstraint("CK_Tenant_Name", "btrim(\"Name\") <> ''");
                    table.CheckConstraint("CK_Tenant_NoShow", "\"NoShowPct\" BETWEEN 0 AND 100");
                    table.CheckConstraint("CK_Tenant_State", "\"State\" IN ('Draft','Active','Closed')");
                    table.CheckConstraint("CK_Tenant_TTL", "\"RequestTTL\" BETWEEN interval '15 minutes' AND interval '24 hours'");
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    Version = table.Column<long>(type: "bigint", rowVersion: true, nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TenantMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    Version = table.Column<long>(type: "bigint", rowVersion: true, nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantMembers", x => x.Id);
                    table.UniqueConstraint("AK_TenantMembers_TenantId_Id", x => new { x.TenantId, x.Id });
                    table.CheckConstraint("CK_Member_Role", "\"Role\" IN ('Owner','Teacher')");
                    table.CheckConstraint("CK_Member_State", "\"State\" IN ('Active','Revoked')");
                    table.ForeignKey(
                        name: "FK_TenantMembers_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TenantMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Students_TenantId_ArchivedAt_Name",
                table: "Students",
                columns: new[] { "TenantId", "ArchivedAt", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_Students_TenantId_TelegramChatId",
                table: "Students",
                columns: new[] { "TenantId", "TelegramChatId" });

            migrationBuilder.CreateIndex(
                name: "IX_Students_TenantId_TutorId",
                table: "Students",
                columns: new[] { "TenantId", "TutorId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Student_Terms",
                table: "Students",
                sql: "\"LessonPrice\" >= 0 AND \"CancelCutoffHours\" >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleTemplates_TenantId_TutorId_DayOfWeek",
                table: "ScheduleTemplates",
                columns: new[] { "TenantId", "TutorId", "DayOfWeek" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Template_Time",
                table: "ScheduleTemplates",
                sql: "\"DayOfWeek\" BETWEEN 0 AND 6 AND \"DurationMinutes\" > 0");

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_TenantId_StudentId_Status",
                table: "Lessons",
                columns: new[] { "TenantId", "StudentId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_TenantId_TemplateId",
                table: "Lessons",
                columns: new[] { "TenantId", "TemplateId" });

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_TenantId_TutorId_Date",
                table: "Lessons",
                columns: new[] { "TenantId", "TutorId", "Date" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Lesson_Values",
                table: "Lessons",
                sql: "\"DurationMinutes\" > 0 AND \"Status\" BETWEEN 0 AND 4 AND \"Recurrence\" IN (0,1)");

            migrationBuilder.CreateIndex(
                name: "IX_InviteLinks_Code",
                table: "InviteLinks",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InviteLinks_TenantId_StudentId",
                table: "InviteLinks",
                columns: new[] { "TenantId", "StudentId" });

            migrationBuilder.CreateIndex(
                name: "IX_InviteLinks_TenantId_TutorId",
                table: "InviteLinks",
                columns: new[] { "TenantId", "TutorId" });

            migrationBuilder.CreateIndex(
                name: "IX_TenantMembers_TenantId_Id_UserId",
                table: "TenantMembers",
                columns: new[] { "TenantId", "Id", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenantMembers_TenantId_UserId",
                table: "TenantMembers",
                columns: new[] { "TenantId", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TenantMembers_UserId",
                table: "TenantMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "UX_ActiveMember",
                table: "TenantMembers",
                column: "TenantId",
                unique: true,
                filter: "\"State\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "UX_ActiveOwner",
                table: "TenantMembers",
                column: "TenantId",
                unique: true,
                filter: "\"State\" = 'Active' AND \"Role\" = 'Owner'");

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_State",
                table: "Tenants",
                column: "State");

            migrationBuilder.AddForeignKey(
                name: "FK_InviteLinks_Students_TenantId_StudentId",
                table: "InviteLinks",
                columns: new[] { "TenantId", "StudentId" },
                principalTable: "Students",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InviteLinks_Tenants_TenantId",
                table: "InviteLinks",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_InviteLinks_Tutors_TenantId_TutorId",
                table: "InviteLinks",
                columns: new[] { "TenantId", "TutorId" },
                principalTable: "Tutors",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Lessons_ScheduleTemplates_TenantId_TemplateId",
                table: "Lessons",
                columns: new[] { "TenantId", "TemplateId" },
                principalTable: "ScheduleTemplates",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Lessons_Students_TenantId_StudentId",
                table: "Lessons",
                columns: new[] { "TenantId", "StudentId" },
                principalTable: "Students",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Lessons_Tenants_TenantId",
                table: "Lessons",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Lessons_Tutors_TenantId_TutorId",
                table: "Lessons",
                columns: new[] { "TenantId", "TutorId" },
                principalTable: "Tutors",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ScheduleTemplates_Tenants_TenantId",
                table: "ScheduleTemplates",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ScheduleTemplates_Tutors_TenantId_TutorId",
                table: "ScheduleTemplates",
                columns: new[] { "TenantId", "TutorId" },
                principalTable: "Tutors",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Students_Tenants_TenantId",
                table: "Students",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Students_Tutors_TenantId_TutorId",
                table: "Students",
                columns: new[] { "TenantId", "TutorId" },
                principalTable: "Tutors",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Tutors_TenantMembers_TenantId_Id",
                table: "Tutors",
                columns: new[] { "TenantId", "Id" },
                principalTable: "TenantMembers",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Tutors_Tenants_TenantId",
                table: "Tutors",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE FUNCTION public.check_tenant() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NOT EXISTS (SELECT FROM pg_timezone_names WHERE name = NEW."Zone"
                                   AND name NOT LIKE 'posix/%' AND name NOT LIKE 'right/%') THEN
                        RAISE EXCEPTION 'Unknown time zone' USING ERRCODE='23514', CONSTRAINT='CK_Tenant_Zone';
                    END IF;
                    IF NEW."State" = 'Active' AND NOT EXISTS (
                        SELECT FROM public."TenantMembers" WHERE "TenantId" = NEW."Id"
                        AND "Role" = 'Owner' AND "State" = 'Active' FOR SHARE
                    ) THEN
                        RAISE EXCEPTION 'Active tenant requires owner' USING ERRCODE='23514', CONSTRAINT='CK_ActiveOwner';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER check_tenant BEFORE INSERT OR UPDATE OF "State", "Zone" ON "Tenants"
                    FOR EACH ROW EXECUTE FUNCTION public.check_tenant();

                CREATE FUNCTION public.keep_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."Role" = 'Owner' AND OLD."State" = 'Active' AND EXISTS (
                        SELECT FROM public."Tenants" WHERE "Id" = OLD."TenantId" AND "State" = 'Active' FOR SHARE
                    ) THEN
                        RAISE EXCEPTION 'Deactivate tenant before revoking owner'
                            USING ERRCODE='23514', CONSTRAINT='CK_ActiveOwner';
                    END IF;
                    RETURN COALESCE(NEW, OLD);
                END $$;
                CREATE TRIGGER keep_owner BEFORE DELETE OR UPDATE OF "State","Role","TenantId","UserId","Id"
                    ON "TenantMembers" FOR EACH ROW EXECUTE FUNCTION public.keep_owner();

                CREATE FUNCTION public.archive_student() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE public."Lessons" SET "Status" = 4, "CancelledBy" = 'tutor',
                        "CancelReason" = 'Архивирование ученика'
                    WHERE "TenantId" = NEW."TenantId" AND "StudentId" = NEW."Id"
                      AND ("Status" = 1 OR ("Status" IN (0,2) AND "Date" + "StartTime" >=
                          NEW."ArchivedAt" AT TIME ZONE
                          (SELECT "Zone" FROM public."Tenants" WHERE "Id" = NEW."TenantId")));
                    RETURN NEW;
                END $$;
                CREATE TRIGGER archive_student BEFORE UPDATE OF "ArchivedAt" ON "Students"
                    FOR EACH ROW WHEN (OLD."ArchivedAt" IS NULL AND NEW."ArchivedAt" IS NOT NULL)
                    EXECUTE FUNCTION public.archive_student();

                CREATE FUNCTION public.require_live_student() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE archived timestamptz;
                BEGIN
                    SELECT "ArchivedAt" INTO archived FROM public."Students"
                        WHERE "TenantId" = NEW."TenantId" AND "Id" = NEW."StudentId" FOR SHARE;
                    IF archived IS NOT NULL THEN
                        RAISE EXCEPTION 'Archived student' USING ERRCODE='23514', CONSTRAINT='CK_LiveStudent';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER live_student BEFORE INSERT OR UPDATE ON "Lessons"
                    FOR EACH ROW EXECUTE FUNCTION public.require_live_student();
                CREATE TRIGGER live_student BEFORE INSERT OR UPDATE ON "InviteLinks"
                    FOR EACH ROW EXECUTE FUNCTION public.require_live_student();

                CREATE FUNCTION public.check_assignment() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE active boolean;
                BEGIN
                    -- Missing targets are diagnosed by the composite FKs.
                    SELECT m."State" = 'Active' AND t."State" = 'Active' INTO active
                    FROM public."TenantMembers" m JOIN public."Tenants" t ON t."Id" = m."TenantId"
                    WHERE m."TenantId" = NEW."TenantId" AND m."Id" = NEW."TutorId" FOR SHARE;
                    IF active IS FALSE THEN
                        RAISE EXCEPTION 'Inactive teacher' USING ERRCODE='23514', CONSTRAINT='CK_LiveTeacher';
                    END IF;
                    RETURN NEW;
                END $$;

                CREATE FUNCTION public.check_template() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE archived timestamptz;
                BEGIN
                    SELECT "ArchivedAt" INTO archived FROM public."ScheduleTemplates"
                        WHERE "TenantId" = NEW."TenantId" AND "Id" = NEW."TemplateId" FOR SHARE;
                    IF archived IS NOT NULL THEN
                        RAISE EXCEPTION 'Archived template' USING ERRCODE='23514', CONSTRAINT='CK_LiveTemplate';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER live_template BEFORE INSERT OR UPDATE OF "TemplateId","TenantId" ON "Lessons"
                    FOR EACH ROW EXECUTE FUNCTION public.check_template();

                CREATE FUNCTION public.bump_version() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    NEW."Version" := OLD."Version" + 1;
                    RETURN NEW;
                END $$;
                """);

            foreach (var table in AssignedTables)
                migrationBuilder.Sql($"""
                    CREATE TRIGGER live_teacher BEFORE INSERT OR UPDATE OF "TenantId","TutorId" ON "{table}"
                        FOR EACH ROW EXECUTE FUNCTION public.check_assignment();
                    """);

            foreach (var table in Tables)
                migrationBuilder.Sql($"""
                    CREATE TRIGGER bump_version BEFORE UPDATE ON "{table}"
                        FOR EACH ROW EXECUTE FUNCTION public.bump_version();
                    REVOKE DELETE ON "{table}" FROM eduflow_runtime;
                    """);
        }

        private static readonly string[] AssignedTables = ["Students", "Lessons", "ScheduleTemplates", "InviteLinks"];
        private static readonly string[] Tables =
            ["Users", "Tenants", "TenantMembers", "Tutors", "Students", "Lessons", "ScheduleTemplates", "InviteLinks"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
                migrationBuilder.Sql($"""
                    LOCK TABLE "{table}" IN ACCESS EXCLUSIVE MODE;
                    DO $$ BEGIN
                        IF EXISTS (SELECT FROM "{table}") THEN
                            RAISE EXCEPTION 'A3 rollback requires empty tables';
                        END IF;
                    END $$;
                    DROP TRIGGER bump_version ON "{table}";
                    GRANT DELETE ON "{table}" TO eduflow_runtime;
                    """);

            foreach (var table in AssignedTables)
                migrationBuilder.Sql($"""DROP TRIGGER live_teacher ON "{table}";""");

            migrationBuilder.Sql("""
                DROP TRIGGER live_template ON "Lessons";
                DROP FUNCTION public.check_assignment(), public.check_template();
                DROP TRIGGER live_student ON "Lessons";
                DROP TRIGGER live_student ON "InviteLinks";
                DROP TRIGGER archive_student ON "Students";
                DROP TRIGGER keep_owner ON "TenantMembers";
                DROP TRIGGER check_tenant ON "Tenants";
                DROP FUNCTION public.bump_version(), public.require_live_student(), public.archive_student(),
                              public.keep_owner(), public.check_tenant();
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_InviteLinks_Students_TenantId_StudentId",
                table: "InviteLinks");

            migrationBuilder.DropForeignKey(
                name: "FK_InviteLinks_Tenants_TenantId",
                table: "InviteLinks");

            migrationBuilder.DropForeignKey(
                name: "FK_InviteLinks_Tutors_TenantId_TutorId",
                table: "InviteLinks");

            migrationBuilder.DropForeignKey(
                name: "FK_Lessons_ScheduleTemplates_TenantId_TemplateId",
                table: "Lessons");

            migrationBuilder.DropForeignKey(
                name: "FK_Lessons_Students_TenantId_StudentId",
                table: "Lessons");

            migrationBuilder.DropForeignKey(
                name: "FK_Lessons_Tenants_TenantId",
                table: "Lessons");

            migrationBuilder.DropForeignKey(
                name: "FK_Lessons_Tutors_TenantId_TutorId",
                table: "Lessons");

            migrationBuilder.DropForeignKey(
                name: "FK_ScheduleTemplates_Tenants_TenantId",
                table: "ScheduleTemplates");

            migrationBuilder.DropForeignKey(
                name: "FK_ScheduleTemplates_Tutors_TenantId_TutorId",
                table: "ScheduleTemplates");

            migrationBuilder.DropForeignKey(
                name: "FK_Students_Tenants_TenantId",
                table: "Students");

            migrationBuilder.DropForeignKey(
                name: "FK_Students_Tutors_TenantId_TutorId",
                table: "Students");

            migrationBuilder.DropForeignKey(
                name: "FK_Tutors_TenantMembers_TenantId_Id",
                table: "Tutors");

            migrationBuilder.DropForeignKey(
                name: "FK_Tutors_Tenants_TenantId",
                table: "Tutors");

            migrationBuilder.DropTable(
                name: "TenantMembers");

            migrationBuilder.DropTable(
                name: "Tenants");

            migrationBuilder.DropTable(
                name: "Users");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Tutors_TenantId_Id",
                table: "Tutors");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Students_TenantId_Id",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Students_TenantId_ArchivedAt_Name",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Students_TenantId_TelegramChatId",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Students_TenantId_TutorId",
                table: "Students");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Student_Terms",
                table: "Students");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_ScheduleTemplates_TenantId_Id",
                table: "ScheduleTemplates");

            migrationBuilder.DropIndex(
                name: "IX_ScheduleTemplates_TenantId_TutorId_DayOfWeek",
                table: "ScheduleTemplates");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Template_Time",
                table: "ScheduleTemplates");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Lessons_TenantId_Id",
                table: "Lessons");

            migrationBuilder.DropIndex(
                name: "IX_Lessons_TenantId_StudentId_Status",
                table: "Lessons");

            migrationBuilder.DropIndex(
                name: "IX_Lessons_TenantId_TemplateId",
                table: "Lessons");

            migrationBuilder.DropIndex(
                name: "IX_Lessons_TenantId_TutorId_Date",
                table: "Lessons");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Lesson_Values",
                table: "Lessons");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_InviteLinks_TenantId_Id",
                table: "InviteLinks");

            migrationBuilder.DropIndex(
                name: "IX_InviteLinks_Code",
                table: "InviteLinks");

            migrationBuilder.DropIndex(
                name: "IX_InviteLinks_TenantId_StudentId",
                table: "InviteLinks");

            migrationBuilder.DropIndex(
                name: "IX_InviteLinks_TenantId_TutorId",
                table: "InviteLinks");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Tutors");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Tutors");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "ScheduleTemplates");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "ScheduleTemplates");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "ScheduleTemplates");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "InviteLinks");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "InviteLinks");

            migrationBuilder.AlterColumn<DateTime>(
                name: "ExpiresAt",
                table: "InviteLinks",
                type: "timestamp without time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone");

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "Tutors",
                type: "timestamp without time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "now()");

            migrationBuilder.AddColumn<string>(
                name: "BotApiToken",
                table: "Tutors",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "DefaultCancelCutoffHours",
                table: "Tutors",
                type: "integer",
                nullable: false,
                defaultValue: 24);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "Students",
                type: "timestamp without time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "now()");

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Students",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "ScheduleTemplates",
                type: "timestamp without time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "now()");

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "Lessons",
                type: "timestamp without time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "now()");

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "InviteLinks",
                type: "timestamp without time zone",
                nullable: false,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldDefaultValueSql: "now()");

            migrationBuilder.CreateIndex(
                name: "IX_Students_TelegramChatId",
                table: "Students",
                column: "TelegramChatId");

            migrationBuilder.CreateIndex(
                name: "IX_Students_TutorId",
                table: "Students",
                column: "TutorId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleTemplates_TutorId",
                table: "ScheduleTemplates",
                column: "TutorId");

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_StudentId",
                table: "Lessons",
                column: "StudentId");

            migrationBuilder.CreateIndex(
                name: "IX_Lessons_TutorId_Date",
                table: "Lessons",
                columns: new[] { "TutorId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_InviteLinks_Code",
                table: "InviteLinks",
                column: "Code");

            migrationBuilder.CreateIndex(
                name: "IX_InviteLinks_StudentId",
                table: "InviteLinks",
                column: "StudentId");

            migrationBuilder.AddForeignKey(
                name: "FK_InviteLinks_Students_StudentId",
                table: "InviteLinks",
                column: "StudentId",
                principalTable: "Students",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Lessons_Students_StudentId",
                table: "Lessons",
                column: "StudentId",
                principalTable: "Students",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Lessons_Tutors_TutorId",
                table: "Lessons",
                column: "TutorId",
                principalTable: "Tutors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ScheduleTemplates_Tutors_TutorId",
                table: "ScheduleTemplates",
                column: "TutorId",
                principalTable: "Tutors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Students_Tutors_TutorId",
                table: "Students",
                column: "TutorId",
                principalTable: "Tutors",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
