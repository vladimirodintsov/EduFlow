using Npgsql;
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
        async Task<JsonElement> Post(string kind, object payload, HttpStatusCode status = HttpStatusCode.OK,
            string? nonce = null, string key = BotKey, long offset = 0)
        {
            var path = "/internal/bot/" + kind;
            var body = JsonSerializer.SerializeToUtf8Bytes(payload);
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

        Task<JsonElement> Claim() => Post("deliveries/claim", new { });
        Task<JsonElement> Finish(JsonElement task, string result = "sent", HttpStatusCode status = HttpStatusCode.OK,
            int retryAfter = 0) => Post("deliveries/ack", new {
                id = task.GetProperty("id"), token = task.GetProperty("token"), result, retryAfter }, status);

        async Task<JsonElement> Update(string action, long chat = 71, int? id = null, string? nonce = null,
            HttpStatusCode status = HttpStatusCode.OK, string kind = "updates", string key = BotKey, long offset = 0)
        {
            var updateId = id ?? ++next;
            var ack = await Post(kind, new { updateId, chatId = chat, fromId = chat, action }, status, nonce, key, offset);
            if (status != HttpStatusCode.OK) return default;
            if (kind == "updates") Check(ack.GetProperty("updateId").GetInt32() == updateId, "ack correlation");
            var tasks = await Claim();
            foreach (var task in tasks.EnumerateArray()) await Finish(task);
            if (kind == "reminders")
            {
                var all = tasks.EnumerateArray().ToList();
                while ((tasks = await Claim()).GetArrayLength() != 0)
                {
                    all.Add(tasks[0]);
                    await Finish(tasks[0]);
                }
                return JsonSerializer.SerializeToElement(all);
            }
            return tasks.GetArrayLength() == 0 ? default : tasks[0];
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
        Check((await Update(revoked)).ValueKind == JsonValueKind.Undefined, "revoked invite");
        var invite = await Issue(first, a);
        // Fail after ResolveInviteAsync has saved the binding inside the workspace transaction.
        await Execute(admin, "REVOKE INSERT ON ef.bot_outbox FROM eduflow_queue");
        try
        {
            await Update(invite, id: 400);
            throw new InvalidOperationException("Missing enqueue failure");
        }
        catch (PostgresException ex) when (ex.SqlState == "42501") { }
        finally
        {
            await Execute(admin, "GRANT INSERT ON ef.bot_outbox TO eduflow_queue");
        }
        await SqlIs(admin, $"""
            SELECT "TelegramChatId" IS NULL AND NOT EXISTS
                (SELECT FROM ef.bot_inbox WHERE event_key='u:400')
            FROM "Students" WHERE "Id"='{a.Student}'
            """, "binding and inbox roll back together");
        var menu = await Update(invite, id: 400);
        Check(Count(menu) == 3 && (await Update(invite, 72)).ValueKind == JsonValueKind.Undefined, "single use");
        await Expect(first, HttpMethod.Post, Link(a), HttpStatusCode.NotFound);
        await Update(await Issue(second, b));
        Check(Count(await Update("start")) == 2, "one student with two teachers");
        var slots = Button(menu, 1);
        Check((await Update(slots, 72)).ValueKind == JsonValueKind.Undefined, "foreign chat callback");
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
        Check((await Update(send, id: 500)).ValueKind == JsonValueKind.Undefined, "duplicate has no delivery");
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
        var invalid = await Post("updates", new { updateId = 909, chatId = 71, fromId = 72, action = "start" });
        Check(invalid.GetProperty("ack").GetString() == "rejected", "mismatched sender rejected");
        var payload = new { updateId = 910, chatId = 71, fromId = 71, action = "start", tenantId = Guid.NewGuid() };
        var replies = await Task.WhenAll(Post("updates", payload), Post("updates", payload));
        Check(replies[0].ToString() == replies[1].ToString(), "same durable ack");
        var claims = await Task.WhenAll(Claim(), Claim());
        var leased = claims.SelectMany(x => x.EnumerateArray()).Single();
        Check(Count(leased) == 2, "payload cannot choose workspace");
        var taskId = leased.GetProperty("id").GetGuid();
        await Execute(admin, $"UPDATE ef.bot_outbox SET lease_until=now() WHERE id='{taskId}'");
        var again = (await Claim())[0];
        Check(again.GetProperty("id").GetGuid() == taskId, "send without ack redelivered");
        await Finish(leased, status: HttpStatusCode.Conflict);
        await Finish(again, "limited", retryAfter: 90);
        await SqlIs(admin, $"SELECT due_at>now()+interval '80 seconds' FROM ef.bot_outbox WHERE id='{taskId}'", "429");
        for (var attempt = 3; attempt <= 8; attempt++)
        {
            await Execute(admin, $"UPDATE ef.bot_outbox SET due_at=now() WHERE id='{taskId}'");
            await Finish((await Claim())[0], "retry");
        }
        await SqlIs(admin, $"SELECT status='Dead' AND attempts=8 FROM ef.bot_outbox WHERE id='{taskId}'", "retry limit");
        await Post("updates", payload with { updateId = 911 });
        var sentOnce = (await Claim())[0];
        await Finish(sentOnce);
        await Finish(sentOnce);
        Check((await Claim()).GetArrayLength() == 0, "lost ack response is safe");
        // Even a correctly signed private update is not authority to send to an unlinked chat.
        var unlinked = await Post("updates", payload with { updateId = 920, chatId = 99, fromId = 99 });
        Check(unlinked.GetProperty("ack").GetString() == "rejected" && (await Claim()).GetArrayLength() == 0,
            "unlinked private chat gets no delivery");
        await SqlIs(admin, "SELECT NOT EXISTS (SELECT FROM ef.bot_outbox WHERE inbox_key='u:920')",
            "unlinked update cannot enqueue");

        // Simulate stale or malformed stored jobs independently of the SQL write guard.
        await Post("updates", payload with { updateId = 921 });
        await Execute(admin, "UPDATE ef.bot_outbox SET payload=jsonb_set(payload,'{ChatId}','99') WHERE inbox_key='u:921'");
        Check((await Claim()).GetArrayLength() == 0, "chat must match the stored student binding");
        await Post("updates", payload with { updateId = 922 });
        await Execute(admin, "UPDATE ef.bot_outbox SET payload=jsonb_set(payload,'{Bindings}','[]') WHERE inbox_key='u:922'");
        Check((await Claim()).GetArrayLength() == 0, "empty global binding list rejected");
        await SqlIs(admin, """
            SELECT count(*)=2 FROM ef.bot_outbox WHERE inbox_key IN ('u:921','u:922')
                AND status='Dead' AND error_code='stale'
            """, "invalid recipients never reach the worker");
        await Post("updates", payload with { updateId = 912 });
        await Finish((await Claim())[0], "blocked");
        await Post("updates", payload with { updateId = 913 });
        Check((await Claim()).GetArrayLength() == 0, "blocked recipient suppressed");
        await using var runtime = new NpgsqlConnection(Connection("eduflow_runtime"));
        await runtime.OpenAsync();
        await SqlIs(runtime, """
            SELECT count(*)=2 AND bool_and(p.prosecdef AND pg_get_userbyid(p.proowner)='eduflow_queue'
                AND 'search_path=pg_catalog, pg_temp'=ANY(p.proconfig)
                AND NOT has_function_privilege(current_user,p.oid,'EXECUTE')
                AND NOT has_function_privilege('eduflow_accounts',p.oid,'EXECUTE')
                AND NOT EXISTS (SELECT FROM aclexplode(p.proacl) acl WHERE acl.grantee=0))
            FROM pg_proc p WHERE p.pronamespace='ef'::regnamespace AND p.proname IN ('bot_record','bot_enqueue')
            """, "restricted SECURITY DEFINER writers");
        await Denied(runtime, "SET ROLE eduflow_bot_job", "runtime cannot assume job identity");
        await Denied(runtime, "SET ROLE eduflow_bot", "runtime cannot assume delivery identity");
        foreach (var owner in new[] { a, b })
        {
            var body = JsonSerializer.Serialize(new {
                ChatId = 71, Screen = new { Text = "synthetic", Buttons = Array.Empty<object>() },
                Bindings = new[] { new { Route = new { TenantId = owner.Tenant, UserId = owner.User,
                    MemberId = owner.Member }, Student = owner.Student } }
            });
            foreach (var sql in new[] {
                "SELECT ef.bot_record('u:999','accepted')",
                "SELECT ef.bot_record('u:999','rejected')",
                "DELETE FROM ef.bot_inbox WHERE event_key='u:910'",
                "UPDATE ef.bot_inbox SET ack='rejected' WHERE event_key='u:910'",
                $"SELECT ef.bot_enqueue('u:910','forged',71,'{body}'::jsonb)",
                $"SELECT ef.bot_enqueue(NULL,'lesson:forged',71,'{body}'::jsonb)",
                """SELECT ef.bot_enqueue(NULL,'arbitrary',99,'{"ChatId":99,"Bindings":[]}'::jsonb)""",
                $"""UPDATE "Students" SET "TelegramChatId"=99,"TelegramVerifiedAt"=now() WHERE "Id"='{owner.Student}'"""
            })
            {
                await using var tx = await runtime.BeginTransactionAsync();
                await SetScope(runtime, tx, owner.Tenant);
                await Denied(runtime, sql, "tenant setting does not authorize transport writes", tx);
                await tx.RollbackAsync();
            }
        }
        await SqlIs(admin, """
            SELECT (SELECT ack='accepted' FROM ef.bot_inbox WHERE event_key='u:910')
              AND NOT EXISTS (SELECT FROM ef.bot_inbox WHERE event_key='u:999')
              AND NOT EXISTS (SELECT FROM ef.bot_outbox WHERE event_key LIKE '%forged')
            """, "no forged ack or queue item");
        // Check the session_user guard independently of the production EXECUTE ACL.
        foreach (var sql in new[] {
            "SELECT ef.bot_record('u:999','accepted')",
            """SELECT ef.bot_enqueue(NULL,'forged',71,'{"ChatId":71,"Bindings":[{}]}'::jsonb)"""
        })
        {
            await using var tx = await admin.BeginTransactionAsync();
            await Execute(admin, """
                GRANT EXECUTE ON FUNCTION ef.bot_record(text,text), ef.bot_enqueue(text,text,bigint,jsonb)
                    TO eduflow_runtime;
                SET LOCAL SESSION AUTHORIZATION eduflow_runtime
                """, tx);
            await SetScope(admin, tx, a.Tenant);
            await Denied(admin, sql, "writer must reject runtime even with EXECUTE", tx);
            await tx.RollbackAsync();
        }
        await Denied(runtime, "SELECT ef.bot_record('u:999','accepted')", "no unscoped inbox write");
        await Denied(runtime, "SELECT * FROM ef.bot_inbox", "private inbox");
        await Denied(runtime, "SELECT payload FROM ef.bot_outbox", "private payload");
        await Denied(runtime, "SELECT * FROM ef.bot_take(NULL)", "private queue");
        await SqlIs(runtime, "SELECT count(id)=0 FROM ef.bot_outbox", "no unscoped metadata");
        foreach (var owner in new[] { a, b })
        {
            await using var tx = await runtime.BeginTransactionAsync();
            await SetScope(runtime, tx, owner.Tenant);
            await SqlIs(runtime, $"SELECT count(id)>0 AND bool_and(tenant_id='{owner.Tenant}') FROM ef.bot_outbox",
                "only own outbox metadata", tx);
            await tx.RollbackAsync();
        }
        var rotated = "synthetic-rotated-key-0123456789abcdef";
        await File.WriteAllTextAsync(Path.Combine(admin.Host!, "bot.key"), rotated);
        await Post("deliveries/claim", new { }, HttpStatusCode.Unauthorized);
        await Post("deliveries/claim", new { }, key: rotated);
        Console.WriteLine("T0 transport, lease recovery and isolation checks passed.");
        Console.WriteLine("MVP bot HTTP and isolation checks passed.");
    }
}
