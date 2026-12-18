using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Infrastructure.Accounts;

// The random account id also provides a stable internal Identity username.
public sealed class IdentityUserStore(AccountsDbContext db) :
    IUserEmailStore<User>, IUserPasswordStore<User>, IUserSecurityStampStore<User>, IUserLockoutStore<User>
{
    public void Dispose() { }

    public Task<string> GetUserIdAsync(User user, CancellationToken ct) => Task.FromResult(user.Id.ToString());
    public Task<string?> GetUserNameAsync(User user, CancellationToken ct) => Task.FromResult<string?>(user.Id.ToString("N"));
    public Task SetUserNameAsync(User user, string? value, CancellationToken ct) =>
        value == user.Id.ToString("N") ? Task.CompletedTask : throw new NotSupportedException();
    public Task<string?> GetNormalizedUserNameAsync(User user, CancellationToken ct) =>
        Task.FromResult<string?>(user.Id.ToString("N").ToUpperInvariant());
    public Task SetNormalizedUserNameAsync(User user, string? value, CancellationToken ct) =>
        value == user.Id.ToString("N").ToUpperInvariant() ? Task.CompletedTask : throw new NotSupportedException();
    public Task<User?> FindByNameAsync(string value, CancellationToken ct) => FindByIdAsync(value, ct);
    public Task<User?> FindByIdAsync(string id, CancellationToken ct) =>
        Guid.TryParse(id, out var key) ? db.Users.SingleOrDefaultAsync(u => u.Id == key, ct) : Task.FromResult<User?>(null);

    public async Task<IdentityResult> CreateAsync(User user, CancellationToken ct)
    {
        db.Users.Add(user);
        return await SaveAsync(ct);
    }

    public Task<IdentityResult> UpdateAsync(User user, CancellationToken ct) => SaveAsync(ct);

    // Account deletion follows the application lifecycle and its FK restrictions.
    public Task<IdentityResult> DeleteAsync(User user, CancellationToken ct) => throw new NotSupportedException();

    private async Task<IdentityResult> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return IdentityResult.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure());
        }
    }

    public Task<User?> FindByEmailAsync(string value, CancellationToken ct) =>
        db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == value, ct);
    public Task<string?> GetEmailAsync(User user, CancellationToken ct) => Task.FromResult(user.Email);
    public Task SetEmailAsync(User user, string? value, CancellationToken ct)
    {
        user.Email = value;
        return Task.CompletedTask;
    }
    public Task<string?> GetNormalizedEmailAsync(User user, CancellationToken ct) => Task.FromResult(user.NormalizedEmail);
    public Task SetNormalizedEmailAsync(User user, string? value, CancellationToken ct)
    {
        user.NormalizedEmail = value;
        return Task.CompletedTask;
    }
    public Task<bool> GetEmailConfirmedAsync(User user, CancellationToken ct) => Task.FromResult(user.EmailConfirmed);
    public Task SetEmailConfirmedAsync(User user, bool value, CancellationToken ct)
    {
        user.EmailConfirmed = value;
        return Task.CompletedTask;
    }
    public Task<string?> GetPasswordHashAsync(User user, CancellationToken ct) => Task.FromResult(user.PasswordHash);
    public Task<bool> HasPasswordAsync(User user, CancellationToken ct) => Task.FromResult(user.PasswordHash is not null);
    public Task SetPasswordHashAsync(User user, string? value, CancellationToken ct)
    {
        user.PasswordHash = value;
        return Task.CompletedTask;
    }
    public Task<string?> GetSecurityStampAsync(User user, CancellationToken ct) => Task.FromResult(user.SecurityStamp);
    public Task SetSecurityStampAsync(User user, string value, CancellationToken ct)
    {
        user.SecurityStamp = value;
        return Task.CompletedTask;
    }
    public Task<DateTimeOffset?> GetLockoutEndDateAsync(User user, CancellationToken ct) => Task.FromResult(user.LockoutEnd);
    public Task SetLockoutEndDateAsync(User user, DateTimeOffset? value, CancellationToken ct)
    {
        user.LockoutEnd = value;
        return Task.CompletedTask;
    }
    public Task<int> GetAccessFailedCountAsync(User user, CancellationToken ct) => Task.FromResult(user.AccessFailedCount);
    public Task<int> IncrementAccessFailedCountAsync(User user, CancellationToken ct) => Task.FromResult(++user.AccessFailedCount);
    public Task ResetAccessFailedCountAsync(User user, CancellationToken ct)
    {
        user.AccessFailedCount = 0;
        return Task.CompletedTask;
    }
    public Task<bool> GetLockoutEnabledAsync(User user, CancellationToken ct) => Task.FromResult(true);
    public Task SetLockoutEnabledAsync(User user, bool enabled, CancellationToken ct) =>
        enabled ? Task.CompletedTask : throw new NotSupportedException();
}
