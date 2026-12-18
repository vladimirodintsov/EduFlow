namespace EduFlow.Domain.Entities;

public enum AccountState { Pending, Active, Blocked }
public enum ChallengePurpose { ConfirmEmail, ResetPassword, LinkEmail }

public class User
{
    public Guid Id { get; set; }
    public string? Email { get; set; }
    public string? NormalizedEmail { get; set; }
    public bool EmailConfirmed { get; set; }
    public string? PasswordHash { get; set; }
    public string? SecurityStamp { get; set; }
    public AccountState State { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }
    public int AccessFailedCount { get; set; }
}

public class AccountChallenge
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public ChallengePurpose Purpose { get; set; }
    public required string TokenHash { get; set; }
    public required string BrowserHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

public class AccountSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public required string SecurityStamp { get; set; }
    public required string Device { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ActiveTenantId { get; set; }
    public Guid? ActiveMemberId { get; set; }
    public long WorkspaceVersion { get; set; }
}

public class AccountAudit
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public required string Action { get; set; }
    public string? PendingNoticeEmail { get; set; }
    public DateTimeOffset? NoticeRetryAt { get; set; }
}
