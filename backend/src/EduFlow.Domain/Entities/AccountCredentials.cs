namespace EduFlow.Domain.Entities;

public enum CredentialPurpose
{
    TelegramLogin, TelegramRecovery, TelegramLink, TelegramReauthenticate,
    RecoveryProof, TelegramLinkProof, FreshTelegram, FreshEmail, LinkEmail
}

public sealed class TelegramLogin
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
}

public sealed class CredentialChallenge
{
    public Guid Id { get; set; }
    public Guid? UserId { get; set; }
    public Guid? SessionId { get; set; }
    public CredentialPurpose Purpose { get; set; }
    public required string TokenHash { get; set; }
    public required string BrowserHash { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public string? Target { get; set; }
    public Guid? LoginId { get; set; }
    public string? ProtectedVerifier { get; set; }
    public string? NonceHash { get; set; }
}
