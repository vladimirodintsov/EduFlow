using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed partial class TenantChecks
{
    private const string BotKey = "synthetic-test-key-0123456789abcdef";

    private async Task BotChecks(HttpClient first, HttpClient second, HttpClient bot, Fixture a, Fixture b)
    {
        int next = 0;
        async Task<JsonElement> Update(string action, long chat = 71, int? id = null, string? nonce = null,
            HttpStatusCode status = HttpStatusCode.OK, string kind = "update", string key = BotKey, long offset = 0)
        {
            var path = "/internal/bot/" + kind;
            var body = JsonSerializer.SerializeToUtf8Bytes(new { updateId = id ?? ++next, chatId = chat, fromId = chat, action });
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(body) };
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offset;
            nonce ??= Guid.NewGuid().ToString("N");
            var data = $"POST\n{path}\n{time}\n{nonce}\n{Convert.ToHexStringLower(SHA256.HashData(body))}";
            request.Headers.Add("X-Time", time.ToString());
            request.Headers.Add("X-Nonce", nonce);
            request.Headers.Add("X-Signature", Convert.ToHexStringLower(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data))));
            using var response = await bot.SendAsync(request);
            Check(response.StatusCode == status, $"signed {kind} returned {response.StatusCode}");
            return status == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<JsonElement>() : default;
        }

        static string Button(JsonElement screen, int index = 0) =>
            screen.GetProperty("buttons")[index].GetProperty("data").GetString()!;
        static int Count(JsonElement screen) => screen.GetProperty("buttons").GetArrayLength();
        static string Link(Fixture f) => $"{Students}/{f.Student}/telegram-invite";
        async Task<string> Issue(HttpClient owner, Fixture fixture)
        {
            using var response = await Send(owner, HttpMethod.Post, Link(fixture), new { });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("botStartLink")
                .GetString()!.Split("?start=")[1];
        }

        await Expect(first, HttpMethod.Post, Link(b), HttpStatusCode.NotFound);
        var nonce = Guid.NewGuid().ToString("N");
        await Update("start", status: HttpStatusCode.Unauthorized, key: "wrong");
        await Update("start", status: HttpStatusCode.Unauthorized, offset: -120);
        await Update("start", nonce: nonce);
        await Update("start", nonce: nonce, status: HttpStatusCode.Unauthorized);
        var revoked = await Issue(first, a);
        await Expect(first, HttpMethod.Delete, Link(a), HttpStatusCode.NoContent);
        Check(Count(await Update(revoked)) == 0, "revoked invite");
        var invite = await Issue(first, a);
        var menu = await Update(invite);
        Check(Count(menu) == 3 && Count(await Update(invite, 72)) == 0, "single use");
        await Expect(first, HttpMethod.Post, Link(a), HttpStatusCode.NotFound);
        await Update(await Issue(second, b));
        Check(Count(await Update("start")) == 2, "one student with two teachers");
        var slots = Button(menu, 1);
        Check(Count(await Update(slots, 72)) == 0, "foreign chat callback");
        var preview = await Update(Button(await Update(slots)));
        var send = Button(preview);
        var sent = await Update(send, id: 500);
        Check(sent.GetProperty("text").GetString()!.Contains("зарезервировано до"), "reservation deadline");
        Check((await Update(Button(menu))).GetProperty("text").GetString()!.Contains("Ожидает решения"), "pending in bot");
        var pending = await Read<JsonElement[]>(first, "/api/v1/requests");
        Check(pending.Length == 1 && (await Read<JsonElement[]>(second, "/api/v1/requests")).Length == 0, "isolated request");
        var request = pending.Single().GetProperty("lessonId").GetGuid();
        await Expect(second, HttpMethod.Put, $"/api/v1/requests/{request}?approve=true", HttpStatusCode.NotFound);
        await Expect(first, HttpMethod.Put, $"/api/v1/requests/{request}?approve=false", HttpStatusCode.OK);
        await Update(send, id: 500);
        Check((await Read<JsonElement[]>(first, "/api/v1/requests")).Length == 0, "duplicate after rejection");
        await Update(send);
        var item = (await Read<JsonElement[]>(first, "/api/v1/requests")).Single();
        request = item.GetProperty("lessonId").GetGuid();
        await Expect(first, HttpMethod.Put, $"/api/v1/requests/{request}?approve=true", HttpStatusCode.OK);
        var day = item.GetProperty("date").GetString();
        var calendar = await Read<JsonElement[]>(first, $"/api/v1/lessons?from={day}&to={day}");
        Check(calendar.Any(x => x.GetProperty("id").GetGuid() == request && x.GetProperty("status").GetInt32() == 2),
            "approved lesson in calendar");
        var lessons = await Update(Button(menu));
        Check(Count(lessons) == 5, "two lessons plus menu");
        var target = lessons.GetProperty("buttons").EnumerateArray().Single(x =>
            x.GetProperty("label").GetString()!.Contains("11:00")).GetProperty("data").GetString()!;
        await Expect(first, HttpMethod.Put, "/api/v1/settings/cancel-rule?hours=200", HttpStatusCode.OK);
        var denied = await Update(Button(await Update(target)));
        Check(denied.GetProperty("text").GetString()!.Contains("200 ч"), "cutoff");
        await Expect(first, HttpMethod.Put, "/api/v1/settings/cancel-rule?hours=0", HttpStatusCode.OK);
        await Update(Button(await Update(target)));
        Check(Count(await Update(Button(menu))) == 4, "cancelled lesson removed");
        var soon = DateTime.UtcNow.AddMinutes(40);
        await Create(first, "/api/v1/lessons", new { studentId = a.Student, date = soon.ToString("yyyy-MM-dd"),
            startTime = soon.ToString("HH:mm"), durationMinutes = 10, recurrence = 0 });
        var reminders = await Update("poll", kind: "reminders");
        Check(reminders.EnumerateArray().Any(x => x.GetProperty("chatId").GetInt64() == 71 &&
            x.GetProperty("text").GetString()!.Contains(soon.ToString("HH:mm"))), "reminder to linked chat");
        Check((await Update("poll", kind: "reminders")).GetArrayLength() == 0, "no repeat reminders");
        Console.WriteLine("MVP bot HTTP and isolation checks passed.");
    }
}
