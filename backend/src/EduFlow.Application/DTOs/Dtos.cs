using EduFlow.Domain.Enums;
using System.Text.Json.Serialization;

namespace EduFlow.Application.DTOs;

// ---------- Students ----------
public record StudentDto(
    Guid Id, string Name, string Contact, decimal LessonPrice,
    bool CancellationRuleEnabled, int? CancelCutoffHours,
    bool IsLinked, DateTime CreatedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateStudentDto(string Name, string Contact, decimal LessonPrice);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpdateStudentDto(
    string? Name, string? Contact, decimal? LessonPrice,
    bool? CancellationRuleEnabled, int? CancelCutoffHours, bool? IsActive);

// ---------- Schedule templates (слоты преподавателя) ----------
public record TemplateSlotDto(Guid Id, int DayOfWeek, string StartTime, int DurationMinutes, bool IsBlocked);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateTemplateSlotDto(int DayOfWeek, string StartTime, int DurationMinutes, bool IsBlocked);

// ---------- Lessons ----------
public record LessonDto(
    Guid Id, Guid StudentId, string StudentName, DateOnly Date, string StartTime,
    int DurationMinutes, LessonStatus Status, Recurrence Recurrence,
    decimal Price, string? CancelReason, string? CancelledBy);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CreateLessonDto(Guid StudentId, DateOnly Date, string StartTime,
    int DurationMinutes, Recurrence Recurrence, DateOnly? RepeatUntil);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record RescheduleLessonDto(DateOnly Date, string StartTime);

// ---------- Invite links ----------
public record InviteLinkDto(Guid StudentId, string StudentName, string Code, string BotStartLink, DateTime ExpiresAt);

// ---------- Bot-facing contracts (telegram-bot <-> api) ----------
public record BotResolveInviteDto(long ChatId, string Code);
public record BotResolvedInviteDto(Guid StudentId, string StudentName, string TutorName);

public record BotUpcomingLessonsItem(Guid LessonId, Guid StudentId, string StudentName,
    DateOnly Date, string StartTime, int DurationMinutes, int Status);

/// <summary>Напоминание, которое бот должен отправить ученику: id урока + chat_id получателя.</summary>
public record BotReminderDto(Guid LessonId, long ChatId, string StudentName,
    DateOnly Date, string StartTime, int HoursBefore);

/// <summary>Утренний дайджест для преподавателя.</summary>
public record BotDigestDto(long? TutorChatId, string TutorName, List<BotUpcomingLessonsItem> Lessons);

public record BotCancelLessonDto(Guid LessonId, long ChatId, string? Reason);
public record BotRequestSlotDto(Guid TemplateId, long ChatId, string? Note);
public record BotPendingRequestsDto(List<PendingRequestItem> Requests);
public record PendingRequestItem(Guid LessonId, string StudentName, int DayOfWeek, string StartTime, int DurationMinutes, DateOnly Date);
public record BotConfirmLessonDto(Guid LessonId, bool Completed);
