using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EduFlow.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext)), Migration("20261221120000_Operations")]
public sealed class Operations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            GRANT USAGE ON SCHEMA ef TO eduflow_operator;
            GRANT USAGE, CREATE ON SCHEMA ef TO eduflow_ops_owner;
            REVOKE UPDATE,DELETE ON public."AccountAudits" FROM eduflow_accounts;
            GRANT UPDATE ("PendingNoticeEmail","NoticeRetryAt") ON public."AccountAudits" TO eduflow_accounts;
            GRANT SELECT, UPDATE (status,attempts,due_at,lease_hash,lease_until,error_code,payload) ON ef.bot_outbox TO eduflow_ops_owner;
            GRANT SELECT ON ef.bot_inbox TO eduflow_ops_owner;
            CREATE POLICY ops_read ON ef.bot_inbox FOR SELECT TO eduflow_ops_owner USING(true);
            CREATE POLICY ops_queue ON ef.bot_outbox TO eduflow_ops_owner USING(true);
            GRANT SELECT ("Id","State"), UPDATE ("State") ON public."Users",public."Tenants" TO eduflow_ops_owner;
            GRANT SELECT ("UserId","RevokedAt"), UPDATE ("RevokedAt") ON public."AccountSessions" TO eduflow_ops_owner;
            GRANT SELECT, UPDATE ("Version") ON public."TenantMembers" TO eduflow_ops_owner;
            CREATE POLICY ops_lock ON public."TenantMembers" TO eduflow_ops_owner USING(true);
            CREATE POLICY ops_lock ON public."Tenants" TO eduflow_ops_owner USING(true);

            CREATE INDEX bot_source ON ef.bot_outbox(inbox_key);
            CREATE TABLE ef.audit (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(), at timestamptz NOT NULL DEFAULT clock_timestamp(),
                principal name NOT NULL DEFAULT session_user, actor uuid, tenant uuid, resource uuid,
                action text NOT NULL, outcome text NOT NULL, ticket text, trace text NOT NULL DEFAULT txid_current()::text
            );
            CREATE INDEX audit_time ON ef.audit(at);
            CREATE INDEX audit_trace ON ef.audit(trace);
            CREATE INDEX audit_target ON ef.audit(resource,at DESC);
            CREATE TABLE ef.worker (singleton boolean PRIMARY KEY CHECK(singleton), polled timestamptz);
            INSERT INTO ef.worker VALUES(true,NULL);
            REVOKE ALL ON ef.audit,ef.worker FROM PUBLIC,eduflow_runtime;
            ALTER TABLE ef.audit ENABLE ROW LEVEL SECURITY;
            ALTER TABLE ef.audit FORCE ROW LEVEL SECURITY;
            CREATE POLICY audit_insert ON ef.audit FOR INSERT TO eduflow_migrator,eduflow_ops_owner WITH CHECK(true);
            CREATE POLICY audit_read ON ef.audit FOR SELECT TO eduflow_ops_owner,eduflow_migrator USING(true);
            GRANT SELECT,INSERT ON ef.audit TO eduflow_ops_owner;
            GRANT SELECT ON ef.worker TO eduflow_ops_owner;

            CREATE FUNCTION ef.audit_change() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
            SET search_path = pg_catalog, pg_temp AS $$
            DECLARE scope uuid; target uuid; verb text := TG_TABLE_NAME || '.' || TG_OP;
            BEGIN
                IF TG_TABLE_NAME='bot_outbox' THEN
                    scope := NEW.tenant_id;
                    target := NEW.id;
                    verb := 'delivery.' || NEW.status;
                ELSE
                    target := coalesce(NEW."Id",OLD."Id");
                    IF TG_TABLE_NAME='Tenants' THEN scope := target;
                    ELSE scope := coalesce(NEW."TenantId",OLD."TenantId"); END IF;
                    IF TG_TABLE_NAME='Students' AND TG_OP='UPDATE' THEN
                        IF NEW."ArchivedAt" IS DISTINCT FROM OLD."ArchivedAt" THEN verb := 'student.archive';
                        ELSIF NEW."TelegramChatId" IS DISTINCT FROM OLD."TelegramChatId" THEN verb := 'student.binding';
                        END IF;
                    END IF;
                END IF;
                INSERT INTO ef.audit(actor,tenant,resource,action,outcome,trace)
                VALUES(nullif(current_setting('app.actor',true),'')::uuid,scope,target,verb,'ok',
                    coalesce(nullif(left(current_setting('app.trace',true),64),''),txid_current()::text));
                RETURN NULL;
            END $$;
            REVOKE ALL ON FUNCTION ef.audit_change() FROM PUBLIC;
            CREATE TRIGGER audit_queue AFTER INSERT OR UPDATE OF status ON ef.bot_outbox
                FOR EACH ROW EXECUTE FUNCTION ef.audit_change();

            CREATE FUNCTION ef.heartbeat() RETURNS void LANGUAGE sql SECURITY DEFINER
            SET search_path = pg_catalog, pg_temp AS $$
                UPDATE ef.worker SET polled=clock_timestamp() WHERE polled IS NULL OR polled < now()-interval '5 seconds'
            $$;
            REVOKE ALL ON FUNCTION ef.heartbeat() FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION ef.heartbeat() TO eduflow_bot;

            CREATE FUNCTION ef.ops(cmd text, target uuid, ticket_no text) RETURNS jsonb
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            DECLARE q ef.bot_outbox; outcome_code text := 'denied';
                previous ef.audit; dead_count bigint; overdue bigint; lag_seconds int; heartbeat_age int;
            BEGIN
                IF cmd='status' THEN
                    SELECT count(*) FILTER(WHERE status='Dead' AND payload IS NOT NULL),
                        count(*) FILTER(WHERE lease_until<=now()),
                        greatest(0,extract(epoch FROM now()-min(due_at) FILTER(WHERE status='Ready'))::int)
                    INTO dead_count,overdue,lag_seconds FROM ef.bot_outbox;
                    SELECT extract(epoch FROM now()-polled)::int INTO heartbeat_age FROM ef.worker;
                    RETURN jsonb_build_object(
                        'result',CASE WHEN dead_count>0 OR overdue>0 OR lag_seconds>120 OR heartbeat_age IS NULL
                            OR heartbeat_age>90 THEN 'alert' ELSE 'ok' END,
                        'worker',CASE WHEN heartbeat_age IS NULL THEN 'unknown' WHEN heartbeat_age>90 THEN 'stale' ELSE 'polling' END,
                        'workerSeconds',heartbeat_age,'lagSeconds',lag_seconds,'expired',overdue,'dead',dead_count,
                        'inbox',(SELECT count(*) FROM ef.bot_inbox WHERE event_key LIKE 'u:%'),
                        'rejected',(SELECT count(*) FROM ef.bot_inbox WHERE ack='rejected'),
                        'ready',(SELECT count(*) FROM ef.bot_outbox WHERE status='Ready'),
                        'leased',(SELECT count(*) FROM ef.bot_outbox WHERE status='Leased'),
                        'errors',(SELECT count(*) FROM ef.bot_outbox WHERE error_code IS NOT NULL AND payload IS NOT NULL),
                        'purged',(SELECT count(*) FROM ef.bot_outbox WHERE status='Dead' AND payload IS NULL),
                        'examples',(SELECT jsonb_agg(id) FROM (SELECT id FROM ef.bot_outbox
                            WHERE (status='Dead' AND payload IS NOT NULL) OR lease_until<=now() ORDER BY due_at,id LIMIT 20) sample));
                END IF;
                IF cmd='inbox' AND ticket_no ~ '^[0-9]{1,18}$' THEN
                    RETURN jsonb_build_object('result','ok','ack',(SELECT ack FROM ef.bot_inbox
                        WHERE event_key='u:'||ticket_no),'deliveries',(SELECT jsonb_agg(id) FROM ef.bot_outbox
                        WHERE inbox_key='u:'||ticket_no));
                END IF;
                IF cmd='inspect' THEN
                    SELECT * INTO q FROM ef.bot_outbox WHERE id=target;
                    IF NOT FOUND THEN RETURN '{"result":"denied"}'; END IF;
                    RETURN jsonb_build_object('result','ok','state',q.status,'attempts',q.attempts,'purged',q.status='Dead' AND q.payload IS NULL,
                        'due',q.due_at,'leaseUntil',q.lease_until,'error',CASE WHEN q.error_code IN
                        ('retry','limited','failed','stale','blocked','exhausted','unblocked') THEN q.error_code END,
                        'ack',(SELECT ack FROM ef.bot_inbox WHERE event_key=q.inbox_key));
                END IF;
                IF target IS NULL OR ticket_no IS NULL OR ticket_no !~ '^OPS-[1-9][0-9]{0,11}$'
                    OR cmd IS NULL OR cmd NOT IN ('retry','release','unblock','block-user','block-tenant',
                        'restore-user','restore-tenant','revoke','purge-stale') THEN RAISE insufficient_privilege; END IF;

                PERFORM pg_advisory_xact_lock(hashtextextended(target::text,0));
                INSERT INTO ef.audit(resource,action,outcome,ticket) VALUES(target,cmd,'requested',ticket_no);
                IF cmd IN ('restore-user','restore-tenant','unblock') THEN
                    -- A request must refer to a current block, never a future one.
                    IF (cmd='unblock' AND NOT EXISTS(SELECT FROM ef.bot_outbox
                            WHERE id=target AND status='Dead' AND error_code='blocked' FOR UPDATE))
                        OR (cmd='restore-user' AND NOT EXISTS(SELECT FROM public."Users"
                            WHERE "Id"=target AND "State"='Blocked' FOR UPDATE))
                        OR (cmd='restore-tenant' AND NOT EXISTS(SELECT FROM public."Tenants"
                            WHERE "Id"=target AND "State"='Closed' FOR UPDATE)) THEN
                        outcome_code := 'denied';
                    ELSE
                        SELECT * INTO previous FROM ef.audit WHERE resource=target AND (action=cmd OR (cmd='restore-user' AND action='block-user')
                            OR (cmd='restore-tenant' AND action='block-tenant')) AND outcome IN ('pending','ok') ORDER BY at DESC LIMIT 1;
                        IF previous.outcome IS DISTINCT FROM 'pending' OR previous.ticket<>ticket_no
                           OR previous.at<clock_timestamp()-interval '10 minutes' THEN outcome_code := 'pending';
                        ELSIF previous.principal=session_user THEN outcome_code := 'denied';
                        ELSE outcome_code := 'approved'; END IF;
                    END IF;
                ELSE outcome_code := 'approved'; END IF;

                IF outcome_code='approved' THEN
                    outcome_code := 'denied';
                    IF cmd IN ('block-user','restore-user','revoke') THEN
                        PERFORM 1 FROM public."Users" WHERE "Id"=target FOR UPDATE;
                        IF FOUND THEN
                            IF cmd='revoke' THEN outcome_code := 'ok';
                            ELSE
                                UPDATE public."Users" SET "State"=CASE WHEN cmd='block-user' THEN 'Blocked' ELSE 'Active' END
                                WHERE "Id"=target AND "State"=CASE WHEN cmd='block-user' THEN 'Active' ELSE 'Blocked' END;
                                IF FOUND THEN outcome_code := 'ok'; END IF;
                            END IF;
                            IF outcome_code='ok' THEN
                                UPDATE public."AccountSessions" SET "RevokedAt"=clock_timestamp()
                                WHERE "UserId"=target AND "RevokedAt" IS NULL;
                            END IF;
                        END IF;
                    ELSIF cmd IN ('block-tenant','restore-tenant') THEN
                        UPDATE public."Tenants" SET "State"=CASE WHEN cmd='block-tenant' THEN 'Closed' ELSE 'Active' END
                        WHERE "Id"=target AND "State"=CASE WHEN cmd='block-tenant' THEN 'Active' ELSE 'Closed' END
                          AND (cmd='block-tenant' OR (SELECT action FROM ef.audit WHERE resource=target
                              AND action IN ('block-tenant','restore-tenant') AND outcome='ok' ORDER BY at DESC LIMIT 1)='block-tenant');
                        IF FOUND THEN outcome_code := 'ok'; END IF;
                    ELSE
                        SELECT * INTO q FROM ef.bot_outbox WHERE id=target FOR UPDATE;
                        IF cmd='retry' AND q.status='Dead' AND q.payload IS NOT NULL
                            AND q.error_code IN ('retry','limited','failed','exhausted','unblocked')
                            AND (q.error_code<>'limited' OR q.due_at<=now())
                            AND NOT EXISTS(SELECT FROM ef.bot_outbox WHERE recipient=q.recipient AND error_code='blocked') THEN
                            UPDATE ef.bot_outbox SET status='Ready',attempts=0,due_at=now(),lease_hash=NULL,error_code=NULL WHERE id=target;
                            outcome_code := 'ok';
                        ELSIF cmd='release' AND q.status='Leased' AND q.lease_until<=clock_timestamp() THEN
                            UPDATE ef.bot_outbox SET status='Ready',lease_until=NULL,lease_hash=NULL WHERE id=target;
                            outcome_code := 'ok';
                        ELSIF cmd='unblock' AND q.status='Dead' AND q.error_code='blocked' THEN
                            UPDATE ef.bot_outbox SET error_code='unblocked',lease_hash=NULL
                                WHERE recipient=q.recipient AND status='Dead' AND error_code='blocked';
                            outcome_code := 'ok';
                        ELSIF cmd='purge-stale' AND q.status='Dead' AND q.error_code='stale' AND q.payload IS NOT NULL THEN
                            UPDATE ef.bot_outbox SET payload=NULL,lease_hash=NULL WHERE id=target;
                            outcome_code := 'ok';
                        END IF;
                    END IF;
                END IF;
                INSERT INTO ef.audit(resource,action,outcome,ticket) VALUES(target,cmd,outcome_code,ticket_no);
                RETURN jsonb_build_object('result',outcome_code,'trace',txid_current()::text);
            END $$;
            REVOKE ALL ON FUNCTION ef.ops(text,uuid,text) FROM PUBLIC;
            GRANT EXECUTE ON FUNCTION ef.ops(text,uuid,text) TO eduflow_operator;
            ALTER FUNCTION ef.ops(text,uuid,text) OWNER TO eduflow_ops_owner;
            REVOKE CREATE ON SCHEMA ef FROM eduflow_ops_owner;
            """);
        foreach (var table in new[] { "Tenants", "TenantMembers", "Tutors", "Students", "ScheduleTemplates", "Lessons", "InviteLinks" })
            migrationBuilder.Sql($"""
                CREATE TRIGGER audit_change AFTER INSERT OR UPDATE OR DELETE ON public."{table}"
                    FOR EACH ROW EXECUTE FUNCTION ef.audit_change()
                """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a coordinated backup and preserve the audit archive.");
}
