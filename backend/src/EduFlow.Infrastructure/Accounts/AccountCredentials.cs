using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace EduFlow.Infrastructure.Accounts;

public sealed record CredentialContext(string BrowserHash, Guid? UserId, Guid? SessionId);
public sealed record CredentialSession(string Token, DateTimeOffset ExpiresAt);
public enum CredentialChange { LinkTelegram, LinkEmail, UnlinkTelegram, UnlinkEmail }

public sealed class AccountCredentials(AccountsDbContext db, AccountSessions sessions, UserManager<User> users,
    TimeProvider clock)
{
    public static readonly TimeSpan OidcLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan FreshLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan EmailLifetime = TimeSpan.FromHours(24);

    public async Task<bool> StartTelegramAsync(CredentialContext context, CredentialPurpose purpose,
        string state, string protectedVerifier, string nonceHash, string? freshProof, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (purpose is CredentialPurpose.TelegramLink or CredentialPurpose.TelegramReauthenticate)
        {
            if (context.UserId is not Guid userId || context.SessionId is not Guid sessionId ||
                await sessions.FindActiveAsync(userId, sessionId, now, ct) is null)
                return false;

            if (purpose == CredentialPurpose.TelegramLink &&
                !await Proof(context, CredentialPurpose.FreshEmail, freshProof, now).AnyAsync(ct))
                return false;
        }
        else if (context.SessionId is not null || purpose is not (CredentialPurpose.TelegramLogin or CredentialPurpose.TelegramRecovery))
            return false;

        var challenge = NewChallenge(context, purpose, state, now, OidcLifetime);
        challenge.ProtectedVerifier = protectedVerifier;
        challenge.NonceHash = nonceHash;
        db.CredentialChallenges.Add(challenge);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<CredentialChallenge?> TakeTelegramStateAsync(CredentialContext context, CredentialPurpose purpose,
        string state, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var query = Proof(context, purpose, state, now).Where(c => c.ProtectedVerifier != null && c.NonceHash != null);
        var challenge = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        // Burn state before contacting the token endpoint. Failed exchanges require a new flow.
        if (challenge is null || await query.ExecuteUpdateAsync(u => u.SetProperty(c => c.UsedAt, now)
                .SetProperty(c => c.ProtectedVerifier, (string?)null).SetProperty(c => c.NonceHash, (string?)null), ct) != 1)
            return null;
        return challenge;
    }

    public async Task<CredentialSession?> TelegramLoginAsync(string issuer, string subject, string device,
        string? previousToken, DateTimeOffset deadline, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Serialize first sign-ins for the subject while the unique index arbitrates collisions with linking.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({issuer + "\n" + subject}, 0))
            """, ct);
        var login = await FindLogin(issuer, subject).SingleOrDefaultAsync(ct);
        User? user;
        if (login is null)
        {
            user = new User { Id = Guid.NewGuid(), State = AccountState.Active, SecurityStamp = AccountSecret.Generate() };
            db.Users.Add(user);
            db.TelegramLogins.Add(new TelegramLogin { UserId = user.Id, Issuer = issuer, Subject = subject });
        }
        else
        {
            user = await sessions.LockUserAsync(login.UserId, ct);
            if (user is not { State: AccountState.Active } ||
                !await FindLogin(issuer, subject).AnyAsync(l => l.Id == login.Id, ct))
                return null;
        }

        var now = clock.GetUtcNow();
        if (deadline <= now)
            return null;
        await sessions.RevokeTokenAsync(previousToken, now, ct);
        var token = sessions.Create(user, device, now);
        sessions.Audit(user.Id, "telegram.login", now);
        return await SaveAsync(tx, ct) ? new(token, now + AccountSessions.AbsoluteLifetime) : null;
    }

    public async Task<string?> TelegramProofAsync(CredentialContext context, CredentialChallenge state,
        string issuer, string subject, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var login = await FindLogin(issuer, subject).SingleOrDefaultAsync(ct);
        var userId = context.UserId ?? login?.UserId;
        if (userId is null || await sessions.LockUserAsync(userId.Value, ct) is not { State: AccountState.Active })
            return null;

        var now = clock.GetUtcNow();
        if (state.ExpiresAt <= now || (context.SessionId is Guid sessionId &&
            await sessions.FindActiveAsync(userId.Value, sessionId, now, ct) is null))
            return null;

        if (state.Purpose == CredentialPurpose.TelegramLink)
        {
            if (login is not null || await db.TelegramLogins.AnyAsync(l => l.UserId == userId, ct))
                return null;
        }
        else if (login is null || login.UserId != userId ||
            !await FindLogin(issuer, subject).AnyAsync(l => l.Id == login.Id, ct))
            return null;

        var proofPurpose = state.Purpose switch
        {
            CredentialPurpose.TelegramRecovery => CredentialPurpose.RecoveryProof,
            CredentialPurpose.TelegramReauthenticate => CredentialPurpose.FreshTelegram,
            CredentialPurpose.TelegramLink => CredentialPurpose.TelegramLinkProof,
            _ => throw new InvalidOperationException("Unexpected Telegram proof purpose.")
        };
        var secret = AccountSecret.Generate();
        var proof = NewChallenge(context, proofPurpose, secret, now,
            proofPurpose == CredentialPurpose.FreshTelegram ? FreshLifetime : state.ExpiresAt - now);
        proof.UserId = userId;
        proof.LoginId = login?.Id;
        if (proofPurpose == CredentialPurpose.TelegramLinkProof)
            proof.Target = subject;
        db.CredentialChallenges.Add(proof);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return secret;
    }

    public async Task<CredentialSession?> RecoverAsync(CredentialContext context, string token, string device,
        string? previousToken, CancellationToken ct)
    {
        if (context.UserId is not null || !AccountSecret.IsValid(token))
            return null;

        var hash = AccountSecret.HashText(token);
        var query = db.CredentialChallenges.Where(c => c.TokenHash == hash && c.BrowserHash == context.BrowserHash &&
            c.SessionId == null && c.Purpose == CredentialPurpose.RecoveryProof && c.UsedAt == null);
        var proof = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        if (proof?.UserId is not Guid userId || proof.LoginId is not Guid loginId)
            return null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await sessions.LockUserAsync(userId, ct);
        var now = clock.GetUtcNow();
        if (user is not { State: AccountState.Active } ||
            !await db.TelegramLogins.AnyAsync(l => l.Id == loginId && l.UserId == userId, ct) ||
            !await ConsumeAsync(query.Where(c => c.ExpiresAt > now), now, ct))
            return null;

        await InvalidateAsync(user, now, ct);
        await sessions.RevokeTokenAsync(previousToken, now, ct);
        var session = sessions.Create(user, device, now);
        sessions.Audit(user.Id, "telegram.recovery", now, ConfirmedEmail(user));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(session, now + AccountSessions.AbsoluteLifetime);
    }

    public async Task<string?> ReauthenticateEmailAsync(CredentialContext context, string password, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (user, session) = await LockCurrentAsync(context, ct);
        if (session is null || user is not { EmailConfirmed: true, PasswordHash: not null } ||
            await users.IsLockedOutAsync(user))
            return null;

        if (!await users.CheckPasswordAsync(user, password))
        {
            if (!(await users.AccessFailedAsync(user)).Succeeded)
                throw new InvalidOperationException("Could not update account lockout.");
            sessions.Audit(user.Id, "email.reauthentication.denied", clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        }

        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded)
            throw new InvalidOperationException("Could not reset account lockout.");
        var secret = AccountSecret.Generate();
        db.CredentialChallenges.Add(NewChallenge(context, CredentialPurpose.FreshEmail, secret,
            clock.GetUtcNow(), FreshLifetime));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return secret;
    }

    public async Task<IssuedChallenge?> IssueEmailAsync(CredentialContext context, string address, string proof,
        CancellationToken ct)
    {
        var normalized = users.NormalizeEmail(address)!;
        if (normalized.Length > 254)
            return null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (user, session) = await LockCurrentAsync(context, ct);
        var now = clock.GetUtcNow();
        if (session is null || user!.Email is not null ||
            !await Proof(context, CredentialPurpose.FreshTelegram, proof, now).AnyAsync(ct) ||
            await db.Users.AnyAsync(u => u.NormalizedEmail == normalized, ct))
            return null;

        var since = now.AddMinutes(-15);
        if (await db.CredentialChallenges.CountAsync(c => c.UserId == user.Id && c.Purpose == CredentialPurpose.LinkEmail &&
            c.IssuedAt > since, ct) >= 3)
            return null;

        var secret = AccountSecret.Generate();
        var challenge = NewChallenge(context, CredentialPurpose.LinkEmail, secret, now, EmailLifetime);
        challenge.Target = address;
        db.CredentialChallenges.Add(challenge);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(address, secret);
    }

    public async Task<CredentialSession?> ChangeAsync(CredentialContext context, CredentialChange change,
        string freshProof, string? newProof, string? password, string telegramIssuer, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (user, session) = await LockCurrentAsync(context, ct);
        if (user is null || session is null)
            return null;

        var now = clock.GetUtcNow();
        var telegram = await db.TelegramLogins.SingleOrDefaultAsync(l => l.UserId == user.Id, ct);
        var email = ConfirmedEmail(user);
        var freshPurpose = change is CredentialChange.LinkTelegram or CredentialChange.UnlinkTelegram
            ? CredentialPurpose.FreshEmail : CredentialPurpose.FreshTelegram;
        var fresh = Proof(context, freshPurpose, freshProof, now);
        if (freshPurpose == CredentialPurpose.FreshEmail ? email is null : telegram is null)
            return null;
        if (freshPurpose == CredentialPurpose.FreshTelegram)
            fresh = fresh.Where(c => c.LoginId == telegram!.Id);
        if (!await ConsumeAsync(fresh, now, ct))
            return null;

        switch (change)
        {
            case CredentialChange.LinkTelegram:
                var link = await TakeProofAsync(context, CredentialPurpose.TelegramLinkProof, newProof, now, ct);
                if (telegram is not null || link?.Target is not { } subject ||
                    await FindLogin(telegramIssuer, subject).AnyAsync(ct))
                    return null;
                db.TelegramLogins.Add(new TelegramLogin { UserId = user.Id, Issuer = telegramIssuer, Subject = subject });
                break;

            case CredentialChange.LinkEmail:
                var verified = await TakeProofAsync(context, CredentialPurpose.LinkEmail, newProof, now, ct);
                if (user.Email is not null || verified?.Target is not { } address || password is null)
                    return null;
                user.Email = address;
                user.NormalizedEmail = users.NormalizeEmail(address);
                user.EmailConfirmed = true;
                if (await db.Users.AnyAsync(u => u.NormalizedEmail == user.NormalizedEmail, ct) ||
                    !await TryAddPasswordAsync(user, password))
                    return null;
                break;

            case CredentialChange.UnlinkTelegram:
                if (telegram is null)
                    return null;
                db.TelegramLogins.Remove(telegram);
                break;

            case CredentialChange.UnlinkEmail:
                if (email is null)
                    return null;
                user.EmailConfirmed = false;
                user.Email = user.NormalizedEmail = user.PasswordHash = null;
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }

        await InvalidateAsync(user, now, ct);
        var token = sessions.Create(user, session.Device, now, session);
        var action = change switch
        {
            CredentialChange.LinkTelegram => "telegram.linked",
            CredentialChange.LinkEmail => "email.linked",
            CredentialChange.UnlinkTelegram => "telegram.unlinked",
            CredentialChange.UnlinkEmail => "email.unlinked",
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        sessions.Audit(user.Id, action, now, email);
        return await SaveAsync(tx, ct) ? new(token, session.ExpiresAt) : null;
    }

    public async Task<CredentialMethods> MethodsAsync(Guid userId, CancellationToken ct)
    {
        var email = await db.Users.AnyAsync(u => u.Id == userId && u.EmailConfirmed && u.PasswordHash != null, ct);
        var telegram = await db.TelegramLogins.AnyAsync(l => l.UserId == userId, ct);
        var notices = await db.AccountAudits.Where(a => a.UserId == userId && (a.Action == "telegram.linked" ||
                a.Action == "email.linked" || a.Action == "telegram.unlinked" || a.Action == "email.unlinked" ||
                a.Action == "telegram.recovery"))
            .OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id).Take(20)
            .Select(a => new CredentialNotice(a.Action, a.OccurredAt)).ToListAsync(ct);
        return new(email, telegram, notices);
    }

    private async Task InvalidateAsync(User user, DateTimeOffset now, CancellationToken ct)
    {
        user.SecurityStamp = AccountSecret.Generate();
        await sessions.RevokeAsync(user.Id, null, now, ct);
        // A reset issued for a prior email must not survive unlinking and re-linking.
        await db.AccountChallenges.Where(c => c.UserId == user.Id && c.UsedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.UsedAt, now), ct);
        await db.CredentialChallenges.Where(c => c.UserId == user.Id && c.UsedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.UsedAt, now)
                .SetProperty(c => c.ProtectedVerifier, (string?)null).SetProperty(c => c.NonceHash, (string?)null), ct);
    }

    private async Task<(User? User, AccountSession? Session)> LockCurrentAsync(CredentialContext context, CancellationToken ct)
    {
        if (context.UserId is not Guid userId || context.SessionId is not Guid sessionId)
            return (null, null);
        var user = await sessions.LockUserAsync(userId, ct);
        var session = await sessions.FindActiveAsync(userId, sessionId, clock.GetUtcNow(), ct);
        return (user, session);
    }

    private IQueryable<TelegramLogin> FindLogin(string issuer, string subject) =>
        db.TelegramLogins.AsNoTracking().Where(l => l.Issuer == issuer && l.Subject == subject);

    private IQueryable<CredentialChallenge> Proof(CredentialContext context, CredentialPurpose purpose, string? token,
        DateTimeOffset now)
    {
        if (!AccountSecret.IsValid(token))
            return db.CredentialChallenges.Where(_ => false);
        var hash = AccountSecret.HashText(token!);
        return db.CredentialChallenges.Where(c => c.TokenHash == hash && c.BrowserHash == context.BrowserHash &&
            c.UserId == context.UserId && c.SessionId == context.SessionId && c.Purpose == purpose &&
            c.UsedAt == null && c.ExpiresAt > now);
    }

    private async Task<CredentialChallenge?> TakeProofAsync(CredentialContext context, CredentialPurpose purpose, string? token,
        DateTimeOffset now, CancellationToken ct)
    {
        var query = Proof(context, purpose, token, now);
        var challenge = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        return challenge is not null && await ConsumeAsync(query, now, ct) ? challenge : null;
    }

    private static async Task<bool> ConsumeAsync(IQueryable<CredentialChallenge> query, DateTimeOffset now, CancellationToken ct) =>
        await query.ExecuteUpdateAsync(u => u.SetProperty(c => c.UsedAt, now), ct) == 1;

    private static CredentialChallenge NewChallenge(CredentialContext context, CredentialPurpose purpose, string secret,
        DateTimeOffset now, TimeSpan lifetime) => new()
    {
        UserId = context.UserId, SessionId = context.SessionId, Purpose = purpose,
        BrowserHash = context.BrowserHash, TokenHash = AccountSecret.HashText(secret),
        IssuedAt = now, ExpiresAt = now + lifetime
    };

    private static string? ConfirmedEmail(User user) => user.EmailConfirmed && user.PasswordHash is not null ? user.Email : null;

    private async Task<bool> TryAddPasswordAsync(User user, string password)
    {
        try
        {
            return (await users.AddPasswordAsync(user, password)).Succeeded;
        }
        catch (DbUpdateException ex) when (IsCredentialConflict(ex))
        {
            return false;
        }
    }

    private async Task<bool> SaveAsync(IDbContextTransaction tx, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (IsCredentialConflict(ex))
        {
            return false;
        }
    }

    private static bool IsCredentialConflict(DbUpdateException ex) => ex.InnerException is PostgresException
    {
        SqlState: PostgresErrorCodes.UniqueViolation,
        ConstraintName: "IX_TelegramLogins_Issuer_Subject" or "IX_TelegramLogins_UserId" or "IX_Users_NormalizedEmail"
    };
}

public sealed record CredentialNotice(string Action, DateTimeOffset OccurredAt);
public sealed record CredentialMethods(bool Email, bool Telegram, List<CredentialNotice> SecurityNotices);
