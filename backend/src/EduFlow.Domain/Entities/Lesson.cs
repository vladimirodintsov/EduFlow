using EduFlow.Domain.Enums;

namespace EduFlow.Domain.Entities;

/// <summary>Конкретное занятие в календарной сетке расписания.</summary>
public class Lesson : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TutorId { get; set; }
    public Tutor? Tutor { get; set; }
    public Guid StudentId { get; set; }
    public Student? Student { get; set; }
    /// <summary>Если создано из недельного шаблона — id шаблона.</summary>
    public Guid? TemplateId { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; }
    public int DurationMinutes { get; set; } = 60;
    public LessonStatus Status { get; set; } = LessonStatus.Confirmed;
    public Recurrence Recurrence { get; set; } = Recurrence.Once;
    /// <summary>До какой даты генерировались повторы (Weekly).</summary>
    public DateOnly? RepeatUntil { get; set; }
    /// <summary>Комментарий ученика при заявке на слот (Pending).</summary>
    public string? RequestNote { get; set; }
    public string? CancelledBy { get; set; }
    public string? CancelReason { get; set; }
    /// <summary>Флаг отправки напоминаний, чтобы бот не дублировал.</summary>
    public bool Reminder24Sent { get; set; }
    public bool Reminder1Sent { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
