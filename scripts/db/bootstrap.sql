-- Run once as administrator in a fresh, dedicated PostgreSQL 16 cluster.
CREATE ROLE eduflow_migrator LOGIN;
CREATE ROLE eduflow_runtime LOGIN NOINHERIT;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
DO $$
BEGIN
    EXECUTE format('REVOKE CREATE, TEMPORARY ON DATABASE %I FROM PUBLIC', current_database());
END $$;
GRANT USAGE, CREATE ON SCHEMA public TO eduflow_migrator;
GRANT USAGE ON SCHEMA public TO eduflow_runtime;
CREATE SCHEMA ef AUTHORIZATION eduflow_migrator;
GRANT USAGE ON SCHEMA ef TO eduflow_runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE eduflow_migrator IN SCHEMA ef
    GRANT SELECT ON TABLES TO eduflow_runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE eduflow_migrator IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO eduflow_runtime;
ALTER DEFAULT PRIVILEGES FOR ROLE eduflow_migrator IN SCHEMA public
    GRANT USAGE ON SEQUENCES TO eduflow_runtime;

-- A6 uses a separate login for global identity and workspace discovery.
CREATE ROLE eduflow_accounts LOGIN NOINHERIT;
GRANT USAGE ON SCHEMA public TO eduflow_accounts;
CREATE ROLE eduflow_workspace NOLOGIN NOINHERIT;
GRANT eduflow_workspace TO eduflow_migrator WITH INHERIT FALSE;
GRANT USAGE ON SCHEMA public TO eduflow_workspace;

-- T0: also provision these roles before upgrading an existing MVP database.
CREATE ROLE eduflow_queue NOLOGIN NOINHERIT;
GRANT eduflow_queue TO eduflow_migrator WITH INHERIT FALSE;
CREATE ROLE eduflow_bot LOGIN NOINHERIT;
CREATE ROLE eduflow_bot_job LOGIN NOINHERIT;

-- A8. Grant operator temporarily to individual logins only.
CREATE ROLE eduflow_ops_owner NOLOGIN NOINHERIT;
GRANT eduflow_ops_owner TO eduflow_migrator WITH INHERIT FALSE;
CREATE ROLE eduflow_operator NOLOGIN;
