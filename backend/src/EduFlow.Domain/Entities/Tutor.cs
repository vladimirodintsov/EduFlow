namespace EduFlow.Domain.Entities;

/// <summary>Legacy API profile sharing the membership key. No login credentials.</summary>
public class Tutor : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public TenantMember Member { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public long? TelegramChatId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
