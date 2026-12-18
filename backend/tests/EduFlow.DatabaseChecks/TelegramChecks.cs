using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using EduFlow.Api.Accounts;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

internal static class TelegramChecks
{
    public static readonly Guid A4UserId = Guid.Parse("10000000-0000-4000-8000-000000000005");
    public const string A4Session = "1111111111111111111111111111111111111111111111111111111111111111";
    public const string A4Email = "upgrade-a4@example.test";
    public const string Password = "synthetic deep green phrase";
    private const string NewPassword = "synthetic bright blue phrase";
    private const string TelegramFirst = "opaque-telegram-first";
    private const string RaceSubject = "same-subject-for-two-users";
    private const string SecondEmail = "second-a5@example.test";
    private const string LinkedEmail = "telegram-first@example.test";
    private const string Auth = "/api/v1/auth";
    private const string Me = "/api/v1/me";
    private const string Methods = Auth + "/methods";
    private const string Callback = Auth + "/telegram/callback";
    private static readonly Uri Origin = new("https://eduflow.example");

    public static async Task RunAsync(NpgsqlConnection db)
    {
        var settings = new NpgsqlConnectionStringBuilder(db.ConnectionString);
        settings.Username = "eduflow_runtime";
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", settings.ConnectionString);
        settings.Username = "eduflow_accounts";
        Environment.SetEnvironmentVariable("ConnectionStrings__Accounts", settings.ConnectionString);
        Environment.SetEnvironmentVariable("Accounts__PublicOrigin", Origin.GetLeftPart(UriPartial.Authority));

        var clock = new TestClock();
        var mail = new CapturedMail();
        using var provider = new TestTelegramProvider(clock);
        using var factory = new WebApplicationFactory<AccountsController>().WithWebHostBuilder(host =>
            host.UseContentRoot(Path.GetFullPath("backend/src/EduFlow.Api")).UseEnvironment("Development")
                .ConfigureTestServices(services =>
                {
                    services.RemoveAll<IAccountMail>();
                    services.AddSingleton<IAccountMail>(mail);
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                    services.RemoveAll<TelegramOidcOptions>();
                    services.AddSingleton(new TelegramOidcOptions(TestTelegramProvider.Client, TestTelegramProvider.Secret));
                    services.AddHttpClient<TelegramOidc>().ConfigurePrimaryHttpMessageHandler(() => provider);
                    services.AddSingleton<IStartupFilter, SyntheticClientAddress>();
                }));
        var browserNumber = 0;
        HttpClient Browser()
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = Origin, AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add("X-Test-Client", $"192.0.2.{++browserNumber}");
            return client;
        }

        using var a4 = Browser();
        using var a4Other = Browser();
        using var stranger = Browser();
        using var invalidTokens = Browser();
        using var telegram = Browser();
        using var telegramOther = Browser();

        using (var request = new HttpRequestMessage(HttpMethod.Get, Me))
        {
            request.Headers.Add("Cookie", "__Host-eduflow=" + A4Session);
            using var response = await a4Other.SendAsync(request);
            Check(await ReadAsync<Guid>(response, "userId") == A4UserId, "existing A4 session survives the migration");
        }
        await EmailLogin(a4, A4Email);
        await EmailLogin(a4Other, A4Email);

        await VerifyProtocolAsync(telegram, stranger, invalidTokens, provider, clock);
        var firstId = await UserId(telegram);
        using (var methods = await telegram.GetFromJsonAsync<JsonDocument>(Methods))
        {
            Check(methods!.RootElement.GetProperty("telegram").GetBoolean() &&
                !methods.RootElement.GetProperty("email").GetBoolean(), "Telegram-only methods");
        }
        Check(await Scalar(db, """
            SELECT count(*) FROM "Users" u JOIN "TelegramLogins" l ON l."UserId" = u."Id"
            WHERE u."Email" IS NULL AND u."NormalizedEmail" IS NULL AND u."PasswordHash" IS NULL AND l."Subject" = @value
            """, TelegramFirst) == 1, "Telegram-only user without an email or password");
        using (var response = await Exchange(telegramOther, provider, "login", TelegramFirst))
            Status(response, HttpStatusCode.NoContent, "repeat Telegram sign-in");
        Check(await UserId(telegramOther) == firstId, "stable OIDC identity uses one User");

        var occupiedFresh = await EmailProof(a4);
        using (var response = await Exchange(a4, provider, "link", TelegramFirst, occupiedFresh))
            Status(response, HttpStatusCode.BadRequest, "existing subject cannot link to another User");
        using (var response = await Exchange(telegram, provider, "reauthenticate", "foreign-subject"))
            Status(response, HttpStatusCode.BadRequest, "fresh Telegram proof must match the linked login");

        var telegramFresh = await TelegramProof(telegram, provider, TelegramFirst);
        await ExpectPost(telegram, Methods + "/telegram/unlink", new { proof = telegramFresh }, HttpStatusCode.BadRequest,
            "cannot remove last or use Telegram proof to remove Telegram");
        await ExpectPost(telegram, Methods + "/email/start", new { email = LinkedEmail, freshProof = telegramFresh },
            HttpStatusCode.Accepted, "email link start");
        var emailToken = await mail.ReadAsync(LinkedEmail, ChallengePurpose.LinkEmail, "/methods/email/confirm");
        var otherFresh = await TelegramProof(telegramOther, provider, TelegramFirst);
        await ExpectPost(telegramOther, Methods + "/email/confirm",
            new { token = emailToken, freshProof = otherFresh, password = Password }, HttpStatusCode.BadRequest,
            "mail proof belongs to its initiating session");
        clock.Advance(TimeSpan.FromMinutes(5));
        await ExpectPost(telegram, Methods + "/email/confirm",
            new { token = emailToken, freshProof = telegramFresh, password = Password }, HttpStatusCode.BadRequest,
            "fresh proof expires at five minutes");
        telegramFresh = await TelegramProof(telegram, provider, TelegramFirst);
        await ExpectPost(telegram, Methods + "/email/confirm",
            new { token = emailToken, freshProof = telegramFresh, password = "123456789012" }, HttpStatusCode.BadRequest,
            "A4 compromised password validator applies");
        var oldTelegramCookie = await SessionCookie(telegram);
        await ExpectPost(telegram, Methods + "/email/confirm",
            new { token = emailToken, freshProof = telegramFresh, password = Password }, HttpStatusCode.NoContent,
            "link email to the Telegram user");
        Check(await UserId(telegram) == firstId, "link email preserves the User");
        await AssertRevoked(telegramOther, stranger, oldTelegramCookie);

        await EmailLogin(telegramOther, LinkedEmail);
        Check(await UserId(telegramOther) == firstId, "email sign-in returns original Telegram User");
        await ExpectPost(telegram, Auth + "/forgot-password", new { email = LinkedEmail }, HttpStatusCode.Accepted, "email recovery start");
        var reset = await mail.ReadAsync(LinkedEmail, ChallengePurpose.ResetPassword, "/reset-password");
        await ExpectPost(telegram, Auth + "/reset-password", new { token = reset, password = NewPassword },
            HttpStatusCode.NoContent, "A4 password recovery on Telegram-first User");
        using (var response = await telegramOther.GetAsync(Me))
            Status(response, HttpStatusCode.Unauthorized, "email reset revokes the alternate login's sessions");
        await EmailLogin(telegram, LinkedEmail, NewPassword);
        Check(await UserId(telegram) == firstId, "email recovery preserves User");

        using var second = Browser();
        await ExpectPost(second, Auth + "/register", new { email = SecondEmail }, HttpStatusCode.Accepted, "second email account");
        var registration = await mail.ReadAsync(SecondEmail, ChallengePurpose.ConfirmEmail, "/confirm-email");
        await ExpectPost(second, Auth + "/confirm-email", new { token = registration, password = Password },
            HttpStatusCode.NoContent, "confirm second account");
        await EmailLogin(second, SecondEmail);
        var secondId = await UserId(second);

        var a4Proof = await EmailProof(a4);
        var secondProof = await EmailProof(second);
        var a4New = await LinkProof(a4, provider, a4Proof);
        var secondNew = await LinkProof(second, provider, secondProof);
        await ExpectPost(a4, Methods + "/telegram/confirm", new { proof = secondNew, freshProof = a4Proof },
            HttpStatusCode.BadRequest, "Telegram link proof is bound to User and Session");
        var oldA4Cookie = await SessionCookie(a4);
        var oldSecondCookie = await SessionCookie(second);
        using var a4Confirm = await Prepare(a4, Methods + "/telegram/confirm", new { proof = a4New, freshProof = a4Proof });
        using var secondConfirm = await Prepare(second, Methods + "/telegram/confirm", new { proof = secondNew, freshProof = secondProof });
        var results = await Task.WhenAll(a4.SendAsync(a4Confirm), second.SendAsync(secondConfirm));
        using var a4Result = results[0];
        using var secondResult = results[1];
        Check(results.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1 &&
            results.Count(r => r.StatusCode == HttpStatusCode.BadRequest) == 1, "only one concurrent link succeeds");
        var a4Won = a4Result.StatusCode == HttpStatusCode.NoContent;
        var winner = a4Won ? a4 : second;
        var winnerId = a4Won ? A4UserId : secondId;
        var winnerEmail = a4Won ? A4Email : SecondEmail;
        Check(await UserId(winner) == winnerId, "Telegram link preserves the email User");
        Check(await Scalar(db, """SELECT count(*) FROM "TelegramLogins" WHERE "Subject" = @value""", RaceSubject) == 1,
            "database prevents conflicting Telegram identifiers");
        await AssertCookieRevoked(stranger, a4Won ? oldA4Cookie : oldSecondCookie);
        Check(await Scalar(db, """
            SELECT count(*) FROM "AccountAudits" WHERE "Action" = 'telegram.linked' AND "PendingNoticeEmail" = @value
            """, winnerEmail) == 1, "successful linking queues notification to previously verified email");

        using var recovery = Browser();
        using var otherRecovery = Browser();
        using (var response = await Exchange(otherRecovery, provider, "recovery", "unknown-recovery"))
            Status(response, HttpStatusCode.BadRequest, "recovery cannot create an account");
        var recoveryProof = await RecoveryProof(recovery, provider);
        await ExpectPost(otherRecovery, Auth + "/telegram/recover", new { proof = recoveryProof },
            HttpStatusCode.BadRequest, "recovery proof from another browser");
        await ExpectPost(recovery, Auth + "/telegram/recover", new { proof = recoveryProof },
            HttpStatusCode.NoContent, "recover via existing Telegram");
        Check(await UserId(recovery) == winnerId, "Telegram recovery preserves the email User");
        using (var response = await winner.GetAsync(Me))
            Status(response, HttpStatusCode.Unauthorized, "recovery revokes prior sessions");
        await ExpectPost(recovery, Auth + "/logout", new { }, HttpStatusCode.NoContent, "logout before recovery replay");
        await ExpectPost(recovery, Auth + "/telegram/recover", new { proof = recoveryProof },
            HttpStatusCode.BadRequest, "recovery proof replay");

        var beforeUnlink = await RecoveryProof(recovery, provider);
        await EmailLogin(winner, winnerEmail);
        var keepEmail = await EmailProof(winner);
        await ExpectPost(winner, Methods + "/telegram/unlink", new { proof = keepEmail },
            HttpStatusCode.NoContent, "unlink Telegram with fresh password");
        await ExpectPost(recovery, Auth + "/telegram/recover", new { proof = beforeUnlink },
            HttpStatusCode.BadRequest, "recovery rechecks linkage before completion");
        var onlyEmail = await EmailProof(winner);
        await ExpectPost(winner, Methods + "/email/unlink", new { proof = onlyEmail },
            HttpStatusCode.BadRequest, "last email method cannot be removed");
        Check(await UserId(winner) == winnerId, "unlink keeps the User");

        var keepTelegram = await TelegramProof(telegram, provider, TelegramFirst);
        await ExpectPost(telegram, Methods + "/email/unlink", new { proof = keepTelegram },
            HttpStatusCode.NoContent, "unlink email with fresh Telegram proof");
        await ExpectPost(telegramOther, Auth + "/login", new { email = LinkedEmail, password = NewPassword },
            HttpStatusCode.Unauthorized, "removed email cannot sign in");
        Check(await UserId(telegram) == firstId && await Scalar(db, """
            SELECT count(*) FROM "Users" WHERE "NormalizedEmail" = upper(@value)
            """, LinkedEmail) == 0, "unlink removes old email identifier");
        using var emailRaceFirst = Browser();
        using var emailRaceSecond = Browser();
        using var firstSignupPeer = Browser();
        await VerifyEmailConflictAsync(db, provider, mail, emailRaceFirst, emailRaceSecond, firstSignupPeer);
        Console.WriteLine("A5 Telegram OIDC and credential checks passed.");
    }

    private static async Task VerifyEmailConflictAsync(NpgsqlConnection db, TestTelegramProvider provider, CapturedMail mail,
        HttpClient first, HttpClient second, HttpClient peer)
    {
        const string firstSubject = "opaque-first-email-race";
        const string address = "concurrent-a5@example.test";
        var signups = await Task.WhenAll(Exchange(first, provider, "login", firstSubject),
            Exchange(peer, provider, "login", firstSubject), Exchange(second, provider, "login", "opaque-second-email-race"));
        foreach (var response in signups)
        {
            using (response)
                Status(response, HttpStatusCode.NoContent, "parallel first sign-in");
        }
        var firstId = await UserId(first);
        Check(firstId == await UserId(peer) && firstId != await UserId(second),
            "concurrent OIDC sign-up deduplicates by subject, independent of profile claims");

        var firstFresh = await TelegramProof(first, provider, firstSubject);
        var secondFresh = await TelegramProof(second, provider, "opaque-second-email-race");
        await ExpectPost(first, Methods + "/email/start", new { email = address, freshProof = firstFresh },
            HttpStatusCode.Accepted, "first email challenge");
        var firstToken = await mail.ReadAsync(address, ChallengePurpose.LinkEmail, "/methods/email/confirm");
        var upperAddress = address.ToUpperInvariant();
        await ExpectPost(second, Methods + "/email/start", new { email = upperAddress, freshProof = secondFresh },
            HttpStatusCode.Accepted, "second email challenge");
        var secondToken = await mail.ReadAsync(upperAddress, ChallengePurpose.LinkEmail, "/methods/email/confirm");
        var confirmations = await Task.WhenAll(
            Post(first, Methods + "/email/confirm", new { token = firstToken, freshProof = firstFresh, password = Password }),
            Post(second, Methods + "/email/confirm", new { token = secondToken, freshProof = secondFresh, password = Password }));
        using var one = confirmations[0];
        using var two = confirmations[1];
        Check(confirmations.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1 &&
            confirmations.Count(r => r.StatusCode == HttpStatusCode.BadRequest) == 1,
            "only one concurrent normalized email link succeeds");
        Check(await Scalar(db, """SELECT count(*) FROM "Users" WHERE "NormalizedEmail" = upper(@value)""", address) == 1,
            "unique email cannot merge two Telegram users");
    }

    private static async Task VerifyProtocolAsync(HttpClient browser, HttpClient stranger, HttpClient invalidTokens, TestTelegramProvider provider,
        TestClock clock)
    {
        using (var response = await browser.PostAsJsonAsync(Auth + "/telegram/start", new { purpose = "login" }))
            Status(response, HttpStatusCode.BadRequest, "OIDC start needs CSRF");

        foreach (var fault in new[] { "signature", "algorithm", "key", "issuer", "audience", "nonce", "missing nonce",
            "subject", "expiry", "old iat", "future iat", "missing iat" })
        {
            var failed = await Start(invalidTokens, provider, "login", TelegramFirst, fault: fault);
            using var response = await Post(invalidTokens, Callback, failed);
            Status(response, HttpStatusCode.BadRequest, $"reject {fault}");
        }

        var expired = await Start(browser, provider, "login", TelegramFirst);
        var exchanges = provider.Exchanges;
        clock.Advance(TimeSpan.FromMinutes(5));
        await ExpectPost(browser, Callback, expired, HttpStatusCode.BadRequest, "five minute OIDC TTL");

        var flow = await Start(browser, provider, "login", TelegramFirst);
        using (var landing = await browser.GetAsync($"{Callback}?code={flow.Code}&state={flow.State}"))
        {
            Status(landing, HttpStatusCode.OK, "callback GET is inert");
            Check(landing.Headers.GetValues("Referrer-Policy").Single() == "no-referrer" &&
                landing.Headers.CacheControl?.NoStore == true, "callback response excludes referrers and caching");
        }
        using (var navigation = new HttpRequestMessage(HttpMethod.Get, $"{Callback}?code={flow.Code}&state={flow.State}"))
        {
            navigation.Headers.Accept.ParseAdd("text/html");
            using var landing = await browser.SendAsync(navigation);
            Status(landing, HttpStatusCode.Redirect, "browser callback redirects without consuming state");
            Check(landing.Headers.Location?.OriginalString == $"/auth/callback#code={flow.Code}&state={flow.State}" &&
                landing.Headers.CacheControl?.NoStore == true, "browser callback keeps secrets in a no-store fragment");
        }
        await ExpectPost(stranger, Callback, flow, HttpStatusCode.BadRequest, "state bound to browser");
        await ExpectPost(browser, Callback, flow with { Purpose = "recovery" }, HttpStatusCode.BadRequest, "state bound to purpose");
        await ExpectPost(browser, Callback, flow with { State = AccountSecret.Generate() }, HttpStatusCode.BadRequest, "wrong state");
        Check(provider.Exchanges == exchanges, "invalid state and GET never exchange the code");

        using var one = await Prepare(browser, Callback, flow);
        using var two = await Prepare(browser, Callback, flow);
        var race = await Task.WhenAll(browser.SendAsync(one), browser.SendAsync(two));
        using var oneResult = race[0];
        using var twoResult = race[1];
        Check(race.Count(r => r.StatusCode == HttpStatusCode.NoContent) == 1 &&
            race.Count(r => r.StatusCode == HttpStatusCode.BadRequest) == 1 &&
            provider.Exchanges == exchanges + 1, "concurrent state replay exchanges once");
        Check(await UserId(browser) != Guid.Empty, "valid signed Telegram response creates active session");
    }

    private static async Task<TestTelegramProvider.Flow> Start(HttpClient browser, TestTelegramProvider provider,
        string purpose, string subject, string? freshProof = null, string? fault = null)
    {
        using var response = await Post(browser, Auth + "/telegram/start", new { purpose, freshProof });
        return provider.Authorize(await ReadAsync<string>(response, "authorizationUrl"), purpose, subject, fault);
    }

    private static async Task<HttpResponseMessage> Exchange(HttpClient browser, TestTelegramProvider provider,
        string purpose, string subject, string? freshProof = null)
    {
        var flow = await Start(browser, provider, purpose, subject, freshProof);
        return await Post(browser, Callback, flow);
    }

    private static async Task<string> EmailProof(HttpClient browser)
    {
        using var response = await Post(browser, Methods + "/email/reauthenticate", new { password = Password });
        return await ReadAsync<string>(response, "proof");
    }

    private static async Task<string> TelegramProof(HttpClient browser, TestTelegramProvider provider, string subject)
    {
        using var response = await Exchange(browser, provider, "reauthenticate", subject);
        return await ReadAsync<string>(response, "proof");
    }

    private static async Task<string> LinkProof(HttpClient browser, TestTelegramProvider provider, string freshProof)
    {
        using var response = await Exchange(browser, provider, "link", RaceSubject, freshProof);
        return await ReadAsync<string>(response, "proof");
    }

    private static async Task<string> RecoveryProof(HttpClient browser, TestTelegramProvider provider)
    {
        using var response = await Exchange(browser, provider, "recovery", RaceSubject);
        return await ReadAsync<string>(response, "proof");
    }

    private static Task EmailLogin(HttpClient browser, string email, string password = Password) =>
        ExpectPost(browser, Auth + "/login", new { email, password }, HttpStatusCode.NoContent, "email sign-in");

    private static async Task<Guid> UserId(HttpClient browser)
    {
        using var response = await browser.GetAsync(Me);
        return await ReadAsync<Guid>(response, "userId");
    }

    private static async Task AssertRevoked(HttpClient other, HttpClient stranger, string oldCookie)
    {
        using var response = await other.GetAsync(Me);
        Status(response, HttpStatusCode.Unauthorized, "other device revoked");
        await AssertCookieRevoked(stranger, oldCookie);
    }

    private static async Task AssertCookieRevoked(HttpClient stranger, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Me);
        request.Headers.Add("Cookie", cookie);
        using var response = await stranger.SendAsync(request);
        Status(response, HttpStatusCode.Unauthorized, "replaced session cookie revoked");
    }

    private static async Task<string> SessionCookie(HttpClient browser)
    {
        using var response = await browser.GetAsync(Methods);
        Status(response, HttpStatusCode.OK, "capture active cookie");
        return response.RequestMessage!.Headers.GetValues("Cookie").Single()
            .Split("; ").Single(c => c.StartsWith("__Host-eduflow=", StringComparison.Ordinal));
    }

    private static async Task<HttpRequestMessage> Prepare(HttpClient browser, string path, object body)
    {
        using var csrf = await browser.GetAsync(Auth + "/csrf");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Origin", Origin.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-CSRF-Token", await ReadAsync<string>(csrf, "token"));
        return request;
    }

    private static async Task<HttpResponseMessage> Post(HttpClient browser, string path, object body)
    {
        using var request = await Prepare(browser, path, body);
        return await browser.SendAsync(request);
    }

    private static async Task ExpectPost(HttpClient browser, string path, object body, HttpStatusCode status, string label)
    {
        using var response = await Post(browser, path, body);
        Status(response, status, label);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, string field)
    {
        Status(response, HttpStatusCode.OK, field);
        using var json = await response.Content.ReadFromJsonAsync<JsonDocument>();
        return json!.RootElement.GetProperty(field).Deserialize<T>()!;
    }

    private static async Task<long> Scalar(NpgsqlConnection connection, string sql, string value)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("value", value);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static void Status(HttpResponseMessage response, HttpStatusCode expected, string step) =>
        Check(response.StatusCode == expected, $"{step}: expected {expected}, got {response.StatusCode}");

    private static void Check(bool condition, string step)
    {
        if (!condition)
            throw new InvalidOperationException("A5: " + step);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }

    private sealed class SyntheticClientAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, moveNext) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers["X-Test-Client"].ToString());
                await moveNext();
            });
            next(app);
        };
    }

    private sealed class CapturedMail : IAccountMail
    {
        private readonly Channel<(string Email, ChallengePurpose Purpose, Uri Link)> messages =
            Channel.CreateUnbounded<(string, ChallengePurpose, Uri)>();

        public bool Available => true;

        public Task SendSecurityNoticeAsync(string recipient, CancellationToken ct) => Task.CompletedTask;

        public async Task SendAsync(string recipient, ChallengePurpose purpose, Uri link, CancellationToken ct) =>
            await messages.Writer.WriteAsync((recipient, purpose, link), ct);

        public async Task<string> ReadAsync(string recipient, ChallengePurpose purpose, string path)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var mail = await messages.Reader.ReadAsync(timeout.Token);
            Check(mail.Email == recipient && mail.Purpose == purpose && mail.Link.Host == Origin.Host &&
                mail.Link.AbsolutePath == Auth + path && mail.Link.Query.Length == 0 &&
                mail.Link.Fragment.StartsWith("#token=", StringComparison.Ordinal), "mail proof in fragment");
            return mail.Link.Fragment["#token=".Length..];
        }
    }
}
