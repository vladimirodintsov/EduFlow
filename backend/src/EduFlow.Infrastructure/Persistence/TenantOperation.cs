using EduFlow.Application.Interfaces;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Persistence;

// Construct from trusted job metadata within a worker scope. No HTTP binder or transport uses this type.
public sealed record WorkspaceJob(Guid TenantId, Guid UserId, Guid MemberId, string CorrelationId);

public sealed class TenantOperation(AppDbContext db, AccountsDbContext accounts, AccountSessions sessions)
{
    public async Task<WorkspaceResult> RunSessionAsync(Guid userId, Guid sessionId, long version, string correlationId,
        Func<Task<bool>> operation, CancellationToken ct)
    {
        // Lock in the same order as Accounts revocation, credential changes and workspace selection.
        await using var identity = await accounts.Database.BeginTransactionAsync(ct);
        var session = await sessions.LockActiveAsync(userId, sessionId, ct);
        if (session is null)
            return WorkspaceResult.Unauthenticated;
        if (session.WorkspaceVersion != version)
            return WorkspaceResult.Stale;
        if (session.ActiveTenantId is not { } tenantId || session.ActiveMemberId is not { } memberId)
            return WorkspaceResult.Unavailable;

        return await RunAsync(tenantId, userId, memberId, TenantContextSource.Session, correlationId, operation, ct);
    }

    public async Task<WorkspaceResult> RunJobAsync(WorkspaceJob job, Func<Task<bool>> operation, CancellationToken ct)
    {
        await using var identity = await accounts.Database.BeginTransactionAsync(ct);
        if (await sessions.LockUserAsync(job.UserId, ct) is not { State: AccountState.Active })
            return WorkspaceResult.Forbidden;

        return await RunAsync(job.TenantId, job.UserId, job.MemberId, TenantContextSource.BackgroundJob,
            job.CorrelationId, operation, ct);
    }

    private async Task<WorkspaceResult> RunAsync(Guid tenantId, Guid userId, Guid memberId,
        TenantContextSource source, string correlationId, Func<Task<bool>> operation, CancellationToken ct)
    {
        if (db.TenantContext is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("A workspace operation requires a clean DbContext.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var membership = await WorkspaceMembership.LockAsync(db, userId, memberId, ct);
        if (membership is null || membership.TenantId != tenantId)
            return WorkspaceResult.Unavailable;
        if (membership.Role != nameof(MemberRole.Owner))
            return WorkspaceResult.Forbidden;

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT pg_catalog.set_config('app.tenant_id', {membership.TenantId.ToString()}, true),
                   pg_catalog.set_config('app.actor', {userId.ToString()}, true),
                   pg_catalog.set_config('app.trace', {correlationId}, true)
            """, ct);
        db.TenantContext = new(membership.TenantId, userId, memberId, MemberRole.Owner, source, correlationId);
        try
        {
            if (await operation())
                await transaction.CommitAsync(ct);
            return WorkspaceResult.Allowed;
        }
        finally
        {
            db.TenantContext = null;
            db.ChangeTracker.Clear();
        }
    }
}
