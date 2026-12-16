using EduFlow.Api.Auth;
using EduFlow.Application.DTOs;
using EduFlow.Application.Interfaces;
using EduFlow.Domain.Enums;
using Microsoft.AspNetCore.Mvc;

namespace EduFlow.Api.Controllers;

/// <summary>Веб-кабинет преподавателя. Авторизация: заголовок X-Admin-Token.</summary>
[ApiController]
[Route("api")]
[AdminAuth]
public class AdminController : ControllerBase
{
    private readonly ICoreService _core;
    public AdminController(ICoreService core) => _core = core;

    // ---------- Ученики ----------

    [HttpGet("students")]
    public async Task<IActionResult> Students() => Ok(await _core.ListStudentsAsync());

    /// <summary>Создание ученика: имя, контакт (ник/ссылка ТГ), стоимость занятия — до 1 минуты.</summary>
    [HttpPost("students")]
    public async Task<IActionResult> CreateStudent([FromBody] CreateStudentDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { error = "Имя обязательно" });
        return Ok(await _core.CreateStudentAsync(dto));
    }

    /// <summary>Правка карточки + правило отмен (вкл/выкл, порог в часах).</summary>
    [HttpPut("students/{id:guid}")]
    public async Task<IActionResult> UpdateStudent(Guid id, [FromBody] UpdateStudentDto dto)
    {
        var res = await _core.UpdateStudentAsync(id, dto);
        return res is null ? NotFound() : Ok(res);
    }

    [HttpDelete("students/{id:guid}")]
    public async Task<IActionResult> DeleteStudent(Guid id)
        => await _core.DeleteStudentAsync(id) ? Ok() : NotFound();

    /// <summary>Инвайт-ссылка для привязки Telegram-чата ученика.</summary>
    [HttpPost("students/{id:guid}/invite")]
    public async Task<IActionResult> CreateInvite(Guid id)
    {
        var res = await _core.CreateInviteAsync(id);
        return res is null ? NotFound() : Ok(res);
    }

    // ---------- Слоты недельного шаблона ----------

    [HttpGet("slots")]
    public async Task<IActionResult> Slots() => Ok(await _core.ListSlotsAsync());

    [HttpPost("slots")]
    public async Task<IActionResult> AddSlot([FromBody] CreateTemplateSlotDto dto)
    {
        if (dto.DayOfWeek is < 0 or > 6) return BadRequest(new { error = "DayOfWeek: 0=пн … 6=вс" });
        if (!TimeOnly.TryParse(dto.StartTime, out _)) return BadRequest(new { error = "StartTime в формате HH:mm" });
        return Ok(await _core.AddSlotAsync(dto));
    }

    [HttpDelete("slots/{id:guid}")]
    public async Task<IActionResult> RemoveSlot(Guid id)
        => await _core.RemoveSlotAsync(id) ? Ok() : NotFound();

    // ---------- Расписание на неделю ----------

    [HttpGet("lessons")]
    public async Task<IActionResult> Lessons([FromQuery] DateOnly from, [FromQuery] DateOnly to)
        => Ok(await _core.ListLessonsAsync(from, to == default ? from.AddDays(6) : to));

    /// <summary>Разовое или регулярное (Weekly) занятие из сетки.</summary>
    [HttpPost("lessons")]
    public async Task<IActionResult> CreateLesson([FromBody] CreateLessonDto dto)
    {
        var (ok, error, lesson) = await _core.CreateLessonAsync(dto);
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    /// <summary>Быстрое редактирование: перенос занятия (drag&drop / inline-правка в сетке).</summary>
    [HttpPut("lessons/{id:guid}")]
    public async Task<IActionResult> Reschedule(Guid id, [FromBody] RescheduleLessonDto dto)
    {
        var (ok, error, lesson) = await _core.RescheduleLessonAsync(id, dto);
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    /// <summary>Отметить проведённым прямо из сетки.</summary>
    [HttpPut("lessons/{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id)
    {
        var res = await _core.SetLessonStatusAsync(id, LessonStatus.Completed);
        return res is null ? NotFound() : Ok(res);
    }

    /// <summary>Отмена занятия преподавателем.</summary>
    [HttpPut("lessons/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, [FromQuery] string? reason)
    {
        var res = await _core.CancelLessonAsync(id, reason ?? "Отменено преподавателем", "tutor");
        return res is null ? NotFound() : Ok(res);
    }

    // ---------- Заявки учеников на согласование ----------

    [HttpGet("pending")]
    public async Task<IActionResult> Pending() => Ok(await _core.PendingRequestsAsync());

    [HttpPut("pending/{id:guid}")]
    public async Task<IActionResult> Decide(Guid id, [FromQuery] bool approve)
    {
        var (ok, error, lesson) = await _core.TutorDecideAsync(id, approve);
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    // ---------- Прочее ----------

    [HttpGet("settings")]
    public async Task<IActionResult> Settings()
    {
        var t = await _core.GetOrCreateTutorAsync();
        return Ok(new { t.Name, t.DefaultCancelCutoffHours, tutorLinked = t.TelegramChatId.HasValue });
    }

    [HttpPut("settings/cancel-rule")]
    public async Task<IActionResult> SetCancelRule([FromQuery] int hours)
    {
        var t = await _core.GetOrCreateTutorAsync();
        t.DefaultCancelCutoffHours = Math.Max(1, hours);
        return Ok(new { hours = t.DefaultCancelCutoffHours });
    }
}
