using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

var socket = args[0];
if (!Path.IsPathRooted(socket) || !File.Exists(Path.Combine(socket, "db", "postmaster.pid")))
    throw new ArgumentException("Expected temporary check.sh cluster");

async Task<NpgsqlConnection> Connect(string database, string user = "ef")
{
    var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
        { Pooling = false, Host = socket, Database = database, Username = user }.ConnectionString);
    await connection.OpenAsync();
    return connection;
}

await using var admin = await Connect("postgres");
async Task<object?> Sql(string sql, NpgsqlConnection? connection = null)
{
    await using var command = new NpgsqlCommand(sql, connection ?? admin);
    return await command.ExecuteScalarAsync();
}

if (args[1] == "prepare")
{
    await Sql("CREATE DATABASE eduflow_a2");
    await using var fresh = await Connect("eduflow_a2");
    await Sql(File.ReadAllText("scripts/db/bootstrap.sql"), fresh);
    await fresh.CloseAsync();
    foreach (var database in new[] { "upgrade", "unmapped", "a4upgrade", "a5upgrade", "a6iso" })
    {
        await Sql($"CREATE DATABASE {database} TEMPLATE eduflow_a2");
        await using var connection = await Connect(database, "eduflow_migrator");
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseOptions.Configure(options, connection.ConnectionString);
        await using var db = new AppDbContext(options.Options);
        var baseline = database switch
        {
            "a4upgrade" => "ArchiveGuards",
            "a5upgrade" => "AccountsIdentity",
            "a6iso" => "TelegramOidcCredentials",
            _ => "InitialCreate"
        };
        await db.GetService<IMigrator>().MigrateAsync(baseline);
        if (database == "a5upgrade")
        {
            var user = new User
            {
                Id = TelegramChecks.A4UserId, Email = TelegramChecks.A4Email,
                NormalizedEmail = TelegramChecks.A4Email.ToUpperInvariant(), EmailConfirmed = true,
                SecurityStamp = AccountSecret.Generate(), State = AccountState.Active
            };
            user.PasswordHash = new PasswordHasher<User>().HashPassword(user, TelegramChecks.Password);
            var now = DateTimeOffset.UtcNow;
            db.Users.Add(user);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "AccountSessions"
                    ("Id", "UserId", "TokenHash", "SecurityStamp", "Device", "StartedAt", "LastSeenAt", "ExpiresAt")
                VALUES ({Guid.NewGuid()}, {user.Id}, {AccountSecret.Hash(TelegramChecks.A4Session)}, {user.SecurityStamp},
                    'A4 session', {now}, {now}, {now.AddDays(1)})
                """);
            var tenant = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Tenants" ("Id", "Name", "State", "ProvisionedForUserId")
                    VALUES ({tenant}, 'A5 workspace', 'Draft', {user.Id});
                INSERT INTO "TenantMembers" ("Id", "TenantId", "UserId", "Role", "State")
                    VALUES ({Guid.NewGuid()}, {tenant}, {user.Id}, 'Owner', 'Active');
                UPDATE "Tenants" SET "State" = 'Active' WHERE "Id" = {tenant};
                """);
        }
        if (database == "a4upgrade")
            await Sql("""INSERT INTO "Users" ("Id") VALUES ('10000000-0000-4000-8000-000000000001')""", connection);
        if (database == "unmapped")
            await Sql("""
                INSERT INTO "Tutors" ("Id","Name","BotApiToken","CreatedAt")
                VALUES (gen_random_uuid(), 'unmapped', '', now())
                """, connection);
    }
    await Sql("CREATE DATABASE legacy");
    await using var legacy = await Connect("legacy");
    await Sql("GRANT CREATE ON SCHEMA public TO eduflow_migrator", legacy);
    await Sql("""CREATE TABLE "Tutors" (id int primary key); INSERT INTO "Tutors" VALUES (42)""", legacy);
    await RejectDdl(legacy);
    return;
}

if (args[1] is "smoke-seed" or "smoke-job")
{
    await using var fixture = await Connect("eduflow_a2");
    if (args[1] == "smoke-seed")
        await SmokeChecks.SeedAsync(fixture);
    else
    {
        await using var domain = await Connect("eduflow_a2", "eduflow_runtime");
        await using var identity = await Connect("eduflow_a2", "eduflow_accounts");
        await SmokeChecks.RunAsync(domain.ConnectionString, identity.ConnectionString, fixture);
    }
    return;
}

if (args[1] == "snapshot")
{
    await using var fixture = await Connect("a6iso");
    foreach (var table in new[] { "ef.audit", "ef.bot_inbox", "ef.bot_outbox", "\"Students\"", "\"AccountSessions\"" })
    {
        var digest = await Sql($"SELECT count(*) || ':' || md5(string_agg(to_jsonb(t)::text, ',' ORDER BY to_jsonb(t)::text)) FROM {table} t", fixture);
        Console.WriteLine(digest ?? throw new Exception("Missing snapshot"));
    }
    await using var restoredRuntime = await Connect("a6iso", "eduflow_runtime");
    if (await Sql("""SELECT count(*) FROM "Students" """, restoredRuntime) is not 0L)
        throw new Exception("Restore RLS check failed");
    return;
}

if (args[1] == "tenant")
{
    await using var fixture = await Connect("a6iso");
    await new TenantChecks(fixture).RunAsync();
    return;
}

if (args[1] == "foundation")
{
    await using var upgrade = await Connect("upgrade", "eduflow_runtime");
    await FoundationChecks.Run(upgrade);
    return;
}

if (args[1] == "accounts")
{
    await using var connection = await Connect("a4upgrade");
    if (await Sql("""
        SELECT count(*) = 1 FROM "Users"
        WHERE "Id" = '10000000-0000-4000-8000-000000000001' AND "Email" IS NULL
          AND NOT "EmailConfirmed" AND "PasswordHash" IS NULL AND "State" = 'Pending'
        """, connection) is not true)
        throw new Exception("A4 upgrade changed the existing A3 account");
    await AccountChecks.RunAsync(connection);
    return;
}

if (args[1] == "telegram")
{
    await using var connection = await Connect("a5upgrade");
    if (await Sql("""
        SELECT count(*) = 1 FROM "Tenants" t JOIN "Tutors" p ON p."TenantId" = t."Id"
        JOIN "TenantMembers" m ON m."Id" = p."Id"
        WHERE t."Name" = 'A5 workspace' AND m."Role" = 'Owner'
        """, connection) is not true)
        throw new Exception("A6 did not preserve the A5 workspace and backfill its profile");
    await TelegramChecks.RunAsync(connection);
    return;
}

await using var old = await Connect("legacy");
if (await Sql("""
    SELECT (SELECT array_agg(id) FROM "Tutors") = ARRAY[42]
       AND (SELECT count(*) FROM pg_tables WHERE schemaname IN ('public','ef')) = 1
    """, old) is not true)
    throw new Exception("Legacy schema or data changed");

await using var runtime = await Connect("eduflow_a2", "eduflow_runtime");
if (await Sql("""
    SELECT (SELECT count(*) FROM ef."__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_InitialCreate') = 1
       AND (SELECT count(*) FROM ef."__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_MultiTenantFoundation') = 1
       AND (SELECT count(*) FROM ef."__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_ArchiveGuards') = 1
       AND (SELECT count(*) FROM ef."__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_AccountsIdentity') = 1
       AND (SELECT count(*) FROM ef."__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_TelegramOidcCredentials') = 1
       AND (SELECT count(*) FROM ef."__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_TenantIsolation') = 1
       AND NOT pg_has_role(current_user, 'eduflow_migrator', 'MEMBER')
       AND NOT has_database_privilege(current_database(), 'CREATE,TEMP')
       AND NOT EXISTS (SELECT FROM pg_namespace WHERE has_schema_privilege(oid, 'CREATE'))
       AND NOT EXISTS (SELECT FROM pg_tables WHERE tableowner = current_user)
    """, runtime) is not true)
    throw new Exception("Invalid history or runtime privileges");

foreach (var statement in new[] {
    "CREATE TABLE public.forbidden (id int)",
    """ALTER TABLE "Tutors" ADD forbidden int""",
    """DELETE FROM ef."__EFMigrationsHistory" WHERE false"""
})
{
    try
    {
        await Sql(statement, runtime);
        throw new Exception($"Runtime allowed: {statement}");
    }
    catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege) { }
}

await using var unmapped = await Connect("unmapped", "eduflow_runtime");
if (await Sql("""
    SELECT (SELECT count(*) FROM ef."__EFMigrationsHistory") = 1
       AND (SELECT "Name" FROM "Tutors") = 'unmapped'
       AND to_regclass('public."Tenants"') IS NULL
    """, unmapped) is not true)
    throw new Exception("Unmapped A2 database changed");

await using var owner = await Connect("eduflow_a2");
await RejectDdl(owner);
Console.WriteLine("Migration history, legacy data and runtime privileges verified.");

Task RejectDdl(NpgsqlConnection connection) => Sql("""
    CREATE FUNCTION forbid_ddl() RETURNS event_trigger LANGUAGE plpgsql AS $$
    BEGIN RAISE EXCEPTION 'Unexpected DDL after migration'; END $$;
    CREATE EVENT TRIGGER forbid_ddl ON ddl_command_start EXECUTE FUNCTION forbid_ddl();
    """, connection);
