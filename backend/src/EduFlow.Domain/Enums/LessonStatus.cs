namespace EduFlow.Domain.Enums;

/// <summary>Статус конкретного занятия в расписании.</summary>
public enum LessonStatus
{
    Scheduled = 0,   // запланировано
    Pending = 1,     // ученик выбрал слот, ждёт согласования преподавателем
    Confirmed = 2,   // подтверждено
    Completed = 3,   // проведено (подтвердил преподаватель)
    Cancelled = 4,   // отменено
}
