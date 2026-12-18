using System.Security.Cryptography;
using System.Text;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Identity;

namespace EduFlow.Api.Accounts;

internal sealed class CompromisedPasswordValidator : IPasswordValidator<User>
{
    private readonly HashSet<string> hashes = new(StringComparer.OrdinalIgnoreCase)
    {
        Digest("123456789012"), Digest("1234567890123456"), Digest("passwordpassword"),
        Digest("Password1234"), Digest("Password123!"), Digest("qwertyuiop123"), Digest("qwerty123456"),
        Digest("qwertyqwerty"), Digest("iloveyou1234"), Digest("adminadmin123"), Digest("letmeinletmein")
    };

    public CompromisedPasswordValidator(IConfiguration configuration)
    {
        if (configuration["Accounts:CompromisedPasswordsFile"] is not { Length: > 0 } path)
            return;

        foreach (var hash in File.ReadLines(path))
        {
            if (!AccountSecret.IsValid(hash))
                throw new InvalidOperationException("Expected one SHA-256 hex digest per line in the password blocklist.");
            hashes.Add(hash);
        }
    }

    public Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user, string? password) =>
        Task.FromResult(password is not null && hashes.Contains(Digest(password))
            ? IdentityResult.Failed(new IdentityError { Code = "CompromisedPassword" })
            : IdentityResult.Success);

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
