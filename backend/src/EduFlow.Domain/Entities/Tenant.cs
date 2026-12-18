namespace EduFlow.Domain.Entities;

public interface ITenantRecord
{
    Guid Id { get; }
    Guid TenantId { get; }
}

// A4 will extend this same UUID identity and table with Identity fields.
public class User
{
    public Guid Id { get; set; }
}

public enum TenantState { Draft, Active, Closed }
public enum MemberRole { Owner, Teacher }
public enum MemberState { Active, Revoked }

public class Tenant
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public string CurrencyCode { get; set; } = "RUB";
    public string Zone { get; set; } = "Etc/UTC";
    public int CutoffHours { get; set; } = 24;
    public int LateFeeMode { get; set; }
    public int NoShowPct { get; set; }
    public TimeSpan RequestTTL { get; set; } = TimeSpan.FromHours(2);
    public TenantState State { get; set; }
}

public class TenantMember : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public required MemberRole Role { get; set; }
    public required MemberState State { get; set; }
}
