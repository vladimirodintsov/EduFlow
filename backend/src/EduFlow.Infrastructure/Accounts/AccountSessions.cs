using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Accounts;

public sealed class AccountSessions(AppDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromHours(12);

    public async Task<AccountSession?> AuthenticateAsync(string? token, CancellationToken ct)
    {
        if (!AccountSecret.IsValid(token))
            return null;

        var hash = AccountSecret.Hash(token!);
        var now = clock.GetUtcNow();
        var query = Active(now).Where(s => s.TokenHash == hash);
        var session = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        if (session is null)
            return null;

        // Keep last-seen monotonic when requests finish in a different order.
        var updated = await query.ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSeenAt,
            s => s.LastSeenAt < now ? now : s.LastSeenAt), ct);
        return updated == 1 ? session : null;
    }

    public Task<List<DeviceSession>> ListAsync(Guid userId, Guid currentId, CancellationToken ct) =>
        Active(clock.GetUtcNow()).Where(s => s.UserId == userId).OrderByDescending(s => s.LastSeenAt)
            .Select(s => new DeviceSession(s.Id, s.Device, s.StartedAt, s.LastSeenAt, s.ExpiresAt, s.Id == currentId))
            .ToListAsync(ct);

    public async Task RevokeDeviceAsync(Guid userId, Guid sessionId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(userId, ct);
        var now = clock.GetUtcNow();
        if (await RevokeAsync(userId, sessionId, now, ct) != 0)
        {
            Audit(userId, "session.revoked", now);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public Task<int> RevokeAsync(Guid userId, Guid? sessionId, DateTimeOffset now, CancellationToken ct) =>
        db.AccountSessions.Where(s => s.UserId == userId && s.RevokedAt == null &&
                (sessionId == null || s.Id == sessionId))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now), ct);

    public string Create(User user, string device, DateTimeOffset now, AccountSession? previous = null)
    {
        var token = AccountSecret.Generate();
        db.AccountSessions.Add(new AccountSession
        {
            UserId = user.Id, TokenHash = AccountSecret.Hash(token), SecurityStamp = user.SecurityStamp!,
            Device = device, StartedAt = previous?.StartedAt ?? now, LastSeenAt = now,
            ExpiresAt = previous?.ExpiresAt ?? now + AbsoluteLifetime
        });
        return token;
    }

    public async Task<TeacherWorkspace?> BecomeTeacherAsync(Guid userId, Guid sessionId, string name, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockUserAsync(userId, ct);
        var now = clock.GetUtcNow();
        var session = await Active(now).AsNoTracking().SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, ct);
        if (user is null || session is null)
            return null;

        var existing = await db.Tenants
            .Where(t => t.ProvisionedForUserId == userId)
            .Select(t => new
            {
                t.Id,
                t.State,
                HasActiveOwner = db.TenantMembers.Any(m => m.TenantId == t.Id &&
                    m.UserId == userId && m.Role == MemberRole.Owner && m.State == MemberState.Active)
            })
            .SingleOrDefaultAsync(ct);
        if (existing is not null)
            return existing.State == TenantState.Active && existing.HasActiveOwner
                ? new(existing.Id, null, null)
                : null;

        // A3 requires a Draft, then its active Owner, then the Active transition.
        var tenant = new Tenant { Id = Guid.NewGuid(), Name = name, ProvisionedForUserId = userId };
        db.TenantMembers.Add(new TenantMember
        {
            Tenant = tenant, UserId = userId, Role = MemberRole.Owner, State = MemberState.Active
        });
        if (await RevokeAsync(userId, sessionId, now, ct) != 1)
            return null;

        var token = Create(user, session.Device, now, session);
        Audit(userId, "workspace.created", now);
        await db.SaveChangesAsync(ct);
        tenant.State = TenantState.Active;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(tenant.Id, token, session.ExpiresAt);
    }

    public Task<List<WorkspaceMembership>> MembershipsAsync(Guid userId, CancellationToken ct) =>
        db.TenantMembers.Where(m => m.UserId == userId && m.State == MemberState.Active &&
                m.Tenant.State == TenantState.Active)
            .OrderBy(m => m.Id)
            .Select(m => new WorkspaceMembership(m.Id, m.TenantId, m.Tenant.Name, m.Role.ToString()))
            .ToListAsync(ct);

    internal async Task<User?> LockUserAsync(Guid userId, CancellationToken ct) =>
        (await db.Users.FromSqlInterpolated($"""
            SELECT * FROM "Users" WHERE "Id" = {userId} FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();

    internal void Audit(Guid userId, string action, DateTimeOffset now, string? noticeEmail = null) =>
        db.AccountAudits.Add(new AccountAudit
        {
            UserId = userId, Action = action, OccurredAt = now, PendingNoticeEmail = noticeEmail
        });

    internal Task<AccountSession?> FindActiveAsync(Guid userId, Guid sessionId, DateTimeOffset now, CancellationToken ct) =>
        Active(now).AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId && s.Id == sessionId, ct);

    internal Task<int> RevokeTokenAsync(string? token, DateTimeOffset now, CancellationToken ct)
    {
        if (!AccountSecret.IsValid(token))
            return Task.FromResult(0);
        var hash = AccountSecret.Hash(token!);
        return db.AccountSessions.Where(s => s.TokenHash == hash && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);
    }

    private IQueryable<AccountSession> Active(DateTimeOffset now)
    {
        var idleCutoff = now - IdleLifetime;
        return db.AccountSessions.Where(s => s.RevokedAt == null && s.ExpiresAt > now &&
            s.LastSeenAt > idleCutoff && db.Users.Any(u => u.Id == s.UserId && u.State == AccountState.Active &&
                u.SecurityStamp == s.SecurityStamp && ((u.EmailConfirmed && u.PasswordHash != null) ||
                    db.TelegramLogins.Any(l => l.UserId == u.Id))));
    }
}

public sealed record DeviceSession(Guid Id, string Device, DateTimeOffset StartedAt, DateTimeOffset LastSeenAt,
    DateTimeOffset ExpiresAt, bool Current);
public sealed record TeacherWorkspace(Guid TenantId, string? Token, DateTimeOffset? ExpiresAt);
public sealed record WorkspaceMembership(Guid MembershipId, Guid TenantId, string Name, string Role);
