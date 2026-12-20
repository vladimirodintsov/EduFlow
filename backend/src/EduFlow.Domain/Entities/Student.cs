namespace EduFlow.Domain.Entities;

/// <summary>Карточка ученика. Минимум полей: имя, контакт, стоимость занятия.</summary>
public class Student : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TutorId { get; set; }
    public Tutor? Tutor { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Ссылка или ник в Telegram, например @ivan или https://t.me/ivan.</summary>
    public string Contact { get; set; } = string.Empty;
    /// <summary>Стоимость одного занятия, руб.</summary>
    public decimal LessonPrice { get; set; }
    /// <summary>Включено ли для ученика правило отмен (выключается индивидуально).</summary>
    public bool CancellationRuleEnabled { get; set; } = true;
    /// <summary>Индивидуальный порог отмены в часах; null — использовать настройку преподавателя.</summary>
    public int? CancelCutoffHours { get; set; }
    /// <summary>Привязанный Telegram-чат ученика/родителя (после активации инвайт-ссылки).</summary>
    public long? TelegramChatId { get; set; }
    public DateTime? TelegramVerifiedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
