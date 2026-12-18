using System.Security.Cryptography;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EduFlow.Infrastructure.Accounts;

public sealed class AccountService(
    AccountsDbContext db, UserManager<User> users, AccountSessions sessions,
    TimeProvider clock, LoginPadding padding)
{
    public async Task<IssuedChallenge?> IssueAsync(
        string email, string browserHash, ChallengePurpose purpose, CancellationToken ct)
    {
        if (purpose is not (ChallengePurpose.ConfirmEmail or ChallengePurpose.ResetPassword))
            throw new ArgumentOutOfRangeException(nameof(purpose));
        var normalized = users.NormalizeEmail(email)!;
        if (normalized.Length > 254)
            return null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (purpose == ChallengePurpose.ConfirmEmail)
        {
            // PostgreSQL arbitrates concurrent registration of the same normalized address.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Users" ("Id", "Email", "NormalizedEmail", "SecurityStamp", "EmailConfirmed", "AccessFailedCount")
                VALUES ({Guid.NewGuid()}, {email}, {normalized}, {AccountSecret.Generate()}, false, 0)
                ON CONFLICT ("NormalizedEmail") DO NOTHING
                """, ct);
        }
        var user = await LockByEmailAsync(normalized, ct);
        if (user is null || (purpose == ChallengePurpose.ConfirmEmail
                ? user.State != AccountState.Pending || user.EmailConfirmed
                : user.State != AccountState.Active || !user.EmailConfirmed || user.PasswordHash is null))
            return null;

        var now = clock.GetUtcNow();
        var lifetime = purpose == ChallengePurpose.ConfirmEmail ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(15);
        var since = now.AddMinutes(-15);
        if (await db.AccountChallenges.CountAsync(c => c.UserId == user.Id && c.Purpose == purpose &&
                c.ExpiresAt > since + lifetime, ct) >= 3)
            return null;

        var secret = AccountSecret.Generate();
        db.AccountChallenges.Add(new AccountChallenge
        {
            UserId = user.Id, Purpose = purpose, TokenHash = AccountSecret.Hash(secret),
            BrowserHash = browserHash, ExpiresAt = now + lifetime
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(user.Email!, secret);
    }

    public async Task<bool> CompleteAsync(
        string token, string browserHash, string password, ChallengePurpose purpose, CancellationToken ct)
    {
        if (purpose is not (ChallengePurpose.ConfirmEmail or ChallengePurpose.ResetPassword))
            throw new ArgumentOutOfRangeException(nameof(purpose));
        if (!AccountSecret.IsValid(token))
            return false;

        var hash = AccountSecret.Hash(token);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var match = db.AccountChallenges.Where(c => c.TokenHash == hash && c.Purpose == purpose &&
            c.BrowserHash == browserHash && c.UsedAt == null);
        var userId = await match.Select(c => (Guid?)c.UserId).SingleOrDefaultAsync(ct);
        if (userId is null)
            return false;

        var user = await sessions.LockUserAsync(userId.Value, ct);
        if (user is null || (purpose == ChallengePurpose.ConfirmEmail
                ? user.State != AccountState.Pending || user.EmailConfirmed
                : user.State != AccountState.Active || !user.EmailConfirmed || user.PasswordHash is null))
            return false;

        var now = clock.GetUtcNow();
        if (await match.Where(c => c.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), ct) != 1)
            return false;

        IdentityResult result;
        if (purpose == ChallengePurpose.ConfirmEmail)
        {
            user.EmailConfirmed = true;
            user.State = AccountState.Active;
            result = await users.AddPasswordAsync(user, password);
        }
        else
        {
            var identityToken = await users.GeneratePasswordResetTokenAsync(user);
            result = await users.ResetPasswordAsync(user, identityToken, password);
            if (result.Succeeded)
            {
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                await sessions.RevokeAsync(user.Id, null, now, ct);
            }
        }

        if (!result.Succeeded)
            return false;

        await db.AccountChallenges.Where(c => c.UserId == user.Id && c.Purpose == purpose && c.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), ct);
        sessions.Audit(user.Id, purpose == ChallengePurpose.ConfirmEmail ? "email.confirmed" : "password.reset", now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<string?> LoginAsync(
        string email, string password, string device, string? previousToken, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await LockByEmailAsync(users.NormalizeEmail(email)!, ct);
        if (user is not { State: AccountState.Active, EmailConfirmed: true, PasswordHash: not null } ||
            await users.IsLockedOutAsync(user))
        {
            padding.Verify(password);
            return null;
        }

        var now = clock.GetUtcNow();
        if (!await users.CheckPasswordAsync(user, password))
        {
            if (!(await users.AccessFailedAsync(user)).Succeeded)
                throw new InvalidOperationException("Could not update account lockout.");
            sessions.Audit(user.Id, "login.denied", now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        }

        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded)
            throw new InvalidOperationException("Could not reset account lockout.");

        // A browser switching accounts must also lose its old session.
        await sessions.RevokeTokenAsync(previousToken, now, ct);
        var token = sessions.Create(user, device, now);
        sessions.Audit(user.Id, "login.succeeded", now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return token;
    }

    private async Task<User?> LockByEmailAsync(string normalized, CancellationToken ct) =>
        (await db.Users.FromSqlInterpolated($"""
            SELECT * FROM "Users" WHERE "NormalizedEmail" = {normalized} FOR UPDATE
            """).ToListAsync(ct)).SingleOrDefault();
}

public sealed class LoginPadding
{
    private readonly PasswordHasher<User> hasher;
    private readonly User dummy = new();
    private readonly string hash;

    public LoginPadding(IOptions<PasswordHasherOptions> options)
    {
        hasher = new(options);
        hash = hasher.HashPassword(dummy, AccountSecret.Generate());
    }

    public void Verify(string password) => hasher.VerifyHashedPassword(dummy, hash, password);
}

public sealed record IssuedChallenge(string Email, string Token);

public static class AccountSecret
{
    public static string Generate() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public static bool IsValid(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    public static string HashText(string value) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Convert.FromHexString(value)));
}
