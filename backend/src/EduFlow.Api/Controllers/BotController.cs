using EduFlow.Api.Auth;
using EduFlow.Application.DTOs;
using EduFlow.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace EduFlow.Api.Controllers;

/// <summary>Внутренний API для telegram-бота. Авторизация: заголовок X-Bot-Token.</summary>
[ApiController]
[Route("api/bot")]
[BotAuth]
public class BotController : ControllerBase
{
    private readonly ICoreService _core;
    public BotController(ICoreService core) => _core = core;

    /// <summary>Активация инвайт-ссылки: привязать чат к карточке ученика.</summary>
    [HttpPost("resolve-invite")]
    public async Task<IActionResult> ResolveInvite([FromBody] BotResolveInviteDto dto)
    {
        var (ok, error, data) = await _core.ResolveInviteAsync(dto.ChatId, dto.Code);
        return ok ? Ok(data) : BadRequest(new { error });
    }

    /// <summary>Мои предстоящие занятия (для меню и кнопок «Отменить»).</summary>
    [HttpGet("my-lessons")]
    public async Task<IActionResult> MyLessons([FromQuery] long chatId)
        => Ok(await _core.LessonsForChatAsync(chatId));

    /// <summary>Свободные слоты преподавателя для выбора новым учеником.</summary>
    [HttpGet("slots")]
    public async Task<IActionResult> Slots() => Ok(await _core.ListSlotsAsync());

    /// <summary>Ученик выбрал слот -> создаётся заявка (Pending) на согласование.</summary>
    [HttpPost("request-slot")]
    public async Task<IActionResult> RequestSlot([FromBody] BotRequestSlotDto dto)
    {
        var (ok, error, id) = await _core.RequestSlotAsync(dto.TemplateId, dto.ChatId, dto.Note);
        return ok ? Ok(new { requestId = id }) : BadRequest(new { error });
    }

    /// <summary>Кнопка «Отменить / перенести»: отмена с проверкой правила отмен.</summary>
    [HttpPost("cancel-lesson")]
    public async Task<IActionResult> CancelLesson([FromBody] BotCancelLessonDto dto)
    {
        var (ok, error, lesson) = await _core.StudentCancelAsync(dto.LessonId, dto.ChatId, dto.Reason);
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    /// <summary>Очередь напоминаний (за 24 ч / за 1 ч). Бот опрашивает каждые ~10 минут.</summary>
    [HttpGet("reminders")]
    public async Task<IActionResult> Reminders()
        => Ok(await _core.GetDueRemindersAsync(DateTime.Now));

    [HttpPost("reminder-sent")]
    public async Task<IActionResult> ReminderSent([FromQuery] Guid lessonId, [FromQuery] int hoursBefore)
    {
        await _core.MarkReminderSentAsync(lessonId, hoursBefore);
        return Ok();
    }

    /// <summary>Привязка чата преподавателя (первое /start в боте).</summary>
    [HttpPost("link-tutor")]
    public async Task<IActionResult> LinkTutor([FromQuery] long chatId)
    {
        await _core.LinkTutorChatAsync(chatId);
        return Ok();
    }

    /// <summary>Заявки учеников — преподаватель видит их прямо в боте.</summary>
    [HttpGet("pending")]
    public async Task<IActionResult> Pending() => Ok(await _core.PendingRequestsAsync());

    [HttpPost("decide")]
    public async Task<IActionResult> Decide([FromQuery] Guid lessonId, [FromQuery] bool approve)
    {
        var (ok, error, lesson) = await _core.TutorDecideAsync(lessonId, approve);
        return ok ? Ok(lesson) : BadRequest(new { error });
    }

    /// <summary>Утренний дайджест дня для преподавателя.</summary>
    [HttpGet("digest")]
    public async Task<IActionResult> Digest()
    {
        var d = await _core.BuildDigestAsync();
        return d is null ? NotFound(new { error = "chat преподавателя не привязан" }) : Ok(d);
    }

    /// <summary>Подтверждение проведённого урока в один клик.</summary>
    [HttpPost("confirm-lesson")]
    public async Task<IActionResult> Confirm([FromBody] BotConfirmLessonDto dto)
    {
        var (ok, error, lesson) = await _core.ConfirmLessonAsync(dto.LessonId, dto.Completed);
        return ok ? Ok(lesson) : BadRequest(new { error });
    }
}
