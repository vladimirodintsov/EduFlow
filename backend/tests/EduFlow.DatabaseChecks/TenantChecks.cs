using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EduFlow.Api.Accounts;
using EduFlow.Application.Interfaces;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal sealed partial class TenantChecks(NpgsqlConnection admin)
{
    private const string Password = "synthetic isolation purple moon";
    private const string VersionHeader = "X-Workspace-Version";
    private const string Students = "/api/v1/students";
    private const string Workspace = "/api/v1/session/workspace";
    private static readonly Uri Origin = new("https://isolation.example");
    private static readonly string[] ScopedTables =
        ["Tenants", "TenantMembers", "Tutors", "Students", "ScheduleTemplates", "Lessons", "InviteLinks"];
    private int passed;

    private sealed record Fixture(Guid User, Guid Tenant, Guid Member, Guid Student, Guid Slot, Guid Lesson);
    private sealed record Profile(Guid UserId, long WorkspaceVersion, WorkspaceMembership[] Memberships,
        Guid? ActiveMembershipId);
    private sealed record Selection(long WorkspaceVersion);

    private string Connection(string role, bool pool = false) => new NpgsqlConnectionStringBuilder(admin.ConnectionString)
        { Username = role, Pooling = pool, MaxPoolSize = 1 }.ConnectionString;

    internal async Task RunAsync()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", Connection("eduflow_runtime"));
        Environment.SetEnvironmentVariable("ConnectionStrings__Accounts", Connection("eduflow_accounts"));
        Environment.SetEnvironmentVariable("Accounts__PublicOrigin", Origin.ToString());
        var keyFile = Path.Combine(admin.Host!, "bot.key");
        await File.WriteAllTextAsync(keyFile, BotKey);
        Environment.SetEnvironmentVariable("Bot__KeyFile", keyFile);
        Environment.SetEnvironmentVariable("ConnectionStrings__Bot", Connection("eduflow_bot"));
        Environment.SetEnvironmentVariable("ConnectionStrings__BotJob", Connection("eduflow_bot_job"));
        Environment.SetEnvironmentVariable("Bot__Username", "eduflow_demo_bot");
        using var baseFactory = new WebApplicationFactory<AccountsController>();
        using var factory = baseFactory.WithWebHostBuilder(host =>
            host.UseContentRoot(Path.GetFullPath("backend/src/EduFlow.Api")).UseEnvironment("Production"));
        using var first = NewClient();
        using var second = NewClient();
        using var anonymous = NewClient();
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
        {
            var path = method == HttpMethod.Put || method == HttpMethod.Delete
                ? $"{Students}/{Guid.NewGuid()}" : Students;
            await Expect(anonymous, method, path, HttpStatusCode.Unauthorized);
        }
        anonymous.DefaultRequestHeaders.Add("X-Admin-Token", "synthetic-old-admin");
        anonymous.DefaultRequestHeaders.Add("X-Bot-Token", "synthetic-old-bot");
        await Expect(anonymous, HttpMethod.Get, Students, HttpStatusCode.Unauthorized);
        await Expect(anonymous, HttpMethod.Get, "/api/students", HttpStatusCode.NotFound);
        await Expect(anonymous, HttpMethod.Post, "/api/bot/resolve-invite", HttpStatusCode.NotFound, new { });

        var a = await CreateFixture(first, "a");
        var b = await CreateFixture(second, "b");
        await SqlIs(admin, $"""SELECT count(*) = 2 FROM "Tenants" WHERE "Id" IN ('{a.Tenant}', '{b.Tenant}')""",
            "independent tenants");

        foreach (var (browser, own, foreign) in new[] { (first, a, b), (second, b, a) })
        {
            var rows = await Read<JsonElement[]>(browser, Students);
            Check(rows.Length == 1 && rows[0].GetProperty("id").GetGuid() == own.Student, "scoped student list");
            var altered = new { name = "injected" };
            foreach (var id in new[] { foreign.Student, Guid.NewGuid() })
            {
                await Expect(browser, HttpMethod.Get, $"{Students}/{id}", HttpStatusCode.NotFound);
                await Expect(browser, HttpMethod.Put, $"{Students}/{id}", HttpStatusCode.NotFound, altered);
                await Expect(browser, HttpMethod.Delete, $"{Students}/{id}", HttpStatusCode.NotFound);
                await Expect(browser, HttpMethod.Post, "/api/v1/lessons", HttpStatusCode.NotFound, Lesson(id));
            }
            await Expect(browser, HttpMethod.Post, Students, HttpStatusCode.BadRequest,
                new { name = "injected", contact = "", lessonPrice = 1, tenantId = foreign.Tenant });
            await Expect(browser, HttpMethod.Post, Students, HttpStatusCode.BadRequest,
                new { name = "injected", contact = "", lessonPrice = 1, tutorId = foreign.Member });
            await Expect(browser, HttpMethod.Put, $"{Students}/{own.Student}", HttpStatusCode.BadRequest,
                new { name = "injected", tenantId = foreign.Tenant });
            await Expect(browser, HttpMethod.Delete, $"/api/v1/slots/{foreign.Slot}", HttpStatusCode.NotFound);
            await Expect(browser, HttpMethod.Put, $"/api/v1/lessons/{foreign.Lesson}", HttpStatusCode.NotFound,
                new { date = Tomorrow, startTime = "09:30" });
            await Expect(browser, HttpMethod.Put, $"/api/v1/lessons/{foreign.Lesson}/complete", HttpStatusCode.NotFound);
            await Expect(browser, HttpMethod.Put, $"/api/v1/lessons/{foreign.Lesson}/cancel", HttpStatusCode.NotFound);
            await Expect(browser, HttpMethod.Put, $"/api/v1/requests/{foreign.Lesson}?approve=true", HttpStatusCode.NotFound);
            await Expect(browser, HttpMethod.Post, Workspace, HttpStatusCode.NotFound, new { membershipId = foreign.Member });
            await Expect(browser, HttpMethod.Post, Workspace, HttpStatusCode.BadRequest,
                new { membershipId = own.Member, tenantId = foreign.Tenant });
            var lessonList = await Read<JsonElement[]>(browser, $"/api/v1/lessons?from={Tomorrow}");
            Check(lessonList.Length == 1 && lessonList[0].GetProperty("id").GetGuid() == own.Lesson, "scoped lessons");
            await Expect(browser, HttpMethod.Get, "/api/bot/reminders", HttpStatusCode.NotFound);
            await Expect(browser, HttpMethod.Post, $"{Students}/{own.Student}/invite", HttpStatusCode.NotFound, new { });
            using var noCsrf = await browser.PutAsJsonAsync($"{Students}/{own.Student}", altered);
            Check(noCsrf.StatusCode == HttpStatusCode.BadRequest, "PUT requires CSRF");
            using var deleteWithoutCsrf = await browser.DeleteAsync($"{Students}/{own.Student}");
            Check(deleteWithoutCsrf.StatusCode == HttpStatusCode.BadRequest, "DELETE requires CSRF");
        }

        await SqlIs(admin, $"""
            SELECT count(*) = 2 FROM "Students" WHERE "Id" IN ('{a.Student}', '{b.Student}')
                AND "Name" = 'ISO student' AND "ArchivedAt" IS NULL
            """, "foreign denials leave both tenants unchanged");
        Console.WriteLine($"A6 HTTP isolation: {passed} assertions so far.");

        await CheckSqlAsync(a, b);
        await CheckEfAsync(a, b);
        await BotChecks(first, second, anonymous, a, b);

        var alternateTenant = Guid.NewGuid();
        var alternateMember = Guid.NewGuid();
        await SeedWorkspace(a.User, alternateTenant, alternateMember);
        var me = await Read<Profile>(first, "/api/v1/me");
        Check(me.Memberships.Select(m => m.MembershipId).ToHashSet().SetEquals([a.Member, alternateMember]),
            "only own active memberships listed");
        var version = me.WorkspaceVersion;
        await Select(first, alternateMember, version);
        Check((await Read<JsonElement[]>(first, Students)).Length == 0, "switch clears old workspace data");
        await Expect(first, HttpMethod.Get, Students, HttpStatusCode.Conflict, version: version);
        await Expect(first, HttpMethod.Post, Students, HttpStatusCode.Conflict,
            new { name = "stale", contact = "", lessonPrice = 1 }, version);
        await Expect(first, HttpMethod.Post, Workspace, HttpStatusCode.Conflict, new { membershipId = a.Member }, version);
        await Expect(first, HttpMethod.Get, $"{Students}/{a.Student}", HttpStatusCode.NotFound);
        await Select(first, a.Member, version + 1);
        await Expect(first, HttpMethod.Get, $"{Students}/{a.Student}", HttpStatusCode.OK);

        var contenders = await Task.WhenAll(
            Send(first, HttpMethod.Post, Workspace, new { membershipId = a.Member }, version + 2),
            Send(first, HttpMethod.Post, Workspace, new { membershipId = a.Member }, version + 2));
        Check(contenders.Count(r => r.StatusCode == HttpStatusCode.OK) == 1 &&
            contenders.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1, "concurrent workspace selection");
        foreach (var response in contenders)
            response.Dispose();
        var current = await Read<Profile>(first, "/api/v1/me");
        Check(current.WorkspaceVersion == version + 3 && current.ActiveMembershipId == a.Member,
            "selection transaction publishes exactly one new version");
        first.DefaultRequestHeaders.Remove(VersionHeader);
        first.DefaultRequestHeaders.Add(VersionHeader, current.WorkspaceVersion.ToString());

        await Execute(admin, $"""UPDATE "Tenants" SET "State" = 'Closed' WHERE "Id" = '{a.Tenant}'""");
        await Expect(first, HttpMethod.Get, Students, HttpStatusCode.NotFound);
        await Expect(first, HttpMethod.Post, Students, HttpStatusCode.NotFound, new { name = "closed", contact = "", lessonPrice = 1 });
        await Expect(first, HttpMethod.Post, Workspace, HttpStatusCode.NotFound, new { membershipId = a.Member });
        await JobDenied(a, WorkspaceResult.Unavailable, "closed workspace job");
        await Execute(admin, $"""UPDATE "TenantMembers" SET "State" = 'Revoked' WHERE "Id" = '{a.Member}'""");
        await Expect(first, HttpMethod.Get, Students, HttpStatusCode.NotFound);
        Check((await Read<Profile>(first, "/api/v1/me")).ActiveMembershipId is null, "invalid selection hidden");
        await Expect(first, HttpMethod.Delete, $"{Students}/{a.Student}", HttpStatusCode.NotFound);
        await JobDenied(a, WorkspaceResult.Unavailable, "revoked membership job");
        await Select(first, alternateMember, current.WorkspaceVersion);
        await Expect(first, HttpMethod.Get, Students, HttpStatusCode.OK);
        await Expect(second, HttpMethod.Get, $"{Students}/{b.Student}", HttpStatusCode.OK);
        await Expect(first, HttpMethod.Post, "/api/v1/auth/logout", HttpStatusCode.NoContent, new { });
        await Expect(first, HttpMethod.Get, Students, HttpStatusCode.Unauthorized);
        await OperationsChecks(b, second);
        Console.WriteLine($"A6 tenant isolation checks passed. Assertions: {passed}.");

        HttpClient NewClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = Origin, AllowAutoRedirect = false });
    }

    private async Task<Fixture> CreateFixture(HttpClient browser, string name)
    {
        var email = $"isolation-{name}@example.test";
        var user = new User { Id = Guid.NewGuid(), Email = email };
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO "Users" ("Id", "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash", "SecurityStamp", "State")
                VALUES (@id, @email, @normalized, true, @hash, @stamp, 'Active')
            """, admin);
        cmd.Parameters.AddWithValue("id", user.Id);
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("normalized", email.ToUpperInvariant());
        cmd.Parameters.AddWithValue("hash", new PasswordHasher<User>().HashPassword(user, Password));
        cmd.Parameters.AddWithValue("stamp", AccountSecret.Generate());
        await cmd.ExecuteNonQueryAsync();

        await Expect(browser, HttpMethod.Post, "/api/v1/auth/login", HttpStatusCode.NoContent, new { email, password = Password });
        await Expect(browser, HttpMethod.Get, Students, HttpStatusCode.BadRequest);
        await Expect(browser, HttpMethod.Get, Students, HttpStatusCode.NotFound, version: 0);
        await Expect(browser, HttpMethod.Post, "/api/v1/workspaces/become-teacher", HttpStatusCode.OK, new { name });
        var profile = await Read<Profile>(browser, "/api/v1/me");
        var membership = profile.Memberships.Single();
        Check(profile.UserId == user.Id && profile.ActiveMembershipId is null, "session initially has no workspace");
        await Select(browser, membership.MembershipId, profile.WorkspaceVersion);

        var student = await Create(browser, Students, new { name = "ISO student", contact = "", lessonPrice = 10 });
        var slot = await Create(browser, "/api/v1/slots", new { dayOfWeek = 2, startTime = "11:00", durationMinutes = 30 });
        var lesson = await Create(browser, "/api/v1/lessons", Lesson(student));
        await Execute(admin, $"""
            INSERT INTO "InviteLinks" ("Id", "TenantId", "TutorId", "StudentId", "Code", "ExpiresAt", "Used")
            VALUES (gen_random_uuid(), '{membership.TenantId}', '{membership.MembershipId}', '{student}', '{name}',
                now() + interval '1 day', false)
            """);
        return new(user.Id, membership.TenantId, membership.MembershipId, student, slot, lesson);
    }

    private static string Tomorrow => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)).ToString("yyyy-MM-dd");

    private static object Lesson(Guid student) => new
        { studentId = student, date = Tomorrow, startTime = "09:00", durationMinutes = 30, recurrence = 0 };

    private async Task SeedWorkspace(Guid user, Guid tenant, Guid member) =>
        await Execute(admin, $"""
            INSERT INTO "Tenants" ("Id", "Name", "State") VALUES ('{tenant}', 'ISO alternate', 'Draft');
            INSERT INTO "TenantMembers" ("Id", "TenantId", "UserId", "Role", "State")
                VALUES ('{member}', '{tenant}', '{user}', 'Owner', 'Active');
            INSERT INTO "Tutors" ("Id", "TenantId", "Name") VALUES ('{member}', '{tenant}', 'ISO alternate');
            UPDATE "Tenants" SET "State" = 'Active' WHERE "Id" = '{tenant}';
            """);

    private async Task Select(HttpClient client, Guid member, long version)
    {
        using var response = await Send(client, HttpMethod.Post, Workspace, new { membershipId = member }, version);
        Check(response.StatusCode == HttpStatusCode.OK, $"select workspace ({response.StatusCode})");
        var selected = (await response.Content.ReadFromJsonAsync<Selection>())!;
        Check(selected.WorkspaceVersion == version + 1, "selection increments session version");
        client.DefaultRequestHeaders.Remove(VersionHeader);
        client.DefaultRequestHeaders.Add(VersionHeader, selected.WorkspaceVersion.ToString());
    }

    private async Task<Guid> Create(HttpClient client, string path, object body)
    {
        using var response = await Send(client, HttpMethod.Post, path, body);
        Check(response.StatusCode == HttpStatusCode.OK, $"create {path}: {response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<T> Read<T>(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Check(response.StatusCode == HttpStatusCode.OK, $"read {path}: {response.StatusCode}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task Expect(HttpClient client, HttpMethod method, string path, HttpStatusCode expected,
        object? data = null, long? version = null)
    {
        using var response = await Send(client, method, path, data, version);
        Check(response.StatusCode == expected, $"{method} {path}: expected {expected}, received {response.StatusCode}");
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path,
        object? data, long? version = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (version.HasValue)
            request.Headers.Add(VersionHeader, version.Value.ToString());
        if (method != HttpMethod.Get)
        {
            var csrf = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/csrf");
            request.Headers.Add("X-CSRF-Token", csrf.GetProperty("token").GetString());
            request.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
        }
        if (data is not null)
            request.Content = JsonContent.Create(data);
        return await client.SendAsync(request);
    }

    private void Check(bool success, string description)
    {
        if (!success)
            throw new InvalidOperationException($"A6 ISO failed: {description}");
        passed++;
    }

    private async Task SqlIs(NpgsqlConnection connection, string sql, string description, NpgsqlTransaction? tx = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        Check(await command.ExecuteScalarAsync() is true, description);
    }

    private static async Task<int> Execute(NpgsqlConnection connection, string sql, NpgsqlTransaction? tx = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        return await command.ExecuteNonQueryAsync();
    }

    private async Task Denied(NpgsqlConnection connection, string sql, string description, NpgsqlTransaction? tx = null)
    {
        try
        {
            await Execute(connection, sql, tx);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            Check(true, description);
            return;
        }
        Check(false, description);
    }

    private static Task SetScope(NpgsqlConnection connection, NpgsqlTransaction tx, Guid tenant) =>
        SetScope(connection, tx, tenant.ToString());

    private static async Task SetScope(NpgsqlConnection connection, NpgsqlTransaction tx, string tenant)
    {
        await using var command = new NpgsqlCommand("SELECT pg_catalog.set_config('app.tenant_id', @tenant, true)", connection, tx);
        command.Parameters.AddWithValue("tenant", tenant);
        await command.ExecuteNonQueryAsync();
    }

    private AppDbContext Domain(string role)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseOptions.Configure(options, Connection(role));
        return new AppDbContext(options.Options);
    }

    private AccountsDbContext Identity()
    {
        var options = new DbContextOptionsBuilder<AccountsDbContext>();
        DatabaseOptions.Configure(options, Connection("eduflow_accounts"));
        return new AccountsDbContext(options.Options);
    }

    private async Task JobDenied(Fixture fixture, WorkspaceResult expected, string description)
    {
        await using var db = Domain("eduflow_runtime");
        await using var identity = Identity();
        var run = new TenantOperation(db, identity, new AccountSessions(identity, TimeProvider.System));
        var result = await run.RunJobAsync(new(fixture.Tenant, fixture.User, fixture.Member, "A6"),
            () => throw new Exception("Denied job executed"), CancellationToken.None);
        Check(result == expected, description);
    }

    private async Task CheckSqlAsync(Fixture a, Fixture b)
    {
        var start = passed;
        await using var runtime = new NpgsqlConnection(Connection("eduflow_runtime", pool: true));
        await runtime.OpenAsync();
        var backendPid = runtime.ProcessID;
        await using var identity = new NpgsqlConnection(Connection("eduflow_accounts"));
        await identity.OpenAsync();

        await SqlIs(runtime, """
            SELECT NOT rolsuper AND NOT rolbypassrls AND NOT rolinherit AND NOT rolcreaterole
                AND NOT EXISTS (SELECT FROM pg_auth_members WHERE member = r.oid)
            FROM pg_roles r WHERE rolname = current_user
            """, "runtime has no RLS bypass and no elevated role memberships");
        foreach (var table in ScopedTables)
        {
            await SqlIs(runtime, $"""
                SELECT relrowsecurity AND relforcerowsecurity AND NOT pg_has_role(relowner, 'MEMBER')
                FROM pg_class WHERE oid = '"{table}"'::regclass
                """, $"{table}: enabled, forced, runtime is not owner");
            await SqlIs(runtime, $"""SELECT count(*) = 0 FROM "{table}" """, $"{table}: empty scope");
            await Denied(identity, $"""SELECT * FROM "{table}" """, $"{table}: Accounts cannot read tenant tables");
            await Denied(runtime, $"""DELETE FROM "{table}" """, $"{table}: physical delete blocked by A3 ACL");
        }

        foreach (var table in new[] { "Users", "AccountSessions", "AccountChallenges", "AccountAudits",
            "CredentialChallenges", "TelegramLogins" })
        {
            await Denied(runtime, $"""SELECT * FROM "{table}" """, $"{table}: runtime cannot read global credentials");
            await Denied(runtime, $"""INSERT INTO "{table}" DEFAULT VALUES""", $"{table}: runtime cannot write global credentials");
        }
        await Denied(runtime, $"SELECT * FROM ef.list_workspaces('{a.User}')", "runtime cannot discover workspaces");
        await Denied(runtime, $"SELECT * FROM ef.provision_workspace('{a.User}', 'injected')",
            "runtime cannot provision a workspace");
        await SqlIs(runtime, $"""SELECT count(*) = 0 FROM ef.lock_workspace('{a.User}', '{b.Member}')""",
            "workspace resolver checks the user/member pair");

        foreach (var (own, foreign) in new[] { (a, b), (b, a) })
        {
            await using (var tx = await runtime.BeginTransactionAsync())
            {
                await SetScope(runtime, tx, own.Tenant);
                foreach (var table in ScopedTables)
                {
                    var column = table == "Tenants" ? "Id" : "TenantId";
                    await SqlIs(runtime, $"""
                        SELECT count(*) = 1 AND bool_and("{column}" = '{own.Tenant}') FROM "{table}"
                        """, $"{table}: only selected tenant visible", tx);
                }

                Check(await Execute(runtime, $"""
                    UPDATE "Students" SET "Name" = 'spoofed' WHERE "Id" = '{foreign.Student}'
                    """, tx) == 0, "direct UPDATE foreign student is invisible");
                Check(await Execute(runtime, $"""
                    UPDATE "Students" SET "Name" = 'in-scope' WHERE "Id" = '{own.Student}'
                    """, tx) == 1, "direct UPDATE own student is permitted");
                await tx.RollbackAsync();
            }
            await runtime.CloseAsync();
            await runtime.OpenAsync();
            Check(runtime.ProcessID == backendPid, "same pooled physical PostgreSQL connection");
            await SqlIs(runtime, """SELECT count(*) = 0 FROM "Students" """, "no tenant after rollback and pool reuse");

            await using (var tx = await runtime.BeginTransactionAsync())
            {
                await SetScope(runtime, tx, own.Tenant);
                await Denied(runtime, InsertStudent(foreign), "WITH CHECK denies foreign INSERT", tx);
                await tx.RollbackAsync();
            }
            await using (var tx = await runtime.BeginTransactionAsync())
            {
                await SetScope(runtime, tx, own.Tenant);
                await Denied(runtime, $"""
                    UPDATE "Students" SET "TenantId" = '{foreign.Tenant}', "TutorId" = '{foreign.Member}'
                        WHERE "Id" = '{own.Student}'
                    """, "WITH CHECK denies moving a row to a different tenant", tx);
                await tx.RollbackAsync();
            }
            await using (var tx = await runtime.BeginTransactionAsync())
            {
                await SetScope(runtime, tx, own.Tenant);
                Check(await Execute(runtime, InsertStudent(own), tx) == 1, "direct INSERT in verified tenant");
                await tx.RollbackAsync();
            }
        }

        await using (var empty = await runtime.BeginTransactionAsync())
        {
            await SetScope(runtime, empty, "");
            Check(await Execute(runtime, """UPDATE "Students" SET "Name" = 'no context'""", empty) == 0,
                "UPDATE with empty context targets zero rows");
            await Denied(runtime, InsertStudent(a), "INSERT with empty context denied", empty);
            await empty.RollbackAsync();
        }
        await using (var missing = await runtime.BeginTransactionAsync())
        {
            await Denied(runtime, InsertStudent(a), "INSERT without set_config denied", missing);
            await missing.RollbackAsync();
        }

        await using (var attemptedBypass = await runtime.BeginTransactionAsync())
        {
            await SetScope(runtime, attemptedBypass, a.Tenant);
            await Execute(runtime, "SET LOCAL row_security = off", attemptedBypass);
            await Denied(runtime, """SELECT * FROM "Students" """, "runtime cannot opt out of RLS", attemptedBypass);
            await attemptedBypass.RollbackAsync();
        }

        // This documents the trust boundary of the policy under arbitrary SQL as runtime.
        await using (var substitutedScope = await runtime.BeginTransactionAsync())
        {
            var foreignStudent = $"""SELECT count(*) = 1 FROM "Students" WHERE "Id" = '{b.Student}'""";
            await SetScope(runtime, substitutedScope, a.Tenant);
            await SqlIs(runtime, $"""SELECT NOT ({foreignStudent})""",
                "tenant B is hidden under tenant A context", substitutedScope);
            await SetScope(runtime, substitutedScope, b.Tenant);
            await SqlIs(runtime, foreignStudent,
                "runtime can read tenant B after changing app.tenant_id directly", substitutedScope);
            await substitutedScope.RollbackAsync();
        }
        await SqlIs(runtime, """SELECT count(*) = 0 FROM "Students" """,
            "substituted context clears after rollback");

        await using (var committed = await runtime.BeginTransactionAsync())
        {
            await SetScope(runtime, committed, b.Tenant);
            await committed.CommitAsync();
        }
        await runtime.CloseAsync();
        await runtime.OpenAsync();
        Check(runtime.ProcessID == backendPid, "same pooled connection after commit");
        await SqlIs(runtime, """SELECT count(*) = 0 FROM "Students" """, "no tenant after commit and pool reuse");

        // Exercise RLS DELETE separately from the stricter production ACL, only in this disposable test database.
        await Execute(admin, """GRANT DELETE ON "Students" TO eduflow_runtime""");
        try
        {
            Check(await Execute(runtime, """DELETE FROM "Students" """) == 0, "RLS DELETE without context");
            await using var tx = await runtime.BeginTransactionAsync();
            await SetScope(runtime, tx, a.Tenant);
            Check(await Execute(runtime, $"""DELETE FROM "Students" WHERE "Id" = '{b.Student}'""", tx) == 0,
                "RLS DELETE cannot see another tenant even with DELETE privilege");
            await tx.RollbackAsync();
        }
        finally
        {
            await Execute(admin, """REVOKE DELETE ON "Students" FROM eduflow_runtime""");
        }
        Console.WriteLine($"A6 PostgreSQL runtime, ACL, RLS and pool checks: {passed - start} assertions.");

        static string InsertStudent(Fixture fixture) => $"""
            INSERT INTO "Students" ("Id", "TenantId", "TutorId", "Name", "Contact", "LessonPrice", "CancellationRuleEnabled")
                VALUES (gen_random_uuid(), '{fixture.Tenant}', '{fixture.Member}', 'SQL fixture', '', 1, false)
            """;
    }

    private async Task CheckEfAsync(Fixture a, Fixture b)
    {
        var start = passed;
        // The fixture administrator bypasses PostgreSQL RLS, so these assertions depend on EF alone.
        await using var db = Domain(admin.UserName ?? throw new InvalidOperationException("Expected test administrator."));
        await using var identity = Identity();
        var scopes = new TenantOperation(db, identity, new AccountSessions(identity, TimeProvider.System));

        Check(await db.Students.CountAsync() == 0 && await db.Tenants.CountAsync() == 0,
            "EF without tenant denies rows even to administrator");
        Check(await db.Students.IgnoreQueryFilters().CountAsync() == 2, "administrator unfiltered control");
        db.Students.Add(new Student { TenantId = a.Tenant, TutorId = a.Member, Name = "no context" });
        await RejectWrite("EF insert without context refused");
        var job = new WorkspaceJob(a.Tenant, a.User, a.Member, "EF");
        Check(await scopes.RunJobAsync(job, async () =>
        {
            Check(await db.Tenants.Select(t => t.Id).SingleAsync() == a.Tenant, "EF Tenants");
            Check(await db.TenantMembers.Select(t => t.Id).SingleAsync() == a.Member, "EF TenantMembers");
            Check(await db.Tutors.Select(t => t.Id).SingleAsync() == a.Member, "EF Tutors");
            Check(await db.Students.Select(t => t.Id).SingleAsync() == a.Student, "EF Students");
            Check(await db.ScheduleTemplates.Select(t => t.Id).SingleAsync() == a.Slot, "EF ScheduleTemplates");
            Check(await db.Lessons.Select(t => t.Id).SingleAsync() == a.Lesson, "EF Lessons");
            Check(await db.InviteLinks.Select(t => t.StudentId).SingleAsync() == a.Student, "EF InviteLinks");

            var liveForeign = await db.Students.IgnoreQueryFilters().SingleAsync(s => s.Id == b.Student);
            var version = db.Entry(liveForeign).Property<long>("Version").CurrentValue;
            liveForeign.Name = "foreign mutation";
            await RejectWrite("EF UPDATE of tracked foreign row denied");
            var deleted = await db.Students.IgnoreQueryFilters().SingleAsync(s => s.Id == b.Student);
            db.Students.Remove(deleted);
            await RejectWrite("EF DELETE of tracked foreign row denied");

            db.Students.Add(new Student { TenantId = b.Tenant, TutorId = b.Member, Name = "foreign insert" });
            await RejectWrite("EF INSERT into another tenant denied");

            // Simulate a detached row with a valid foreign Id/Version and a forged local TenantId.
            var detached = new Student { Id = b.Student, TenantId = a.Tenant, TutorId = a.Member, Name = "forged" };
            db.Students.Attach(detached);
            db.Entry(detached).Property<long>("Version").OriginalValue = version;
            db.Entry(detached).Property(s => s.Name).IsModified = true;
            try
            {
                await db.SaveChangesAsync();
                Check(false, "EF UPDATE must compare TenantId as well as Id and Version");
            }
            catch (DbUpdateConcurrencyException)
            {
                Check(true, "EF UPDATE includes TenantId in its predicate");
            }
            return false;
        }, CancellationToken.None) == WorkspaceResult.Allowed, "explicit scoped test job");
        Check(db.TenantContext is null && await db.Students.CountAsync() == 0, "DbContext scope cleared after rollback");
        Check(await db.Students.IgnoreQueryFilters().CountAsync(s => s.Name == "ISO student") == 2,
            "foreign EF mutation left both records unchanged");
        await JobDenied(a with { Tenant = b.Tenant }, WorkspaceResult.Unavailable, "job cannot substitute TenantId");
        await JobDenied(a with { User = b.User }, WorkspaceResult.Unavailable, "job cannot substitute owner");

        await using var runtime = Domain("eduflow_runtime");
        Check(await runtime.Students.IgnoreQueryFilters().CountAsync() == 0,
            "RLS without context even when EF filters are disabled");
        var runtimeScope = new TenantOperation(runtime, identity, new AccountSessions(identity, TimeProvider.System));
        Check(await runtimeScope.RunJobAsync(job, async () =>
        {
            Check(await runtime.Students.IgnoreQueryFilters().Select(s => s.Id).SingleAsync() == a.Student,
                "RLS hides another tenant even when EF filters are disabled");
            return true;
        }, CancellationToken.None) == WorkspaceResult.Allowed, "runtime job acquires explicit context");
        Console.WriteLine($"A6 independent EF and RLS checks: {passed - start} assertions.");

        async Task RejectWrite(string description)
        {
            try
            {
                await db.SaveChangesAsync();
            }
            catch (InvalidOperationException e) when (e.Message == "Tenant write is outside the current workspace.")
            {
                Check(true, description);
                db.ChangeTracker.Clear();
                return;
            }
            Check(false, description);
        }
    }
}
