using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EduFlow.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ArchiveGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE FUNCTION public.reject_reactivation() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Archived or revoked record' USING ERRCODE='23514', CONSTRAINT=TG_ARGV[0];
                END $$;
                -- Checking NEW alone would let a caller move archived history to a live
                -- student. Run after FK validation so invalid references retain SQLSTATE 23503.
                CREATE FUNCTION public.keep_history_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD."TenantId" <> NEW."TenantId" OR EXISTS (
                        SELECT FROM public."Students" WHERE "TenantId" = OLD."TenantId"
                        AND "Id" = OLD."StudentId" AND "ArchivedAt" IS NOT NULL FOR SHARE
                    ) THEN
                        RAISE EXCEPTION 'Cannot transfer history' USING ERRCODE='23514', CONSTRAINT='CK_HistoryOwner';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER history_owner AFTER UPDATE OF "TenantId","StudentId" ON "Lessons"
                    FOR EACH ROW EXECUTE FUNCTION public.keep_history_owner();
                CREATE TRIGGER history_owner AFTER UPDATE OF "TenantId","StudentId" ON "InviteLinks"
                    FOR EACH ROW EXECUTE FUNCTION public.keep_history_owner();
                CREATE TRIGGER no_unarchive BEFORE UPDATE ON "Students" FOR EACH ROW
                    WHEN (OLD."ArchivedAt" IS NOT NULL AND NEW."ArchivedAt" IS NULL)
                    EXECUTE FUNCTION public.reject_reactivation('CK_StudentArchived');
                CREATE TRIGGER no_reactivation BEFORE UPDATE ON "TenantMembers" FOR EACH ROW
                    WHEN (OLD."State" = 'Revoked' AND NEW."State" <> OLD."State")
                    EXECUTE FUNCTION public.reject_reactivation('CK_MemberRevoked');

                -- Keep the original locking checks for inserts. On update allow only
                -- historical annotations and shortening an invitation's lifetime.
                DROP TRIGGER live_student ON "Lessons";
                DROP TRIGGER live_student ON "InviteLinks";
                CREATE TRIGGER live_student BEFORE INSERT ON "Lessons"
                    FOR EACH ROW EXECUTE FUNCTION public.require_live_student();
                CREATE TRIGGER live_student BEFORE INSERT ON "InviteLinks"
                    FOR EACH ROW EXECUTE FUNCTION public.require_live_student();
                """);

            const string lesson = """
                (NEW."Id", NEW."TenantId", NEW."TutorId", NEW."StudentId", NEW."TemplateId",
                 NEW."Date", NEW."StartTime", NEW."DurationMinutes", NEW."Recurrence", NEW."RepeatUntil",
                 NEW."Reminder24Sent", NEW."Reminder1Sent", NEW."CreatedAt")
                IS DISTINCT FROM
                (OLD."Id", OLD."TenantId", OLD."TutorId", OLD."StudentId", OLD."TemplateId",
                 OLD."Date", OLD."StartTime", OLD."DurationMinutes", OLD."Recurrence", OLD."RepeatUntil",
                 OLD."Reminder24Sent", OLD."Reminder1Sent", OLD."CreatedAt")
                """;
            const string invite = """
                (NEW."Id", NEW."TenantId", NEW."TutorId", NEW."StudentId", NEW."Code", NEW."Used", NEW."CreatedAt")
                IS DISTINCT FROM
                (OLD."Id", OLD."TenantId", OLD."TutorId", OLD."StudentId", OLD."Code", OLD."Used", OLD."CreatedAt")
                OR NEW."ExpiresAt" > OLD."ExpiresAt"
                """;
            migrationBuilder.Sql($"""
                CREATE TRIGGER student_update BEFORE UPDATE ON "Lessons" FOR EACH ROW
                    WHEN ({lesson} OR NEW."Status" <> OLD."Status")
                    EXECUTE FUNCTION public.require_live_student();
                -- Cancellation must remain possible during archive even after revocation.
                CREATE TRIGGER teacher_update BEFORE UPDATE ON "Lessons" FOR EACH ROW
                    WHEN ({lesson} OR (NEW."Status" <> OLD."Status" AND (NEW."Status" <> 4 OR OLD."Status" NOT IN (0,1,2))))
                    EXECUTE FUNCTION public.check_assignment();
                CREATE TRIGGER student_update BEFORE UPDATE ON "InviteLinks" FOR EACH ROW
                    WHEN ({invite}) EXECUTE FUNCTION public.require_live_student();
                CREATE TRIGGER teacher_update BEFORE UPDATE ON "InviteLinks" FOR EACH ROW
                    WHEN ({invite}) EXECUTE FUNCTION public.check_assignment();
                CREATE TRIGGER teacher_update BEFORE UPDATE ON "ScheduleTemplates" FOR EACH ROW
                    WHEN (NEW."ArchivedAt" IS NULL) EXECUTE FUNCTION public.check_assignment();
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER history_owner ON "Lessons";
                DROP TRIGGER history_owner ON "InviteLinks";
                DROP FUNCTION public.keep_history_owner();
                DROP TRIGGER no_unarchive ON "Students";
                DROP TRIGGER no_reactivation ON "TenantMembers";
                DROP FUNCTION public.reject_reactivation();
                DROP TRIGGER teacher_update ON "ScheduleTemplates";
                """);
            foreach (var table in new[] { "Lessons", "InviteLinks" })
                migrationBuilder.Sql($"""
                    DROP TRIGGER student_update ON "{table}";
                    DROP TRIGGER teacher_update ON "{table}";
                    DROP TRIGGER live_student ON "{table}";
                    CREATE TRIGGER live_student BEFORE INSERT OR UPDATE ON "{table}"
                        FOR EACH ROW EXECUTE FUNCTION public.require_live_student();
                    """);
        }
    }
}
