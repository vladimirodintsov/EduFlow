using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using EduFlow.Application.Interfaces;
using EduFlow.Domain.Enums;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace EduFlow.Api.Controllers;

public sealed class DeliveryDb(DbContextOptions<DeliveryDb> options) : DbContext(options);
public sealed class BotJobDb(DbContextOptions<BotJobDb> options) : AppDbContext(options);

public sealed partial class BotController
{
    private sealed record Binding(RouteInfo Route, Guid Student);
    private sealed record Delivery(long ChatId, Screen Screen, List<Binding> Bindings,
        Guid? Lesson = null, long? Version = null);
    private sealed record Lease(Guid Id, Guid? TenantId, string? Body);
    private sealed record Receipt(Guid Id, string Token, string Result, int RetryAfter = 0);

    private static Task Enqueue(DbContext db, string? source, string key, Delivery delivery, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT ef.bot_enqueue({source}::text,{key},{delivery.ChatId},{JsonSerializer.Serialize(delivery)}::jsonb)
            """, ct);

    private async Task<bool> Current(Guid? tenant, Delivery delivery, CancellationToken ct)
    {
        if (delivery.ChatId <= 0 || delivery.Bindings is not { Count: > 0 }) return false;
        foreach (var binding in delivery.Bindings)
        {
            var route = binding.Route;
            if (tenant != null && tenant != route.TenantId) return false;
            var valid = false;
            var job = new WorkspaceJob(route.TenantId, route.UserId, route.MemberId, HttpContext.TraceIdentifier);
            await operation.RunJobAsync(job, async () =>
            {
                var core = new CoreService(db, db.TenantContext!);
                if ((await core.LinkedAsync(delivery.ChatId))?.Id != binding.Student) return false;
                if (delivery.Lesson is Guid id)
                {
                    var lesson = await db.Lessons.SingleOrDefaultAsync(l => l.Id == id &&
                        l.StudentId == binding.Student && l.Status == LessonStatus.Confirmed &&
                        EF.Property<long>(l, "Version") == delivery.Version, ct);
                    var zone = (await core.GetTutorAsync()).Member.Tenant.Zone;
                    if (lesson == null || lesson.Date.ToDateTime(lesson.StartTime) <=
                        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone)))
                        return false;
                }
                valid = true;
                return true;
            }, ct);
            if (!valid) return false;
        }
        return tenant == null || delivery.Bindings.Count == 1;
    }

    private async Task<IActionResult> Take(DeliveryDb queue, CancellationToken ct)
    {
        var token = RandomNumberGenerator.GetBytes(32);
        var hash = SHA256.HashData(token);
        await queue.Database.ExecuteSqlRawAsync("SELECT ef.heartbeat()", ct);
        var lease = await queue.Database.SqlQuery<Lease>($"SELECT * FROM ef.bot_take({hash})")
            .SingleOrDefaultAsync(ct);
        if (lease?.Body == null) return Ok(Array.Empty<object>());
        var delivery = JsonSerializer.Deserialize<Delivery>(lease.Body)!;
        var encoded = Convert.ToHexStringLower(token);
        if (!await Current(lease.TenantId, delivery, ct))
        {
            await Finish(queue, new(lease.Id, encoded, "stale"), ct);
            return Ok(Array.Empty<object>());
        }
        return Ok(new[] { new { lease.Id, token = encoded, delivery.ChatId, delivery.Screen.Text, delivery.Screen.Buttons } });
    }

    private async Task<IActionResult> Finish(DeliveryDb queue, Receipt? ack, CancellationToken ct)
    {
        if (ack?.Token == null || !Regex.IsMatch(ack.Token, @"\A[a-f0-9]{64}\z") ||
            ack.Result is not ("sent" or "blocked" or "retry" or "limited" or "failed" or "stale") ||
            ack.Result == "limited" && ack.RetryAfter < 1) return BadRequest();
        var hash = SHA256.HashData(Convert.FromHexString(ack.Token));
        var done = await queue.Database.SqlQuery<bool>($"""
            SELECT ef.bot_finish({ack.Id},{hash},{ack.Result},{ack.RetryAfter}) AS "Value"
            """).SingleAsync(ct);
        return done ? Ok(new { }) : Conflict();
    }
}
