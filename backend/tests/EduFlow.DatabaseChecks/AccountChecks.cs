using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using EduFlow.Api.Accounts;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

internal static class AccountChecks
{
    private static readonly Uri Origin = new("https://eduflow.example");
    private const string Email = "teacher@example.test";
    private const string Password = "synthetic green sky phrase";
    private const string NewPassword = "synthetic violet sea phrase";
    private const string Csrf = "/api/v1/auth/csrf";
    private const string Register = "/api/v1/auth/register";
    private const string Confirm = "/api/v1/auth/confirm-email";
    private const string Forgot = "/api/v1/auth/forgot-password";
    private const string Reset = "/api/v1/auth/reset-password";
    private const string Login = "/api/v1/auth/login";
    private const string Logout = "/api/v1/auth/logout";
    private const string Me = "/api/v1/me";
    private const string Sessions = "/api/v1/sessions";
    private const string Teacher = "/api/v1/workspaces/become-teacher";

    public static async Task RunAsync(NpgsqlConnection db)
    {
        var settings = new NpgsqlConnectionStringBuilder(db.ConnectionString);
        settings.Username = "eduflow_runtime";
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", settings.ConnectionString);
        settings.Username = "eduflow_accounts";
        Environment.SetEnvironmentVariable("ConnectionStrings__Accounts", settings.ConnectionString);
        Environment.SetEnvironmentVariable("Accounts__PublicOrigin", Origin.GetLeftPart(UriPartial.Authority));

        var mail = new CapturedMail();
        using var factory = new WebApplicationFactory<AccountsController>().WithWebHostBuilder(host =>
            host.UseContentRoot(Path.GetFullPath("backend/src/EduFlow.Api")).UseEnvironment("Development").ConfigureTestServices(services =>
            {
                services.RemoveAll<IAccountMail>();
                services.AddSingleton<IAccountMail>(mail);
            }));
        HttpClient Browser() => factory.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = Origin, AllowAutoRedirect = false });

        using var first = Browser();
        using var second = Browser();
        using var stranger = Browser();

        using (var bad = await first.PostAsJsonAsync(Register, new { email = Email }))
            Status(bad, HttpStatusCode.BadRequest, "registration without CSRF");
        using (var bad = await Post(first, Register, new { email = Email }, "https://foreign.example"))
            Status(bad, HttpStatusCode.BadRequest, "registration from foreign origin");

        var registration = await Prepare(first, Register, new { email = Email });
        var duplicate = await Prepare(first, Register, new { email = Email.ToUpperInvariant() });
        var starts = await Task.WhenAll(first.SendAsync(registration), first.SendAsync(duplicate));
        foreach (var response in starts)
        {
            using (response)
            {
                Status(response, HttpStatusCode.Accepted, "registration");
                Check((await response.Content.ReadAsStringAsync()).Length == 0, "neutral registration response");
            }
        }
        registration.Dispose();
        duplicate.Dispose();
        var original = await mail.ReadAsync(ChallengePurpose.ConfirmEmail);
        var reissued = await mail.ReadAsync(ChallengePurpose.ConfirmEmail);
        Check(await Count(db, """SELECT count(*) FROM "Users" WHERE "NormalizedEmail" = 'TEACHER@EXAMPLE.TEST'""") == 1,
            "unique account across concurrent case variants");
        Check(await Count(db, """SELECT count(*) FROM "AccountChallenges" WHERE "TokenHash" ~ '^[0-9A-F]{64}$'""") == 2,
            "challenge hashes persisted");
        using (var response = await Post(first, Login, new { email = Email, password = Password }))
            Status(response, HttpStatusCode.Unauthorized, "pending login");

        await Execute(db, """UPDATE "AccountChallenges" SET "ExpiresAt" = now() - interval '1 second' WHERE "TokenHash" = @hash""",
            ("hash", AccountSecret.Hash(original)));
        using (var response = await Post(first, Confirm, new { token = original, password = Password }))
            Status(response, HttpStatusCode.BadRequest, "expired confirmation");
        using (var response = await Post(second, Confirm, new { token = reissued, password = Password }))
            Status(response, HttpStatusCode.BadRequest, "foreign browser");
        using (var response = await Post(first, Reset, new { token = reissued, password = Password }))
            Status(response, HttpStatusCode.BadRequest, "foreign purpose");
        using (var response = await first.GetAsync(Confirm))
        {
            Status(response, HttpStatusCode.OK, "safe link GET");
            Check(response.Headers.GetValues("Referrer-Policy").Single() == "no-referrer", "no referral leakage");
        }

        foreach (var (endpoint, destination) in new[] { (Confirm, "/verify"), (Reset, "/reset") })
        {
            using var navigation = new HttpRequestMessage(HttpMethod.Get, endpoint);
            navigation.Headers.Accept.ParseAdd("text/html");
            using var landing = await first.SendAsync(navigation);
            Status(landing, HttpStatusCode.Redirect, "browser challenge landing");
            Check(landing.Headers.Location?.OriginalString == destination, "browser challenge keeps the link fragment");
        }

        using var confirm1 = await Prepare(first, Confirm, new { token = reissued, password = Password });
        using var confirm2 = await Prepare(first, Confirm, new { token = reissued, password = Password });
        var confirmations = await Task.WhenAll(first.SendAsync(confirm1), first.SendAsync(confirm2));
        Check(confirmations.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1 &&
            confirmations.Count(r => r.StatusCode == HttpStatusCode.BadRequest) == 1, "concurrent confirmation");
        foreach (var response in confirmations)
            response.Dispose();
        using (var response = await Post(first, Confirm, new { token = reissued, password = Password }))
            Status(response, HttpStatusCode.BadRequest, "confirmation replay");

        using (var response = await Post(first, Login, new { email = Email, password = Password }))
        {
            Status(response, HttpStatusCode.NoContent, "confirmed login");
            var cookie = response.Headers.GetValues("Set-Cookie").Single();
            Check(cookie.StartsWith("__Host-eduflow=") && cookie.Contains("secure") && cookie.Contains("httponly") &&
                cookie.Contains("samesite=lax") && cookie.Contains("path=/") && !cookie.Contains("domain="), "session cookie");
        }
        using (var response = await Post(second, Login, new { email = Email, password = Password }))
            Status(response, HttpStatusCode.NoContent, "second device login");

        using var create1 = await Prepare(first, Teacher, new { name = "Workspace A4" });
        using var create2 = await Prepare(second, Teacher, new { name = "Workspace A4" });
        var workspaces = await Task.WhenAll(first.SendAsync(create1), second.SendAsync(create2));
        foreach (var response in workspaces)
            Status(response, HttpStatusCode.OK, "concurrent onboarding");
        using var workspace1 = await Json(workspaces[0]);
        using var workspace2 = await Json(workspaces[1]);
        Check(workspace1.RootElement.GetProperty("tenantId").GetGuid() ==
            workspace2.RootElement.GetProperty("tenantId").GetGuid(), "idempotent workspace response");
        foreach (var response in workspaces)
            response.Dispose();

        Check(await Count(db, """
                SELECT count(*) FROM "Tenants" t JOIN "TenantMembers" m ON m."TenantId" = t."Id"
                JOIN "Users" u ON u."Id" = m."UserId" WHERE u."NormalizedEmail" = 'TEACHER@EXAMPLE.TEST'
                AND t."State" = 'Active' AND m."Role" = 'Owner' AND m."State" = 'Active'
                """) == 1, "unique workspace and active Owner");
        var tenantId = workspace1.RootElement.GetProperty("tenantId").GetGuid();
        await Execute(db, """UPDATE "Tenants" SET "State" = 'Closed' WHERE "Id" = @id::uuid""",
            ("id", tenantId.ToString()));
        using (var response = await Post(first, Teacher, new { name = "Workspace A4" }))
            Status(response, HttpStatusCode.Unauthorized, "closed workspace cannot be re-onboarded");
        await Execute(db, """
            UPDATE "TenantMembers" SET "State" = 'Revoked'
            WHERE "TenantId" = @tenant::uuid AND "UserId" =
                (SELECT "Id" FROM "Users" WHERE "NormalizedEmail" = 'TEACHER@EXAMPLE.TEST')
              AND "Role" = 'Owner'
            """, ("tenant", tenantId.ToString()));
        using (var response = await Post(first, Teacher, new { name = "Workspace A4" }))
            Status(response, HttpStatusCode.Unauthorized, "revoked Owner cannot be re-onboarded");

        using (var response = await first.GetAsync(Sessions))
        using (var devices = await Json(response))
        {
            Status(response, HttpStatusCode.OK, "device list");
            Check(devices.RootElement.GetArrayLength() == 2, "two active devices after session rotation");
            var other = devices.RootElement.EnumerateArray().Single(d => !d.GetProperty("current").GetBoolean());
            var id = other.GetProperty("id").GetGuid();
            using var revoke = await Post(first, $"{Sessions}/{id}/revoke", new { });
            Status(revoke, HttpStatusCode.NoContent, "selected device revocation");
        }
        using (var response = await second.GetAsync(Me))
            Status(response, HttpStatusCode.Unauthorized, "revoked device");
        using (var response = await Post(second, Login, new { email = Email, password = Password }))
            Status(response, HttpStatusCode.NoContent, "new login on revoked device");

        using var known = await Post(first, Forgot, new { email = Email });
        using var unknown = await Post(stranger, Forgot, new { email = "unknown@example.test" });
        Status(known, HttpStatusCode.Accepted, "recovery request");
        Status(unknown, HttpStatusCode.Accepted, "neutral unknown recovery");
        Check(await known.Content.ReadAsStringAsync() == await unknown.Content.ReadAsStringAsync(), "neutral recovery body");
        var expiredReset = await mail.ReadAsync(ChallengePurpose.ResetPassword);
        await Execute(db, """UPDATE "AccountChallenges" SET "ExpiresAt" = now() - interval '1 second' WHERE "TokenHash" = @hash""",
            ("hash", AccountSecret.Hash(expiredReset)));
        using (var response = await Post(first, Reset, new { token = expiredReset, password = NewPassword }))
            Status(response, HttpStatusCode.BadRequest, "expired reset");
        using (var response = await Post(first, Forgot, new { email = Email }))
            Status(response, HttpStatusCode.Accepted, "reissued reset");
        var reset = await mail.ReadAsync(ChallengePurpose.ResetPassword);
        using (var bad = await first.PostAsJsonAsync(Reset, new { token = reset, password = NewPassword }))
            Status(bad, HttpStatusCode.BadRequest, "reset without CSRF");
        using (var response = await Post(first, Reset, new { token = reset, password = NewPassword }))
            Status(response, HttpStatusCode.NoContent, "password reset");
        using (var response = await Post(first, Reset, new { token = reset, password = Password }))
            Status(response, HttpStatusCode.BadRequest, "reset replay");
        foreach (var client in new[] { first, second })
        {
            using var response = await client.GetAsync(Me);
            Status(response, HttpStatusCode.Unauthorized, "all devices revoked after reset");
        }
        using (var response = await Post(first, Login, new { email = Email, password = Password }))
            Status(response, HttpStatusCode.Unauthorized, "old password after reset");
        using (var response = await Post(first, Login, new { email = Email, password = NewPassword }))
            Status(response, HttpStatusCode.NoContent, "new password login");
        using (var response = await Post(first, Logout, new { }))
            Status(response, HttpStatusCode.NoContent, "logout");
        using (var response = await first.GetAsync(Me))
            Status(response, HttpStatusCode.Unauthorized, "logged out device");

        using (var response = await Post(first, Login, new { email = Email, password = NewPassword }))
            Status(response, HttpStatusCode.NoContent, "idle test login");
        await Execute(db, """
            UPDATE "AccountSessions" SET "LastSeenAt" = now() - interval '12 hours'
            WHERE "RevokedAt" IS NULL
            """);
        using (var response = await first.GetAsync(Me))
            Status(response, HttpStatusCode.Unauthorized, "idle session expiry");
        using (var response = await Post(second, Login, new { email = Email, password = NewPassword }))
            Status(response, HttpStatusCode.NoContent, "absolute expiry test login");
        await Execute(db, """
            UPDATE "AccountSessions" SET "ExpiresAt" = now() - interval '1 second'
            WHERE "RevokedAt" IS NULL AND "LastSeenAt" > now() - interval '1 minute'
              AND "ExpiresAt" - "StartedAt" = interval '7 days'
            """);
        using (var response = await second.GetAsync(Me))
            Status(response, HttpStatusCode.Unauthorized, "absolute session expiry");

        for (var i = 0; i < 5; i++)
        {
            using var response = await Post(first, Login, new { email = Email, password = "synthetic incorrect password" });
            Status(response, HttpStatusCode.Unauthorized, "failed password attempt");
        }
        using (var response = await Post(first, Login, new { email = Email, password = NewPassword }))
            Status(response, HttpStatusCode.Unauthorized, "account lockout");
        Console.WriteLine("A4 accounts, challenges, sessions and workspace checks passed.");
    }

    private static async Task<HttpRequestMessage> Prepare(HttpClient client, string path, object body, string? origin = null)
    {
        using var csrf = await client.GetAsync(Csrf);
        Status(csrf, HttpStatusCode.OK, "CSRF initialization");
        using var json = await Json(csrf);
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", origin ?? Origin.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-CSRF-Token", json.RootElement.GetProperty("token").GetString());
        return request;
    }

    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string? origin = null)
    {
        using var request = await Prepare(client, path, body, origin);
        return await client.SendAsync(request);
    }

    private static async Task<JsonDocument> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());

    private static void Status(HttpResponseMessage response, HttpStatusCode expected, string step) =>
        Check(response.StatusCode == expected, $"{step}: expected {expected}, got {response.StatusCode}");

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception($"A4: {message}");
    }

    private static async Task<long> Count(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task Execute(NpgsqlConnection db, string sql, params (string Name, string Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, db);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        Check(await command.ExecuteNonQueryAsync() == 1, "update fixture");
    }

    private sealed class CapturedMail : IAccountMail
    {
        private readonly Channel<(ChallengePurpose Purpose, Uri Link)> messages =
            Channel.CreateUnbounded<(ChallengePurpose, Uri)>();

        public bool Available => true;
        public Task SendSecurityNoticeAsync(string recipient, CancellationToken ct) => Task.CompletedTask;

        public async Task SendAsync(string recipient, ChallengePurpose purpose, Uri link, CancellationToken ct)
        {
            Check(string.Equals(recipient, Email, StringComparison.OrdinalIgnoreCase), "recipient");
            await messages.Writer.WriteAsync((purpose, link), ct);
        }

        public async Task<string> ReadAsync(ChallengePurpose purpose)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var message = await messages.Reader.ReadAsync(timeout.Token);
            Check(message.Purpose == purpose && message.Link.Host == Origin.Host &&
                message.Link.Fragment.StartsWith("#token=", StringComparison.Ordinal) && message.Link.Query.Length == 0,
                "email link");
            return message.Link.Fragment["#token=".Length..];
        }
    }
}
