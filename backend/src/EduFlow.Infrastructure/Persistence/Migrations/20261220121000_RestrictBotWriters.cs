using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EduFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext)), Migration("20261220121000_RestrictBotWriters")]
public sealed class RestrictBotWriters : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- app.tenant_id scopes rows, but is freely settable by a runtime login.
            GRANT USAGE ON SCHEMA public, ef TO eduflow_bot_job;
            GRANT SELECT ON "Tenants","TenantMembers","Tutors","Students","Lessons","ScheduleTemplates","InviteLinks"
                TO eduflow_bot_job;
            GRANT INSERT, UPDATE ON "Lessons" TO eduflow_bot_job;
            GRANT UPDATE ("Used") ON "InviteLinks" TO eduflow_bot_job;
            GRANT UPDATE ("TelegramChatId","TelegramVerifiedAt") ON "Students" TO eduflow_bot_job;
            -- FOR SHARE in assignment and template triggers requires an UPDATE privilege.
            GRANT UPDATE ("Version") ON "Tenants","TenantMembers","ScheduleTemplates" TO eduflow_bot_job;
            SET LOCAL ROLE eduflow_workspace;
            GRANT EXECUTE ON FUNCTION ef.lock_workspace(uuid,uuid), ef.bot_jobs(bigint,text,boolean) TO eduflow_bot_job;
            RESET ROLE;

            CREATE FUNCTION ef.guard_bot_binding() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$
            BEGIN
                IF session_user <> 'eduflow_bot_job' AND
                    (NEW."TelegramChatId" IS NOT NULL OR NEW."TelegramVerifiedAt" IS NOT NULL) AND
                    (TG_OP = 'INSERT' OR
                     (NEW."Id",NEW."TenantId",NEW."TutorId",NEW."TelegramChatId",NEW."TelegramVerifiedAt")
                     IS DISTINCT FROM
                     (OLD."Id",OLD."TenantId",OLD."TutorId",OLD."TelegramChatId",OLD."TelegramVerifiedAt")) THEN
                    RAISE insufficient_privilege;
                END IF;
                RETURN NEW;
            END $$;
            REVOKE ALL ON FUNCTION ef.guard_bot_binding() FROM PUBLIC;
            CREATE TRIGGER guard_bot_binding BEFORE INSERT OR UPDATE ON "Students"
                FOR EACH ROW EXECUTE FUNCTION ef.guard_bot_binding();

            GRANT CREATE ON SCHEMA ef TO eduflow_queue;
            SET LOCAL ROLE eduflow_queue;
            REVOKE ALL ON FUNCTION ef.bot_record(text,text), ef.bot_enqueue(text,text,bigint,jsonb)
                FROM PUBLIC, eduflow_runtime;
            GRANT EXECUTE ON FUNCTION ef.bot_record(text,text), ef.bot_enqueue(text,text,bigint,jsonb)
                TO eduflow_bot_job;

            CREATE OR REPLACE FUNCTION ef.bot_record(k text, result text) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            BEGIN
                IF NOT (session_user = 'eduflow_bot' OR
                    (session_user = 'eduflow_bot_job' AND k ~ '^u:[0-9]+$' AND result='accepted'
                     AND nullif(current_setting('app.tenant_id',true),'')::uuid IS NOT NULL)) THEN
                    RAISE insufficient_privilege;
                END IF;
                IF k LIKE 'n:%' THEN
                    DELETE FROM ef.bot_inbox WHERE event_key LIKE 'n:%' AND received < now()-interval '3 minutes';
                END IF;
                INSERT INTO ef.bot_inbox(event_key,ack) VALUES(k,result) ON CONFLICT DO NOTHING;
                RETURN FOUND;
            END $$;
            CREATE OR REPLACE FUNCTION ef.bot_enqueue(source_key text, event text, chat bigint, body jsonb) RETURNS void
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            DECLARE scope uuid := nullif(current_setting('app.tenant_id',true),'')::uuid;
            BEGIN
                IF NOT ((session_user = 'eduflow_bot' AND scope IS NULL AND source_key IS NOT NULL)
                     OR (session_user = 'eduflow_bot_job' AND scope IS NOT NULL))
                   OR chat IS NULL OR chat <= 0 OR body->>'ChatId' IS DISTINCT FROM chat::text
                   OR jsonb_typeof(body->'Bindings') IS DISTINCT FROM 'array'
                   OR jsonb_array_length(body->'Bindings') = 0 THEN
                    RAISE insufficient_privilege;
                END IF;
                INSERT INTO ef.bot_outbox(tenant_id,inbox_key,event_key,recipient,payload)
                VALUES(scope,source_key,coalesce(scope::text,'global') || ':' || event,
                       sha256(convert_to(chat::text,'UTF8')),body)
                ON CONFLICT (event_key) DO NOTHING;
            END $$;

            RESET ROLE;
            REVOKE CREATE ON SCHEMA ef FROM eduflow_queue;
            """);

        foreach (var table in new[] { "Tenants", "TenantMembers", "Tutors", "Students", "ScheduleTemplates", "Lessons", "InviteLinks" })
            migrationBuilder.Sql($"""ALTER POLICY tenant_scope ON "{table}" TO eduflow_runtime, eduflow_bot_job""");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Do not restore runtime access to transport writers.");
}
