namespace EduFlow.Domain.Entities;

/// <summary>Недельный шаблон свободных слотов преподавателя. Новый ученик выбирает слот отсюда и присылает на согласование.</summary>
public class ScheduleTemplate : ITenantRecord
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TutorId { get; set; }
    public Tutor? Tutor { get; set; }
    /// <summary>День недели: 0 = понедельник … 6 = воскресенье.</summary>
    public int DayOfWeek { get; set; }
    public TimeOnly StartTime { get; set; }
    public int DurationMinutes { get; set; } = 60;
    /// <summary>Занят ли слот навсегда (например, занятый урок вне системы).</summary>
    public bool IsBlocked { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
