using EduFlow.Api.Accounts;
using EduFlow.Api.Workspaces;
using EduFlow.Infrastructure.Persistence;
using EduFlow.Application.DTOs;
using EduFlow.Application.Interfaces;
using EduFlow.Domain.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace EduFlow.Api.Controllers;

/// <summary>Кабинет владельца выбранного пространства.</summary>
[ApiController]
[Route("api/v1")]
[WorkspaceOwner]
[ServiceFilter<AccountCsrf>]
[RequestSizeLimit(8192)]
public class WorkspaceController(AppDbContext db) : ControllerBase
{
    private ICoreService Core => new CoreService(db, db.TenantContext ??
        throw new InvalidOperationException("Missing verified workspace context."));

    // ---------- Ученики ----------
    [HttpPost("students/{id:guid}/telegram-invite")]
    public async Task<IActionResult> Invite(Guid id, [FromServices] IConfiguration config)
    {
        var username = config["Bot:Username"];
        if (username == null || !System.Text.RegularExpressions.Regex.IsMatch(username, @"\A[A-Za-z0-9_]{2,29}[Bb][Oo][Tt]\z")
            || string.IsNullOrEmpty(config["Bot:KeyFile"]))
            return StatusCode(503);
        var link = await new CoreService(db, db.TenantContext!, username).CreateInviteAsync(id);
        return link == null ? NotFound() : Ok(new { link.BotStartLink, link.ExpiresAt });
    }

    [HttpDelete("students/{id:guid}/telegram-invite")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        if (await Core.GetStudentAsync(id) == null) return NotFound();
        await new CoreService(db, db.TenantContext!).RevokeInvitesAsync(id);
        return NoContent();
    }


    [HttpGet("students")]
    public async Task<IActionResult> Students() => Ok(await Core.ListStudentsAsync());

    [HttpGet("students/{id:guid}")]
    public async Task<IActionResult> Student(Guid id)
    {
        var student = await Core.GetStudentAsync(id);
        return student is null ? NotFound() : Ok(student);
    }

    /// <summary>Создание ученика: имя, контакт (ник/ссылка ТГ), стоимость занятия — до 1 минуты.</summary>
    [HttpPost("students")]
    public async Task<IActionResult> CreateStudent([FromBody] CreateStudentDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { error = "Имя обязательно" });
        if (dto.LessonPrice < 0)
            return BadRequest(new { code = "invalid_student_terms" });
        return Ok(await Core.CreateStudentAsync(dto));
    }

    /// <summary>Правка карточки + правило отмен (вкл/выкл, порог в часах).</summary>
    [HttpPut("students/{id:guid}")]
    public async Task<IActionResult> UpdateStudent(Guid id, [FromBody] UpdateStudentDto dto)
    {
        if (dto.LessonPrice < 0 || dto.CancelCutoffHours < 0)
            return BadRequest(new { code = "invalid_student_terms" });
        var res = await Core.UpdateStudentAsync(id, dto);
        return res is null ? NotFound() : Ok(res);
    }

    [HttpDelete("students/{id:guid}")]
    public async Task<IActionResult> DeleteStudent(Guid id)
        => await Core.DeleteStudentAsync(id) ? Ok() : NotFound();

    // ---------- Слоты недельного шаблона ----------

    [HttpGet("slots")]
    public async Task<IActionResult> Slots() => Ok(await Core.ListSlotsAsync());

    [HttpPost("slots")]
    public async Task<IActionResult> AddSlot([FromBody] CreateTemplateSlotDto dto)
    {
        if (dto.DayOfWeek is < 0 or > 6)
            return BadRequest(new { error = "DayOfWeek: 0=пн … 6=вс" });
        if (dto.DurationMinutes <= 0)
            return BadRequest(new { code = "invalid_slot_duration" });
        if (!TimeOnly.TryParse(dto.StartTime, out _)) return BadRequest(new { error = "StartTime в формате HH:mm" });
        return Ok(await Core.AddSlotAsync(dto));
    }

    [HttpDelete("slots/{id:guid}")]
    public async Task<IActionResult> RemoveSlot(Guid id)
        => await Core.RemoveSlotAsync(id) ? Ok() : NotFound();

    // ---------- Расписание на неделю ----------

    [HttpGet("lessons")]
    public async Task<IActionResult> Lessons([FromQuery] DateOnly from, [FromQuery] DateOnly to)
    {
        if (from == default || (to != default && (to < from || to.DayNumber - from.DayNumber > 92)))
            return BadRequest(new { code = "invalid_date_range" });
        return Ok(await Core.ListLessonsAsync(from, to == default
            ? DateOnly.FromDayNumber(Math.Min(DateOnly.MaxValue.DayNumber, from.DayNumber + 6)) : to));
    }

    /// <summary>Разовое или регулярное (Weekly) занятие из сетки.</summary>
    [HttpPost("lessons")]
    public async Task<IActionResult> CreateLesson([FromBody] CreateLessonDto dto)
    {
        if (!TimeOnly.TryParse(dto.StartTime, out _) || dto.DurationMinutes <= 0 || dto.Date == default ||
            dto.Date > DateOnly.MaxValue.AddDays(-64) || dto.RepeatUntil > dto.Date.AddDays(63) ||
            !Enum.IsDefined(dto.Recurrence))
            return BadRequest(new { code = "invalid_lesson" });
        var (ok, error, lesson) = await Core.CreateLessonAsync(dto);
        if (!ok && lesson is null && error == "Ученик не найден")
            return NotFound();
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    /// <summary>Быстрое редактирование: перенос занятия (drag&drop / inline-правка в сетке).</summary>
    [HttpPut("lessons/{id:guid}")]
    public async Task<IActionResult> Reschedule(Guid id, [FromBody] RescheduleLessonDto dto)
    {
        if (!TimeOnly.TryParse(dto.StartTime, out _) || dto.Date == default)
            return BadRequest(new { code = "invalid_lesson_time" });
        var (ok, error, lesson) = await Core.RescheduleLessonAsync(id, dto);
        if (!ok && error == "Занятие не найдено")
            return NotFound();
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    /// <summary>Отметить проведённым прямо из сетки.</summary>
    [HttpPut("lessons/{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id)
    {
        var res = await Core.SetLessonStatusAsync(id, LessonStatus.Completed);
        return res is null ? NotFound() : Ok(res);
    }

    /// <summary>Отмена занятия преподавателем.</summary>
    [HttpPut("lessons/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, [FromQuery] string? reason)
    {
        var res = await Core.CancelLessonAsync(id, reason ?? "Отменено преподавателем", "tutor");
        return res is null ? NotFound() : Ok(res);
    }

    // ---------- Заявки учеников на согласование ----------

    [HttpGet("requests")]
    public async Task<IActionResult> Pending() => Ok(await Core.PendingRequestsAsync());

    [HttpPut("requests/{id:guid}")]
    public async Task<IActionResult> Decide(Guid id, [FromQuery, BindRequired] bool approve)
    {
        var (ok, error, lesson) = await Core.TutorDecideAsync(id, approve);
        if (!ok && error == "Заявка не найдена")
            return NotFound();
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    // ---------- Прочее ----------

    [HttpGet("settings")]
    public async Task<IActionResult> Settings()
    {
        var t = await Core.GetTutorAsync();
        return Ok(new { t.Name, DefaultCancelCutoffHours = t.Member.Tenant.CutoffHours, tutorLinked = t.TelegramChatId.HasValue });
    }

    [HttpPut("settings/cancel-rule")]
    public async Task<IActionResult> SetCancelRule([FromQuery, BindRequired] int hours)
    {
        if (hours < 0) return BadRequest();
        await Core.SetCutoffAsync(hours);
        return Ok(new { hours });
    }
}
