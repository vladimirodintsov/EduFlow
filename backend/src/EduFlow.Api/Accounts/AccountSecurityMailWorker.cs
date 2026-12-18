using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Api.Accounts;

internal sealed class AccountSecurityMailWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<AccountSecurityMailWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
                var mail = scope.ServiceProvider.GetRequiredService<IAccountMail>();
                var now = clock.GetUtcNow();
                var cutoff = now.AddDays(-7);
                await db.AccountAudits.Where(a => a.PendingNoticeEmail != null && a.OccurredAt <= cutoff)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.PendingNoticeEmail, (string?)null)
                        .SetProperty(a => a.NoticeRetryAt, (DateTimeOffset?)null), stoppingToken);
                if (!mail.Available)
                    continue;

                // Claim one durable notification per transaction and leave failed addresses for a later retry.
                await using var tx = await db.Database.BeginTransactionAsync(stoppingToken);
                var notices = await db.AccountAudits.FromSqlInterpolated($"""
                    SELECT * FROM "AccountAudits"
                    WHERE "PendingNoticeEmail" IS NOT NULL AND "OccurredAt" > {cutoff}
                        AND ("NoticeRetryAt" IS NULL OR "NoticeRetryAt" <= {now})
                    ORDER BY "OccurredAt", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).ToListAsync(stoppingToken);
                if (notices.SingleOrDefault() is not { } notice)
                    continue;

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    await mail.SendSecurityNoticeAsync(notice.PendingNoticeEmail!, timeout.Token);
                    notice.PendingNoticeEmail = null;
                    notice.NoticeRetryAt = null;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    notice.NoticeRetryAt = now.AddMinutes(15);
                    log.LogWarning("Account security notice delivery failed ({ErrorType})", ex.GetType().Name);
                }
                await db.SaveChangesAsync(stoppingToken);
                await tx.CommitAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Account security notice delivery failed ({ErrorType})", ex.GetType().Name);
            }
        }
    }
}
