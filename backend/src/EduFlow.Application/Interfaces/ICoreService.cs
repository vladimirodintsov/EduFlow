using EduFlow.Application.DTOs;
using EduFlow.Domain.Entities;
using EduFlow.Domain.Enums;

namespace EduFlow.Application.Interfaces;

/// <summary>Вся бизнес-логика MVP в одном сервисе (сознательно просто).</summary>
public interface ICoreService
{
    Task<Tutor> GetTutorAsync();
    Task SetCutoffAsync(int hours);

    // Students
    Task<List<StudentDto>> ListStudentsAsync();
    Task<StudentDto?> GetStudentAsync(Guid id);
    Task<StudentDto> CreateStudentAsync(CreateStudentDto dto);
    Task<StudentDto?> UpdateStudentAsync(Guid id, UpdateStudentDto dto);
    Task<bool> DeleteStudentAsync(Guid id);

    // Template slots
    Task<List<TemplateSlotDto>> ListSlotsAsync();
    Task<TemplateSlotDto> AddSlotAsync(CreateTemplateSlotDto dto);
    Task<bool> RemoveSlotAsync(Guid id);

    // Lessons (grid)
    Task<List<LessonDto>> ListLessonsAsync(DateOnly from, DateOnly to);
    Task<(bool ok, string error, LessonDto? lesson)> CreateLessonAsync(CreateLessonDto dto);
    Task<(bool ok, string error, LessonDto? lesson)> RescheduleLessonAsync(Guid id, RescheduleLessonDto dto);
    Task<LessonDto?> SetLessonStatusAsync(Guid id, LessonStatus status);
    Task<LessonDto?> CancelLessonAsync(Guid id, string reason, string by);

    // Invites
    Task<InviteLinkDto?> CreateInviteAsync(Guid studentId);

    // Bot-facing
    Task<(bool ok, string error, BotResolvedInviteDto? data)> ResolveInviteAsync(long chatId, string code);
    Task<List<BotUpcomingLessonsItem>> LessonsForChatAsync(long chatId);
    Task<List<BotReminderDto>> GetDueRemindersAsync(DateTime nowUtc);
    Task MarkReminderSentAsync(Guid lessonId, int hoursBefore);
    Task<(bool ok, string error, LessonDto? lesson)> StudentCancelAsync(Guid lessonId, long chatId, string? reason);
    Task<(bool ok, string error, Guid? id)> RequestSlotAsync(Guid templateId, long chatId, string? note);
    Task<List<PendingRequestItem>> PendingRequestsAsync();
    Task<(bool ok, string error, LessonDto? lesson)> TutorDecideAsync(Guid lessonId, bool approve);
    Task<BotDigestDto?> BuildDigestAsync();
    Task<(bool ok, string error, LessonDto? lesson)> ConfirmLessonAsync(Guid lessonId, bool completed);
    Task LinkTutorChatAsync(long chatId);
}
