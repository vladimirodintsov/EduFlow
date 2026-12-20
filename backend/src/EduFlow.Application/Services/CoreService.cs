using System.Security.Cryptography;
using EduFlow.Application.DTOs;
using EduFlow.Domain.Entities;
using EduFlow.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Application.Interfaces;

/// <summary>
/// Вся бизнес-логика MVP в одном сервисе. Принимает абстрактный DbContext,
/// поэтому Application не зависит от Infrastructure.
/// </summary>
public class CoreService : ICoreService
{
    private readonly DbContext _db;
    private readonly TenantContext _context;
    private readonly string _botUsername;

    public CoreService(DbContext db, TenantContext context, string botUsername = "eduflow_bot")
    {
        _db = db;
        _context = context;
        _botUsername = botUsername;
    }

    private DbSet<T> Set<T>() where T : class => _db.Set<T>();

    /// <summary>Локальное время занятия как DateTime (в MVP работаем в таймзоне сервера).</summary>
    private static DateTime ToLocal(DateOnly d, TimeOnly t) => d.ToDateTime(t);

    // Profile follows the verified Owner membership for this operation.
    private IQueryable<Tutor> Profile => Set<Tutor>().Where(t =>
        t.TenantId == _context.TenantId && t.Id == _context.MemberId && t.Member.Role == MemberRole.Owner &&
        t.Member.State == MemberState.Active && t.Member.Tenant.State == TenantState.Active);

    public Task<Tutor> GetTutorAsync() =>
        Profile.Include(t => t.Member).ThenInclude(m => m.Tenant).SingleAsync();

    public async Task SetCutoffAsync(int hours)
    {
        var tutor = await GetTutorAsync();
        tutor.Member.Tenant.CutoffHours = hours;
        await _db.SaveChangesAsync();
    }

    private IQueryable<Student> Students => Set<Student>().Where(s =>
        s.ArchivedAt == null && Profile.Any(t => t.TenantId == s.TenantId && t.Id == s.TutorId));

    private IQueryable<ScheduleTemplate> Slots => Set<ScheduleTemplate>().Where(s =>
        s.ArchivedAt == null && Profile.Any(t => t.TenantId == s.TenantId && t.Id == s.TutorId));

    private IQueryable<Lesson> Lessons => Set<Lesson>().Where(l =>
        Profile.Any(t => t.TenantId == l.TenantId && t.Id == l.TutorId));

    private IQueryable<Lesson> ActiveLessons => Lessons.Where(l => l.Student!.ArchivedAt == null);

    // ---------- Students ----------

    private static StudentDto Map(Student s) => new(
        s.Id, s.Name, s.Contact, s.LessonPrice,
        s.CancellationRuleEnabled, s.CancelCutoffHours,
        s.TelegramVerifiedAt.HasValue, s.CreatedAt);

    public async Task<List<StudentDto>> ListStudentsAsync()
    {
        var list = await Students
            .OrderByDescending(s => s.CreatedAt).ToListAsync();
        return list.Select(Map).ToList();
    }

    public async Task<StudentDto?> GetStudentAsync(Guid id)
    {
        var student = await Students.SingleOrDefaultAsync(s => s.Id == id);
        return student is null ? null : Map(student);
    }

    public async Task<StudentDto> CreateStudentAsync(CreateStudentDto dto)
    {
        var tutor = await GetTutorAsync();
        var s = new Student
        {
            Id = Guid.NewGuid(),
            TenantId = tutor.TenantId,
            TutorId = tutor.Id,
            Name = dto.Name.Trim(),
            Contact = dto.Contact.Trim(),
            LessonPrice = dto.LessonPrice,
        };
        Set<Student>().Add(s);
        await _db.SaveChangesAsync();
        return Map(s);
    }

    public async Task<StudentDto?> UpdateStudentAsync(Guid id, UpdateStudentDto dto)
    {
        var s = await Students.SingleOrDefaultAsync(x => x.Id == id);
        if (s is null) return null;
        if (dto.Name is not null) s.Name = dto.Name.Trim();
        if (dto.Contact is not null) s.Contact = dto.Contact.Trim();
        if (dto.LessonPrice is not null) s.LessonPrice = dto.LessonPrice.Value;
        if (dto.CancellationRuleEnabled is not null) s.CancellationRuleEnabled = dto.CancellationRuleEnabled.Value;
        if (dto.IsActive == false) s.ArchivedAt = DateTime.UtcNow;
        // CancelCutoffHours принимаем как есть (null = сброс на настройку преподавателя)
        s.CancelCutoffHours = dto.CancelCutoffHours;
        await _db.SaveChangesAsync();
        return Map(s);
    }

    public async Task<bool> DeleteStudentAsync(Guid id)
    {
        var s = await Students.SingleOrDefaultAsync(x => x.Id == id);
        if (s is null) return false;
        // PostgreSQL resolves future lessons atomically with both archive entry points.
        s.ArchivedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    // ---------- Template slots ----------

    private static TemplateSlotDto Map(ScheduleTemplate t) =>
        new(t.Id, t.DayOfWeek, t.StartTime.ToString("HH:mm"), t.DurationMinutes, t.IsBlocked);

    public async Task<List<TemplateSlotDto>> ListSlotsAsync()
    {
        var list = await Slots
            .OrderBy(t => t.DayOfWeek).ThenBy(t => t.StartTime).ToListAsync();
        return list.Select(Map).ToList();
    }

    public async Task<TemplateSlotDto> AddSlotAsync(CreateTemplateSlotDto dto)
    {
        var tutor = await GetTutorAsync();
        var t = new ScheduleTemplate
        {
            Id = Guid.NewGuid(),
            TenantId = tutor.TenantId,
            TutorId = tutor.Id,
            DayOfWeek = dto.DayOfWeek,
            StartTime = TimeOnly.Parse(dto.StartTime),
            DurationMinutes = dto.DurationMinutes,
            IsBlocked = dto.IsBlocked,
        };
        Set<ScheduleTemplate>().Add(t);
        await _db.SaveChangesAsync();
        return Map(t);
    }

    public async Task<bool> RemoveSlotAsync(Guid id)
    {
        var t = await Slots.SingleOrDefaultAsync(x => x.Id == id);
        if (t is null) return false;
        t.ArchivedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return true;
    }

    // ---------- Lessons ----------

    private static LessonDto Map(Lesson l) => new(
        l.Id, l.StudentId, l.Student?.Name ?? "?", l.Date, l.StartTime.ToString("HH:mm"),
        l.DurationMinutes, l.Status, l.Recurrence, l.Student?.LessonPrice ?? 0,
        l.CancelReason, l.CancelledBy);

    public async Task<List<LessonDto>> ListLessonsAsync(DateOnly from, DateOnly to)
    {
        var tutor = await GetTutorAsync();
        var list = await Lessons
            .Include(l => l.Student)
            .Where(l => l.TutorId == tutor.Id && l.Date >= from && l.Date <= to)
            .OrderBy(l => l.Date).ThenBy(l => l.StartTime)
            .ToListAsync();
        return list.Select(Map).ToList();
    }

    private static DateTime ReservationEnd(Lesson lesson, Tenant tenant)
    {
        var expiry = TimeZoneInfo.ConvertTimeFromUtc(lesson.CreatedAt + tenant.RequestTTL,
            TimeZoneInfo.FindSystemTimeZoneById(tenant.Zone));
        var start = ToLocal(lesson.Date, lesson.StartTime);
        return expiry < start ? expiry : start;
    }

    public async Task<DateTime> ReservationEndAsync(Guid id, long chatId)
    {
        var lesson = await ActiveLessons.SingleAsync(x => x.Id == id && x.Status == LessonStatus.Pending &&
            x.Student!.TelegramVerifiedAt != null && x.Student.TelegramChatId == chatId);
        return ReservationEnd(lesson, (await GetTutorAsync()).Member.Tenant);
    }

    public async Task ExpireRequestsAsync()
    {
        var tenant = (await GetTutorAsync()).Member.Tenant;
        var now = LocalNow(tenant);
        foreach (var lesson in await ActiveLessons.Where(x => x.Status == LessonStatus.Pending).ToListAsync())
        {
            if (ReservationEnd(lesson, tenant) > now)
                continue;
            lesson.Status = LessonStatus.Cancelled;
            lesson.CancelReason = "Срок заявки истёк";
        }
        if (_db.ChangeTracker.HasChanges()) await _db.SaveChangesAsync();
    }

    private async Task<bool> HasConflictAsync(Guid tutorId, DateTime start, int duration, Guid? excludeId)
    {
        var lessons = await Occupied(tutorId, excludeId).ToListAsync();
        return Overlaps(lessons, start, duration);
    }

    private IQueryable<Lesson> Occupied(Guid tutorId, Guid? excludeId = null) =>
        ActiveLessons
            .Where(l => l.TutorId == tutorId
                        && l.Status != LessonStatus.Cancelled
                        && l.Status != LessonStatus.Completed
                        && (!excludeId.HasValue || l.Id != excludeId.Value));

    private static bool Overlaps(IEnumerable<Lesson> lessons, DateTime start, int duration)
    {
        var end = start.AddMinutes(duration);
        return lessons.Any(l =>
        {
            var s = ToLocal(l.Date, l.StartTime);
            var e = s.AddMinutes(l.DurationMinutes);
            return s < end && start < e;
        });
    }

    public async Task<(bool ok, string error, LessonDto? lesson)> CreateLessonAsync(CreateLessonDto dto)
    {
        var tutor = await GetTutorAsync();
        var student = await Students.SingleOrDefaultAsync(x => x.Id == dto.StudentId);
        if (student is null) return (false, "Ученик не найден", null);

        var startTime = TimeOnly.Parse(dto.StartTime);
        if (await HasConflictAsync(tutor.Id, ToLocal(dto.Date, startTime), dto.DurationMinutes, null))
            return (false, "Конфликт с другим занятием в это время", null);

        var until = dto.Recurrence == Recurrence.Weekly
            ? (dto.RepeatUntil ?? dto.Date.AddDays(8 * 7))
            : dto.Date;

        var created = new List<Lesson>();
        for (var d = dto.Date; d <= until; d = d.AddDays(dto.Recurrence == Recurrence.Weekly ? 7 : 1))
        {
            if (d > dto.Date && await HasConflictAsync(tutor.Id, ToLocal(d, startTime), dto.DurationMinutes, null))
                continue; // пропускаем неделю с конфликтом, не роняя весь цикл
            created.Add(new Lesson
            {
                Id = Guid.NewGuid(),
                TenantId = tutor.TenantId,
                TutorId = tutor.Id,
                StudentId = student.Id,
                Date = d,
                StartTime = startTime,
                DurationMinutes = dto.DurationMinutes,
                Status = LessonStatus.Confirmed,
                Recurrence = dto.Recurrence,
                RepeatUntil = dto.Recurrence == Recurrence.Weekly ? until : null,
            });
        }
        if (created.Count == 0) return (false, "Не удалось создать занятие: всё время занято", null);
        Set<Lesson>().AddRange(created);
        await _db.SaveChangesAsync();
        var first = created.First();
        first.Student = student;
        return (true, "", Map(first));
    }

    public async Task<(bool ok, string error, LessonDto? lesson)> RescheduleLessonAsync(Guid id, RescheduleLessonDto dto)
    {
        var tutor = await GetTutorAsync();
        var l = await ActiveLessons.Include(x => x.Student).FirstOrDefaultAsync(x => x.Id == id);
        if (l is null) return (false, "Занятие не найдено", null);
        if (await HasConflictAsync(tutor.Id, ToLocal(dto.Date, TimeOnly.Parse(dto.StartTime)), l.DurationMinutes, l.Id))
            return (false, "Новое время занято другим уроком", null);
        l.Date = dto.Date;
        l.StartTime = TimeOnly.Parse(dto.StartTime);
        l.Reminder24Sent = false;
        l.Reminder1Sent = false;
        await _db.SaveChangesAsync();
        return (true, "", Map(l));
    }

    public async Task<LessonDto?> SetLessonStatusAsync(Guid id, LessonStatus status)
    {
        var l = await ActiveLessons.Include(x => x.Student).FirstOrDefaultAsync(x => x.Id == id);
        if (l is null) return null;
        l.Status = status;
        await _db.SaveChangesAsync();
        return Map(l);
    }

    public async Task<LessonDto?> CancelLessonAsync(Guid id, string reason, string by)
    {
        var l = await ActiveLessons.Include(x => x.Student).FirstOrDefaultAsync(x => x.Id == id);
        if (l is null) return null;
        l.Status = LessonStatus.Cancelled;
        l.CancelReason = reason;
        l.CancelledBy = by;
        await _db.SaveChangesAsync();
        return Map(l);
    }

    // ---------- Invites ----------

    public static string InviteHash(string code) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)));

    public async Task RevokeInvitesAsync(Guid studentId)
    {
        foreach (var link in await Set<InviteLink>().Where(i => i.StudentId == studentId &&
                     i.TutorId == _context.MemberId && i.TenantId == _context.TenantId &&
                     !i.Used && i.ExpiresAt > DateTime.UtcNow).ToListAsync())
            link.ExpiresAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }

    public async Task<InviteLinkDto?> CreateInviteAsync(Guid studentId)
    {
        var student = await Students.SingleOrDefaultAsync(x => x.Id == studentId);
        if (student is null || student.TelegramChatId != null) return null;
        await RevokeInvitesAsync(studentId);
        var code = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var link = new InviteLink
        {
            Id = Guid.NewGuid(),
            TenantId = student.TenantId,
            TutorId = student.TutorId,
            StudentId = studentId,
            Code = InviteHash(code),
            ExpiresAt = DateTime.UtcNow.AddHours(24),
        };
        Set<InviteLink>().Add(link);
        await _db.SaveChangesAsync();
        var startLink = $"https://t.me/{_botUsername}?start=inv_{code}";
        return new InviteLinkDto(studentId, student.Name, code, startLink, link.ExpiresAt);
    }

    // ---------- Bot-facing ----------

    public async Task<(bool ok, string error, BotResolvedInviteDto? data)> ResolveInviteAsync(long chatId, string code)
    {
        var invite = await Set<InviteLink>()
            .Where(i => i.Student!.ArchivedAt == null &&
                Profile.Any(t => t.TenantId == i.TenantId && t.Id == i.TutorId))
            .Include(i => i.Student).ThenInclude(s => s!.Tutor)
            .FirstOrDefaultAsync(i => i.Code == InviteHash(code) && !i.Used && i.ExpiresAt > DateTime.UtcNow);
        if (chatId <= 0 || invite?.Student is null || invite.Student.TutorId != invite.TutorId ||
            invite.Student.TelegramChatId != null || await Students.AnyAsync(s => s.TelegramChatId == chatId))
            return (false, "Инвайт-ссылка недействительна или просрочена", null);

        invite.Student.TelegramChatId = chatId;
        invite.Student.TelegramVerifiedAt = DateTime.UtcNow;
        invite.Used = true;
        await _db.SaveChangesAsync();
        var dto = new BotResolvedInviteDto(invite.StudentId, invite.Student.Name,
            invite.Student.Tutor?.Name ?? "Репетитор");
        return (true, "", dto);
    }

    public Task<Student?> LinkedAsync(long chatId) =>
        Students.SingleOrDefaultAsync(s => s.TelegramVerifiedAt != null && s.TelegramChatId == chatId);

    public async Task<List<string>> RequestStatusAsync(long chatId)
    {
        var today = DateOnly.FromDateTime(LocalNow((await GetTutorAsync()).Member.Tenant));
        var requests = await ActiveLessons.Where(l => l.Student!.TelegramVerifiedAt != null &&
                l.Student.TelegramChatId == chatId && l.TemplateId != null && l.Date >= today &&
                (l.Status == LessonStatus.Pending || l.Status == LessonStatus.Cancelled && l.CancelledBy != "student"))
            .OrderByDescending(l => l.CreatedAt).Take(10).ToListAsync();
        return requests.Select(l =>
        {
            var status = l.Status == LessonStatus.Pending ? "Ожидает решения" :
                l.CancelReason == "Отклонено преподавателем" ? "Заявка отклонена" :
                l.CancelledBy == "tutor" ? "Отменено преподавателем" : "Срок истёк";
            return $"{l.Date:dd.MM} · {l.StartTime:HH:mm} · {status}";
        }).ToList();
    }

    public async Task<List<BotUpcomingLessonsItem>> LessonsForChatAsync(long chatId)
    {
        var now = LocalNow((await GetTutorAsync()).Member.Tenant);
        var floorDate = DateOnly.FromDateTime(now.AddDays(-1));
        var list = (await ActiveLessons
            .Include(l => l.Student)
            .Where(l => l.Student!.TelegramVerifiedAt != null && l.Student.TelegramChatId == chatId
                        && l.Status == LessonStatus.Confirmed
                        && l.Date >= floorDate)
            .OrderBy(l => l.Date).ThenBy(l => l.StartTime)
            .ToListAsync())
            .Where(l => ToLocal(l.Date, l.StartTime) > now)
            .Take(20)
            .ToList();
        return list.Select(l => new BotUpcomingLessonsItem(
            l.Id, l.StudentId, l.Student!.Name, l.Date, l.StartTime.ToString("HH:mm"),
            l.DurationMinutes, (int)l.Status)).ToList();
    }

    private static DateTime LocalNow(Tenant tenant) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(tenant.Zone));

    public async Task<List<BotReminderDto>> GetDueRemindersAsync(DateTime now)
    {
        now = TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.FindSystemTimeZoneById((await GetTutorAsync()).Member.Tenant.Zone));
        var soon24 = now.AddHours(24);
        var soon1 = now.AddHours(1);
        var lessons = await ActiveLessons
            .Include(l => l.Student)
            .Where(l => l.Status == LessonStatus.Confirmed && l.Student!.TelegramVerifiedAt != null && l.Student.TelegramChatId != null)
            .ToListAsync();

        var result = new List<BotReminderDto>();
        foreach (var l in lessons)
        {
            var start = ToLocal(l.Date, l.StartTime);
            if (start <= now) continue;
            int hoursBefore = 0;
            if (!l.Reminder1Sent && start <= soon1) hoursBefore = 1;
            else if (!l.Reminder24Sent && start <= soon24) hoursBefore = 24;
            if (hoursBefore == 0) continue;
            result.Add(new BotReminderDto(l.Id, l.Student!.TelegramChatId!.Value, l.Student.Name,
                l.Date, l.StartTime.ToString("HH:mm"), hoursBefore));
        }
        return result;
    }

    public async Task MarkReminderSentAsync(Guid lessonId, int hoursBefore)
    {
        var l = await ActiveLessons.SingleOrDefaultAsync(x => x.Id == lessonId);
        if (l is null) return;
        if (hoursBefore == 24) l.Reminder24Sent = true;
        if (hoursBefore == 1) { l.Reminder1Sent = true; l.Reminder24Sent = true; }
        await _db.SaveChangesAsync();
    }

    public async Task<(bool ok, string error, LessonDto? lesson)> StudentCancelAsync(Guid lessonId, long chatId, string? reason)
    {
        var l = await ActiveLessons.Include(x => x.Student).FirstOrDefaultAsync(x => x.Id == lessonId);
        if (l?.Student is null) return (false, "Занятие не найдено", null);
        if (l.Student.TelegramVerifiedAt == null || l.Student.TelegramChatId != chatId) return (false, "Это занятие принадлежит другому ученику", null);
        if (l.Status != LessonStatus.Confirmed && l.Status != LessonStatus.Pending)
            return (false, "Занятие уже отменено или проведено", null);

        var tutor = await GetTutorAsync();
        var start = ToLocal(l.Date, l.StartTime);
        var cutoffHours = l.Student.CancelCutoffHours ?? tutor.Member.Tenant.CutoffHours;
        var remaining = start - LocalNow(tutor.Member.Tenant);
        if (remaining <= TimeSpan.Zero) return (false, "Занятие уже началось", null);
        if (l.Student.CancellationRuleEnabled && remaining.TotalHours < cutoffHours)
            return (false, $"Отмена возможна минимум за {cutoffHours} ч до занятия. Напишите репетитору напрямую.", null);

        l.Status = LessonStatus.Cancelled;
        l.CancelledBy = "student";
        l.CancelReason = reason;
        await _db.SaveChangesAsync();
        return (true, "", Map(l));
    }

    public async Task<List<(ScheduleTemplate Slot, DateOnly Date)>> AvailableAsync()
    {
        var after = LocalNow((await GetTutorAsync()).Member.Tenant).AddMinutes(30);
        var today = DateOnly.FromDateTime(after);
        var result = new List<(ScheduleTemplate Slot, DateOnly Date)>();
        var occupied = await Occupied(_context.MemberId).ToListAsync();
        foreach (var slot in await Slots.Where(x => !x.IsBlocked).ToListAsync())
        {
            var date = today.AddDays((slot.DayOfWeek + 8 - (int)today.DayOfWeek) % 7);
            if (ToLocal(date, slot.StartTime) <= after) date = date.AddDays(7);
            if (!Overlaps(occupied, ToLocal(date, slot.StartTime), slot.DurationMinutes))
                result.Add((slot, date));
        }
        return result.OrderBy(x => x.Date).ThenBy(x => x.Slot.StartTime).ToList();
    }

    public Task<(bool ok, string error, Guid? id)> RequestSlotAsync(Guid templateId, long chatId, string? note) =>
        RequestSlotAsync(templateId, chatId, note, null);

    public async Task<(bool ok, string error, Guid? id)> RequestSlotAsync(Guid templateId, long chatId, string? note, DateOnly? expected)
    {
        var student = await LinkedAsync(chatId);
        if (student is null) return (false, "Сначала подключитесь по приглашению", null);
        var (slot, date) = (await AvailableAsync()).FirstOrDefault(x => x.Slot.Id == templateId);
        if (slot == null || expected != null && expected != date)
            return (false, "Время недоступно. Обновите список.", null);

        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            TenantId = slot.TenantId,
            TutorId = slot.TutorId,
            StudentId = student.Id,
            TemplateId = slot.Id,
            Date = date,
            StartTime = slot.StartTime,
            DurationMinutes = slot.DurationMinutes,
            Status = LessonStatus.Pending,
            Recurrence = Recurrence.Once,
            RequestNote = note,
        };
        Set<Lesson>().Add(lesson);
        await _db.SaveChangesAsync();
        return (true, "", lesson.Id);
    }

    public async Task<List<PendingRequestItem>> PendingRequestsAsync()
    {
        var tutor = await GetTutorAsync();
        var list = await ActiveLessons
            .Include(l => l.Student)
            .Where(l => l.TutorId == tutor.Id && l.Status == LessonStatus.Pending)
            .OrderBy(l => l.Date).ToListAsync();
        return list.Select(l => new PendingRequestItem(
            l.Id, l.Student?.Name ?? "?", ((int)l.Date.DayOfWeek + 6) % 7,
            l.StartTime.ToString("HH:mm"), l.DurationMinutes, l.Date)).ToList();
    }

    public async Task<(bool ok, string error, LessonDto? lesson)> TutorDecideAsync(Guid lessonId, bool approve)
    {
        var l = await ActiveLessons.Include(x => x.Student).FirstOrDefaultAsync(x => x.Id == lessonId);
        if (l is null) return (false, "Заявка не найдена", null);
        if (l.Status != LessonStatus.Pending) return (false, "Заявка уже обработана", null);

        if (!approve)
        {
            l.Status = LessonStatus.Cancelled;
            l.CancelledBy = "tutor";
            l.CancelReason = "Отклонено преподавателем";
        }
        else
        {
            if (await HasConflictAsync(l.TutorId, ToLocal(l.Date, l.StartTime), l.DurationMinutes, l.Id))
                return (false, "Время занято другим уроком — сначала освободите его", null);
            l.Status = LessonStatus.Confirmed;
            l.Reminder24Sent = false;
            l.Reminder1Sent = false;
        }
        await _db.SaveChangesAsync();
        return (true, "", Map(l));
    }

    public async Task<BotDigestDto?> BuildDigestAsync()
    {
        var tutor = await GetTutorAsync();
        if (tutor.TelegramChatId is null) return null;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var list = await ActiveLessons
            .Include(l => l.Student)
            .Where(l => l.TutorId == tutor.Id && l.Date == today
                        && (l.Status == LessonStatus.Confirmed || l.Status == LessonStatus.Pending))
            .OrderBy(l => l.StartTime).ToListAsync();
        var items = list.Select(l => new BotUpcomingLessonsItem(
            l.Id, l.StudentId, l.Student?.Name ?? "?", l.Date, l.StartTime.ToString("HH:mm"),
            l.DurationMinutes, (int)l.Status)).ToList();
        return new BotDigestDto(tutor.TelegramChatId, tutor.Name, items);
    }

    public async Task<(bool ok, string error, LessonDto? lesson)> ConfirmLessonAsync(Guid lessonId, bool completed)
    {
        var l = await ActiveLessons.Include(x => x.Student).FirstOrDefaultAsync(x => x.Id == lessonId);
        if (l is null) return (false, "Занятие не найдено", null);
        if (completed)
        {
            if (l.Status is not (LessonStatus.Confirmed or LessonStatus.Completed))
                return (false, "Нельзя отметить проведённым", null);
            l.Status = LessonStatus.Completed;
        }
        else
        {
            l.Status = LessonStatus.Confirmed; // отмена отметки
        }
        await _db.SaveChangesAsync();
        return (true, "", Map(l));
    }

    public async Task LinkTutorChatAsync(long chatId)
    {
        var tutor = await GetTutorAsync();
        tutor.TelegramChatId = chatId;
        await _db.SaveChangesAsync();
    }
}
