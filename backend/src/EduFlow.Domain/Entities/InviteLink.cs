namespace EduFlow.Domain.Entities;

/// <summary>Инвайт-ссылка для привязки Telegram-чата ученика к его карточке.</summary>
public class InviteLink : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TutorId { get; set; }
    public Guid StudentId { get; set; }
    public Student? Student { get; set; }
    public string Code { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public bool Used { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
