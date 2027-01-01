using System.Text.Json;
using EduFlow.Application.DTOs;
using EduFlow.Application.Interfaces;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class SmokeChecks
{
    internal const string Email = "smoke@example.test";
    internal const string Password = "synthetic smoke purple moon";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task SeedAsync(NpgsqlConnection admin, string email = Email)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO "Users" ("Id", "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash", "SecurityStamp", "State")
            VALUES (@id, @email, @normalized, true, @hash, @stamp, 'Active')
            """, admin);
        var user = new User { Id = Guid.NewGuid(), Email = email };
        command.Parameters.AddWithValue("id", user.Id);
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("normalized", email.ToUpperInvariant());
        command.Parameters.AddWithValue("hash", new PasswordHasher<User>().HashPassword(user, Password));
        command.Parameters.AddWithValue("stamp", AccountSecret.Generate());
        await command.ExecuteNonQueryAsync();
    }

    internal static async Task RunAsync(string runtime, string accounts, NpgsqlConnection admin)
    {
        using var request = JsonDocument.Parse(await Console.In.ReadToEndAsync());
        var input = request.RootElement;
        await using var lookup = new NpgsqlCommand("""
            SELECT t."Id", m."UserId", m."Id"
            FROM "Tenants" t JOIN "TenantMembers" m ON t."ProvisionedForUserId" = m."UserId" AND t."Id" = m."TenantId"
            JOIN "Users" u ON u."Id" = m."UserId"
            WHERE u."NormalizedEmail" = @email
            """, admin);
        lookup.Parameters.AddWithValue("email", Email.ToUpperInvariant());
        await using var reader = await lookup.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException("Smoke workspace has not been provisioned.");
        var job = new WorkspaceJob(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), "synthetic smoke");
        await reader.DisposeAsync();

        var domainOptions = new DbContextOptionsBuilder<AppDbContext>();
        if (input.GetProperty("command").GetString() == "resolve-invite")
            runtime = new NpgsqlConnectionStringBuilder(runtime) { Username = "eduflow_bot_job" }.ConnectionString;
        DatabaseOptions.Configure(domainOptions, runtime);
        await using var domain = new AppDbContext(domainOptions.Options);
        var accountOptions = new DbContextOptionsBuilder<AccountsDbContext>();
        DatabaseOptions.Configure(accountOptions, accounts);
        await using var identity = new AccountsDbContext(accountOptions.Options);
        var operation = new TenantOperation(domain, identity, new AccountSessions(identity, TimeProvider.System));

        object? body = null;
        var status = 200;
        var result = await operation.RunJobAsync(job, async () =>
        {
            var core = new CoreService(domain, domain.TenantContext!);
            var data = input.GetProperty("data");
            switch (input.GetProperty("command").GetString())
            {
                case "create-invite":
                    body = await core.CreateInviteAsync(data.GetGuid());
                    if (body is null) status = 404;
                    break;
                case "resolve-invite":
                    var invite = data.Deserialize<BotResolveInviteDto>(Json)!;
                    var resolved = await core.ResolveInviteAsync(invite.ChatId, invite.Code);
                    SetResult(resolved.ok, resolved.error, resolved.data);
                    break;
                case "request-slot":
                    var request = data.Deserialize<BotRequestSlotDto>(Json)!;
                    var slot = await core.RequestSlotAsync(request.TemplateId, request.ChatId, request.Note);
                    SetResult(slot.ok, slot.error, new { requestId = slot.id });
                    break;
                case "reminders":
                    body = await core.GetDueRemindersAsync(DateTime.UtcNow);
                    break;
                case "reminder-sent":
                    await core.MarkReminderSentAsync(data.GetProperty("lessonId").GetGuid(),
                        data.GetProperty("hoursBefore").GetInt32());
                    break;
                case "cancel-lesson":
                    var cancel = data.Deserialize<BotCancelLessonDto>(Json)!;
                    var cancelled = await core.StudentCancelAsync(cancel.LessonId, cancel.ChatId, cancel.Reason);
                    SetResult(cancelled.ok, cancelled.error, cancelled.lesson);
                    break;
                case "link-tutor":
                    await core.LinkTutorChatAsync(data.GetInt64());
                    break;
                case "digest":
                    body = await core.BuildDigestAsync();
                    if (body is null) status = 404;
                    break;
                case "my-lessons":
                    body = await core.LessonsForChatAsync(data.GetInt64());
                    break;
                default:
                    throw new ArgumentException("Unknown synthetic smoke command.");
            }
            return status == 200;
        }, CancellationToken.None);

        if (result != WorkspaceResult.Allowed)
            throw new InvalidOperationException($"Synthetic job denied: {result}");
        Console.WriteLine(JsonSerializer.Serialize(new { status, body }, Json));

        void SetResult(bool ok, string error, object? value)
        {
            status = ok ? 200 : 400;
            body = ok ? value : new { error };
        }
    }
}
