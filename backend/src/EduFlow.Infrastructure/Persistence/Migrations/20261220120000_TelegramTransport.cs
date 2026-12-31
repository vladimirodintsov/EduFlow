using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace EduFlow.Infrastructure.Persistence.Migrations;

// Function-only access. Neither transport table is an EF entity.
[DbContext(typeof(AppDbContext)), Migration("20261220120000_TelegramTransport")]
public sealed class TelegramTransport : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP FUNCTION ef.bot_claim(text);
            -- Single bot. Keep MVP u: keys across the upgrade.
            ALTER TABLE ef.bot_inbox ADD COLUMN ack text NOT NULL DEFAULT 'accepted'
                CHECK (ack IN ('accepted','rejected'));
            CREATE INDEX bot_received ON ef.bot_inbox(received) WHERE event_key LIKE 'n:%';
            CREATE TABLE ef.bot_outbox (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                tenant_id uuid REFERENCES public."Tenants"("Id"),
                inbox_key text REFERENCES ef.bot_inbox(event_key),
                event_key text UNIQUE NOT NULL,
                recipient bytea NOT NULL,
                payload jsonb,
                due_at timestamptz NOT NULL DEFAULT now(),
                status text NOT NULL DEFAULT 'Ready' CHECK (status IN ('Ready','Leased','Sent','Dead')),
                attempts int NOT NULL DEFAULT 0 CHECK (attempts BETWEEN 0 AND 8),
                lease_hash bytea, lease_until timestamptz, error_code text,
                CHECK ((status = 'Leased') = (lease_until IS NOT NULL)),
                CHECK (tenant_id IS NOT NULL OR inbox_key IS NOT NULL)
            );
            CREATE INDEX bot_due ON ef.bot_outbox(status, due_at);
            CREATE INDEX bot_expiry ON ef.bot_outbox(lease_until) WHERE status='Leased';
            CREATE INDEX bot_blocked ON ef.bot_outbox(recipient) WHERE error_code='blocked';
            REVOKE ALL ON ef.bot_outbox, ef.bot_inbox FROM PUBLIC, eduflow_runtime, eduflow_accounts;
            GRANT USAGE ON SCHEMA ef TO eduflow_bot;
            GRANT USAGE, CREATE ON SCHEMA ef TO eduflow_queue;
            GRANT SELECT, INSERT, DELETE ON ef.bot_inbox TO eduflow_queue;
            GRANT SELECT, INSERT, UPDATE ON ef.bot_outbox TO eduflow_queue;
            ALTER TABLE ef.bot_inbox ENABLE ROW LEVEL SECURITY;
            ALTER TABLE ef.bot_inbox FORCE ROW LEVEL SECURITY;
            CREATE POLICY inbox_service ON ef.bot_inbox TO eduflow_queue USING (true);
            ALTER TABLE ef.bot_outbox ENABLE ROW LEVEL SECURITY;
            ALTER TABLE ef.bot_outbox FORCE ROW LEVEL SECURITY;
            CREATE POLICY outbox_service ON ef.bot_outbox TO eduflow_queue USING (true);
            CREATE POLICY outbox_scope ON ef.bot_outbox FOR SELECT TO eduflow_runtime USING
                (tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid);
            GRANT SELECT(id,tenant_id,status,attempts,due_at) ON ef.bot_outbox TO eduflow_runtime;

            CREATE FUNCTION ef.bot_record(k text, result text) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            BEGIN
                IF session_user = 'eduflow_runtime' AND
                   (nullif(current_setting('app.tenant_id',true),'') IS NULL OR k NOT LIKE 'u:%') THEN
                    RAISE insufficient_privilege;
                END IF;
                IF k LIKE 'n:%' THEN
                    DELETE FROM ef.bot_inbox WHERE event_key LIKE 'n:%' AND received < now()-interval '3 minutes';
                END IF;
                INSERT INTO ef.bot_inbox(event_key,ack) VALUES(k,result) ON CONFLICT DO NOTHING;
                RETURN FOUND;
            END $$;
            CREATE FUNCTION ef.bot_ack(update_id bigint) RETURNS text
            LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
                SELECT ack FROM ef.bot_inbox WHERE event_key='u:' || update_id
            $$;

            CREATE FUNCTION ef.bot_enqueue(source_key text, event text, chat bigint, body jsonb) RETURNS void
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            DECLARE scope uuid := nullif(current_setting('app.tenant_id',true),'')::uuid;
            BEGIN
                IF (scope IS NULL) <> (session_user = 'eduflow_bot') THEN
                    RAISE insufficient_privilege;
                END IF;
                INSERT INTO ef.bot_outbox(tenant_id,inbox_key,event_key,recipient,payload)
                VALUES(scope,source_key,coalesce(scope::text,'global') || ':' || event,
                       sha256(convert_to(chat::text,'UTF8')),body)
                ON CONFLICT (event_key) DO NOTHING;
            END $$;

            CREATE FUNCTION ef.bot_take(token_hash bytea)
            RETURNS TABLE ("Id" uuid, "TenantId" uuid, "Body" text)
            LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            BEGIN
                RETURN QUERY
                WITH candidate AS (
                    SELECT q.id FROM ef.bot_outbox q
                    WHERE (q.status='Ready' AND q.due_at <= now())
                       OR (q.status='Leased' AND q.lease_until <= now())
                    ORDER BY q.due_at,q.id LIMIT 1 FOR UPDATE SKIP LOCKED
                ), picked AS (
                    SELECT c.id, CASE WHEN q.attempts >= 8 THEN 'exhausted'
                        WHEN EXISTS (SELECT FROM ef.bot_outbox b WHERE b.recipient=q.recipient
                            AND b.error_code='blocked') THEN 'blocked' END AS stop
                    FROM candidate c JOIN ef.bot_outbox q USING(id)
                )
                UPDATE ef.bot_outbox q SET
                    status=CASE WHEN p.stop IS NULL THEN 'Leased' ELSE 'Dead' END,
                    attempts=q.attempts + (p.stop IS NULL)::int,
                    lease_hash=token_hash,
                    lease_until=CASE WHEN p.stop IS NULL THEN now()+interval '60 seconds' END,
                    error_code=p.stop
                FROM picked p WHERE q.id=p.id
                RETURNING q.id,q.tenant_id,CASE WHEN p.stop IS NULL THEN q.payload::text END;
            END $$;

            CREATE FUNCTION ef.bot_finish(task uuid, token_hash bytea, outcome text, delay_seconds int)
            RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            DECLARE q ef.bot_outbox;
            BEGIN
                SELECT * INTO q FROM ef.bot_outbox WHERE id=task AND lease_hash=token_hash FOR UPDATE;
                IF NOT FOUND THEN RETURN false; END IF;
                IF q.status <> 'Leased' THEN
                    RETURN coalesce(q.error_code,'sent')=outcome;
                END IF;
                IF q.lease_until <= clock_timestamp() THEN RETURN false; END IF;
                UPDATE ef.bot_outbox SET
                    status=CASE WHEN outcome='sent' THEN 'Sent'
                        WHEN outcome IN ('retry','limited') AND attempts<8 THEN 'Ready' ELSE 'Dead' END,
                    due_at=now()+make_interval(secs=>CASE WHEN outcome='limited' THEN delay_seconds
                        ELSE ceil(power(2,attempts)+random()*power(2,attempts))::int END),
                    lease_until=NULL, error_code=nullif(outcome,'sent'),
                    payload=CASE WHEN outcome='sent' THEN NULL ELSE payload END
                WHERE id=task;
                RETURN true;
            END $$;
            """);
        foreach (var (function, roles) in new[] {
            ("bot_record(text,text)", "eduflow_runtime, eduflow_bot"),
            ("bot_enqueue(text,text,bigint,jsonb)", "eduflow_runtime, eduflow_bot"),
            ("bot_ack(bigint)", "eduflow_bot"),
            ("bot_take(bytea)", "eduflow_bot"),
            ("bot_finish(uuid,bytea,text,int)", "eduflow_bot") })
            migrationBuilder.Sql($"""
                REVOKE ALL ON FUNCTION ef.{function} FROM PUBLIC;
                GRANT EXECUTE ON FUNCTION ef.{function} TO {roles};
                ALTER FUNCTION ef.{function} OWNER TO eduflow_queue;
                """);
        migrationBuilder.Sql("REVOKE CREATE ON SCHEMA ef FROM eduflow_queue");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a coordinated backup to preserve pending deliveries.");
}
