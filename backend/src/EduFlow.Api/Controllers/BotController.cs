using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EduFlow.Application.Interfaces;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Api.Controllers;

[ApiController, Route("internal/bot"), RequestSizeLimit(4096)]
public sealed class BotController(AppDbContext db, TenantOperation operation, IConfiguration config) : ControllerBase
{
    private sealed record RouteInfo(Guid TenantId, Guid UserId, Guid MemberId);
    private sealed record Input(long UpdateId, long ChatId, long FromId, string Action);
    private sealed record Button(string Label, string Data);
    private sealed record Screen(string Text, List<Button> Buttons);

    private Task<bool> Claim(string key, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"SELECT ef.bot_claim({key}) AS \"Value\"").SingleAsync(ct);

    [HttpPost("{kind}")]
    public async Task<IActionResult> Receive(string kind, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var path = config["Bot:KeyFile"];
        if (!Request.IsHttps || string.IsNullOrEmpty(path) || kind is not ("update" or "reminders"))
            return NotFound();
        var timestamp = Request.Headers["X-Time"].ToString();
        var nonce = Request.Headers["X-Nonce"].ToString();
        var signature = Request.Headers["X-Signature"].ToString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!long.TryParse(timestamp, out var time) || time < now - 60 || time > now + 60 ||
            !Regex.IsMatch(nonce, @"\A[a-f0-9]{32}\z") || !Regex.IsMatch(signature, @"\A[a-f0-9]{64}\z"))
            return Unauthorized();

        var secret = Encoding.UTF8.GetBytes((await System.IO.File.ReadAllTextAsync(path, ct)).Trim());
        if (secret.Length < 32) return Unauthorized();
        using var stream = new MemoryStream();
        await Request.Body.CopyToAsync(stream, ct);
        var bytes = stream.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var canonical = $"POST\n{Request.PathBase}{Request.Path}{Request.QueryString}\n{timestamp}\n{nonce}\n{hash}";
        var expected = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(canonical));
        if (!CryptographicOperations.FixedTimeEquals(expected, Convert.FromHexString(signature)) ||
            !await Claim("n:" + nonce, ct)) return Unauthorized();

        var reminders = kind == "reminders";
        Input? input;
        try { input = JsonSerializer.Deserialize<Input>(bytes, JsonSerializerOptions.Web); }
        catch (JsonException) { return BadRequest(); }
        if (input == null || !reminders && (input.ChatId <= 0 || input.FromId != input.ChatId ||
            input.UpdateId < 0 || input.Action is not { Length: > 0 and <= 64 })) return BadRequest();

        var chat = input.ChatId;
        var invite = !reminders && Regex.IsMatch(input.Action, @"\Ainv_[a-zA-Z0-9_-]{43}\z");
        var digest = invite ? CoreService.InviteHash(input.Action[4..]) : "";
        var routes = await db.Database.SqlQuery<RouteInfo>(
            $"SELECT * FROM ef.bot_jobs({chat}, {digest}, {reminders})").ToListAsync(ct);
        var teachers = new List<Button>();
        var deliveries = new List<object>();
        Screen? screen = null;
        foreach (var route in routes)
        {
            var job = new WorkspaceJob(route.TenantId, route.UserId, route.MemberId, HttpContext.TraceIdentifier);
            await operation.RunJobAsync(job, async () =>
            {
                var core = new CoreService(db, db.TenantContext!);
                var tutor = await core.GetTutorAsync();
                var tenant = tutor.Member.Tenant;
                var title = $"{tutor.Name} · {tenant.Zone}";
                if (reminders)
                {
                    foreach (var item in await core.GetDueRemindersAsync(DateTime.UtcNow))
                    {
                        await core.MarkReminderSentAsync(item.LessonId, item.HoursBefore);
                        deliveries.Add(new { item.ChatId, text = $"{title}\nНапоминание о занятии · {item.Date:dd.MM} в {item.StartTime}" });
                    }
                    return true;
                }

                if (invite)
                {
                    if (!await Claim($"u:{input.UpdateId}", ct)) return false;
                    if (!(await core.ResolveInviteAsync(chat, input.Action[4..])).ok) return false;
                }
                var student = await core.LinkedAsync(chat);
                if (student == null) return false;
                // Recompute capabilities from the current binding and appointment on every click.
                string Key(string action) => Convert.ToHexStringLower(HMACSHA256.HashData(secret,
                    Encoding.UTF8.GetBytes($"{chat}/{route.MemberId}/{student.Id}/{action}")))[..32];
                var action = invite ? Key("menu") : input.Action;
                teachers.Add(new(tutor.Name, Key("menu")));
                if (action == "start") return false;

                var buttons = new List<Button>();
                void Show(string text)
                {
                    buttons.Add(new("Мои занятия", Key("lessons")));
                    buttons.Add(new("Записаться", Key("slots")));
                    buttons.Add(new("Сменить преподавателя", "start"));
                    screen = new($"{title}\n{text}", buttons);
                }
                var rule = student.CancellationRuleEnabled
                    ? $"Отмена минимум за {student.CancelCutoffHours ?? tenant.CutoffHours} ч."
                    : "Отмена до начала занятия.";
                await core.ExpireRequestsAsync();
                if (action == Key("menu"))
                {
                    var next = (await core.LessonsForChatAsync(chat)).FirstOrDefault();
                    var greeting = invite ? "Вы подключены." : "Мои занятия";
                    Show(next == null ? $"{greeting}\nПока нет подтверждённых занятий."
                        : $"{greeting}\nБлижайшее занятие · {next.Date:dd.MM} в {next.StartTime}");
                }
                else if (action == Key("lessons"))
                {
                    var lessons = await core.LessonsForChatAsync(chat);
                    foreach (var lesson in lessons)
                        buttons.Add(new($"{lesson.Date:dd.MM} · {lesson.StartTime} · {lesson.DurationMinutes} мин",
                            Key($"lesson/{lesson.LessonId}/{lesson.Date:yyyyMMdd}/{lesson.StartTime}")));
                    var heading = lessons.Count == 0 ? "Нет предстоящих подтверждённых занятий."
                        : "Мои занятия · выберите для отмены";
                    var statuses = await core.RequestStatusAsync(chat);
                    Show(string.Join("\n", statuses.Prepend(heading)));
                }
                else if (action == Key("slots"))
                {
                    foreach (var (slot, date) in (await core.AvailableAsync()).Take(40))
                        buttons.Add(new($"{date:dd.MM} · {slot.StartTime:HH:mm} · {slot.DurationMinutes} мин",
                            Key($"slot/{slot.Id}/{date:yyyyMMdd}")));
                    Show(buttons.Count == 0 ? "Свободного времени пока нет." : "Выберите время занятия");
                }
                else
                {
                    foreach (var (slot, date) in await core.AvailableAsync())
                    {
                        var id = $"{slot.Id}/{date:yyyyMMdd}";
                        var send = Key($"send/{id}/{rule}/{student.LessonPrice}/{tenant.RequestTTL}");
                        if (action == Key("slot/" + id))
                        {
                            buttons.Add(new("Отправить заявку", send));
                            Show($"{date:dd.MM} в {slot.StartTime:HH:mm} · {slot.DurationMinutes} мин · {student.LessonPrice:F2} ₽\n{rule}\nРезерв до начала занятия, максимум {tenant.RequestTTL.TotalMinutes} мин.");
                            break;
                        }
                        if (action != send) continue;
                        if (!await Claim($"u:{input.UpdateId}", ct)) return false;
                        var result = await core.RequestSlotAsync(slot.Id, chat, null, date);
                        if (result.id is Guid requestId)
                        {
                            var until = await core.ReservationEndAsync(requestId, chat);
                            Show($"✅ Заявка отправлена · {date:dd.MM} в {slot.StartTime:HH:mm}\nВремя зарезервировано до {until:dd.MM HH:mm}. Ожидайте решения преподавателя.");
                        }
                        else Show(result.error);
                        break;
                    }
                    if (screen != null) return true;
                    foreach (var lesson in await core.LessonsForChatAsync(chat))
                    {
                        var id = $"{lesson.LessonId}/{lesson.Date:yyyyMMdd}/{lesson.StartTime}";
                        var cancel = Key($"cancel/{id}/{rule}");
                        if (action == Key("lesson/" + id))
                        {
                            buttons.Add(new("Подтвердить отмену", cancel));
                            Show($"Отменить занятие {lesson.Date:dd.MM} в {lesson.StartTime}?\n{rule}");
                            break;
                        }
                        if (action != cancel) continue;
                        if (!await Claim($"u:{input.UpdateId}", ct)) return false;
                        var result = await core.StudentCancelAsync(lesson.LessonId, chat, null);
                        Show(result.ok ? "Занятие отменено." : result.error);
                        break;
                    }
                }
                return screen != null;
            }, ct);
            if (screen != null) break;
        }
        if (reminders) return Ok(deliveries);
        return Ok(screen ?? new Screen(teachers.Count == 0
            ? "Доступ не найден. Попросите преподавателя прислать новое приглашение."
            : input.Action == "start" ? "Выберите преподавателя" : "Действие недоступно. Выберите преподавателя.", teachers));
    }
}
