using System.Net;
using System.Net.Mail;
using System.Threading.Channels;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Api.Accounts;

public interface IAccountMail
{
    bool Available { get; }
    Task SendAsync(string recipient, ChallengePurpose purpose, Uri link, CancellationToken ct);
    Task SendSecurityNoticeAsync(string recipient, CancellationToken ct);
}

internal sealed class SmtpAccountMail(IConfiguration config) : IAccountMail
{
    public bool Available => !string.IsNullOrWhiteSpace(config["Accounts:Smtp:Host"]) &&
        !string.IsNullOrWhiteSpace(config["Accounts:Smtp:From"]);

    public async Task SendAsync(string recipient, ChallengePurpose purpose, Uri link, CancellationToken ct)
    {
        var subject = purpose switch
        {
            ChallengePurpose.ConfirmEmail => "Подтверждение Email",
            ChallengePurpose.ResetPassword => "Восстановление пароля",
            ChallengePurpose.LinkEmail => "Привязка Email",
            _ => throw new ArgumentOutOfRangeException(nameof(purpose))
        };
        await SendAsync(recipient, subject,
            $"Продолжите в браузере, в котором запросили письмо:\n{link.AbsoluteUri}\n\n" +
            "Если вы не запрашивали письмо, проигнорируйте его.", ct);
    }

    public Task SendSecurityNoticeAsync(string recipient, CancellationToken ct) =>
        SendAsync(recipient, "Безопасность аккаунта",
            "Способ входа в ваш аккаунт EduFlow изменён или выполнено восстановление через Telegram. " +
            "Проверьте события безопасности в настройках аккаунта.", ct);

    private async Task SendAsync(string recipient, string subject, string text, CancellationToken ct)
    {
        using var client = new SmtpClient(config["Accounts:Smtp:Host"]!,
            config.GetValue("Accounts:Smtp:Port", 587)) { EnableSsl = true };
        if (config["Accounts:Smtp:User"] is { Length: > 0 } user)
            client.Credentials = new NetworkCredential(user, config["Accounts:Smtp:Password"]);

        using var mail = new MailMessage(config["Accounts:Smtp:From"]!, recipient, $"EduFlow · {subject}", text);
        await client.SendMailAsync(mail, ct);
    }
}

internal sealed record MailRequest(string Email, string BrowserHash, ChallengePurpose Purpose,
    CredentialContext? Context = null, string? FreshProof = null);

public sealed class AccountMailQueue
{
    private readonly Channel<MailRequest> queue = Channel.CreateBounded<MailRequest>(64);
    internal bool TryWrite(MailRequest request) => queue.Writer.TryWrite(request);
    internal IAsyncEnumerable<MailRequest> ReadAllAsync(CancellationToken ct) => queue.Reader.ReadAllAsync(ct);
}

internal sealed class AccountMailWorker(
    AccountMailQueue queue, IServiceScopeFactory scopes, AccountOrigin origin, ILogger<AccountMailWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var message = request.Purpose == ChallengePurpose.LinkEmail
                    ? await services.GetRequiredService<AccountCredentials>().IssueEmailAsync(
                        request.Context!, request.Email, request.FreshProof!, stoppingToken)
                    : await services.GetRequiredService<AccountService>().IssueAsync(
                        request.Email, request.BrowserHash, request.Purpose, stoppingToken);
                if (message is null)
                    continue;

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var path = request.Purpose switch
                {
                    ChallengePurpose.ConfirmEmail => "confirm-email",
                    ChallengePurpose.LinkEmail => "methods/email/confirm",
                    _ => "reset-password"
                };
                var link = new Uri($"{origin.Value}/api/v1/auth/{path}#token={message.Token}");
                await services.GetRequiredService<IAccountMail>().SendAsync(message.Email, request.Purpose, link, timeout.Token);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Transport errors can contain addresses or SMTP responses.
                log.LogWarning("Account email request failed ({ErrorType})", ex.GetType().Name);
            }
        }
    }
}

internal sealed class AccountCleanup(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<AccountCleanup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
                var now = clock.GetUtcNow();
                // Keep expired rows briefly so their issuance still counts against the mail limit.
                await db.AccountChallenges.Where(c => c.ExpiresAt < now.AddHours(-1)).ExecuteDeleteAsync(stoppingToken);
                await db.CredentialChallenges.Where(c => c.ExpiresAt < now.AddHours(-1)).ExecuteDeleteAsync(stoppingToken);
                await db.AccountSessions.Where(s => s.ExpiresAt <= now &&
                        !db.CredentialChallenges.Any(c => c.SessionId == s.Id))
                    .ExecuteDeleteAsync(stoppingToken);
                var cutoff = now.UtcDateTime.AddDays(-2);
                await db.Users.Where(u => u.State == AccountState.Pending && u.NormalizedEmail != null &&
                        !u.EmailConfirmed && u.PasswordHash == null && EF.Property<DateTime>(u, "CreatedAt") < cutoff &&
                        !db.AccountChallenges.Any(c => c.UserId == u.Id) &&
                        !db.AccountSessions.Any(s => s.UserId == u.Id) && !db.AccountAudits.Any(a => a.UserId == u.Id) &&
                        !db.TenantMembers.Any(m => m.UserId == u.Id) && !db.Tenants.Any(t => t.ProvisionedForUserId == u.Id))
                    .ExecuteDeleteAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Account cleanup failed ({ErrorType})", ex.GetType().Name);
            }
        }
    }
}
