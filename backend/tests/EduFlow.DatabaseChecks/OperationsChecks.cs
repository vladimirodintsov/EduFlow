using System.Diagnostics;
using System.Text.Json;
using Npgsql;

internal sealed partial class TenantChecks
{
    private async Task OperationsChecks(Fixture owner, HttpClient browser)
    {
        await Execute(admin, """
            CREATE ROLE test_ops LOGIN IN ROLE eduflow_operator;
            CREATE ROLE test_review LOGIN IN ROLE eduflow_operator;
            """);
        async Task<JsonElement> Run(string arguments, int expected = 0, string login = "test_ops")
        {
            var file = Path.Combine(admin.Host!, login);
            await File.WriteAllTextAsync(file, Connection(login));
            var start = new ProcessStartInfo("dotnet",
                $"backend/src/EduFlow.Ops/bin/Debug/net10.0/EduFlow.Ops.dll {arguments}")
                { RedirectStandardOutput = true, UseShellExecute = false };
            start.Environment["EDUFLOW_OPS_FILE"] = file;
            using var child = Process.Start(start)!;
            var output = await child.StandardOutput.ReadToEndAsync();
            await child.WaitForExitAsync();
            Check(expected != 1 || output.Contains("denied"), "explicit refusal");
            Check(child.ExitCode == expected, $"CLI {arguments} exit {child.ExitCode}");
            Check(!output.Contains("ChatId") && !output.Contains("synthetic") && !output.Contains("token"), "safe output");
            return output.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(output);
        }

        Task<JsonElement> Apply(string action, Guid id, int expected = 0, string login = "test_ops") =>
            Run($"{action} {id} OPS-123 --apply", expected, login);
        async Task Approve(string action, Guid id)
        {
            await Apply(action, id, 4);
            await Apply(action, id, 1);
            await Apply(action, id, 0, "test_review");
        }

        var dead = await Lookup(910);
        await using var op = new NpgsqlConnection(Connection("test_ops"));
        await op.OpenAsync();
        foreach (var sql in new[] { "SELECT * FROM ef.bot_outbox", "SELECT * FROM ef.audit",
            "DELETE FROM ef.audit", """SELECT * FROM "Students" """, "SET ROLE eduflow_ops_owner" })
            await Denied(op, sql, "limited operator");
        await using var runtime = new NpgsqlConnection(Connection("eduflow_runtime"));
        await runtime.OpenAsync();
        await Denied(runtime, $"SELECT ef.ops('status','{dead}','')", "no runtime ops");
        await Denied(runtime, "SELECT * FROM ef.audit", "no runtime audit");
        await SqlIs(admin, "SELECT EXISTS(SELECT FROM ef.audit WHERE actor IS NOT NULL AND action='student.binding')",
            "binding audit");
        Check((await Run("inbox 909")).GetProperty("ack").GetString() == "rejected", "Inbox rejection");
        var status = await Run("status", 3);
        Check(status.GetProperty("dead").GetInt32() >= 5 &&
            status.GetProperty("workerSeconds").ValueKind == JsonValueKind.Number, "queue alarm and heartbeat");
        Check((await Run($"inspect {dead}")).GetProperty("ack").GetString() == "accepted", "Inbox correlation");
        await Execute(admin, "UPDATE ef.worker SET polled=now()-interval '3 minutes'");
        Check((await Run("status", 3)).GetProperty("worker").GetString() == "stale", "lost worker");
        await Run($"retry {dead} OPS-123", 2);
        async Task<Guid> Lookup(int update) =>
            (Guid)(await new NpgsqlCommand($"SELECT id FROM ef.bot_outbox WHERE inbox_key='u:{update}'", admin)
                .ExecuteScalarAsync())!;
        await Apply("retry", dead, 1);
        await Approve("unblock", await Lookup(912));
        await Apply("retry", dead);
        await Apply("retry", dead, 1);
        await Apply("retry", await Lookup(921), 1);
        await Apply("purge-stale", dead, 1);
        var beforePurge = await Run("status", 3);
        await Apply("purge-stale", await Lookup(921));
        var afterPurge = await Run("status", 3);
        Check(afterPurge.GetProperty("dead").GetInt32() == beforePurge.GetProperty("dead").GetInt32() - 1 &&
            afterPurge.GetProperty("purged").GetInt32() == 1, "purged tombstones do not page the operator");
        await SqlIs(admin, "SELECT payload IS NULL AND status='Dead' FROM ef.bot_outbox WHERE inbox_key='u:921'",
            "stale tombstone");
        await Execute(admin, $"UPDATE ef.bot_outbox SET status='Leased',lease_until=now()+interval '1 hour' WHERE id='{dead}'");
        await Apply("release", dead, 1);
        await Apply("purge-stale", dead, 1);
        await Execute(admin, $"UPDATE ef.bot_outbox SET lease_until=now() WHERE id='{dead}'");
        await Apply("release", dead);
        await SqlIs(admin, $"SELECT status='Ready' AND payload IS NOT NULL AND attempts=0 FROM ef.bot_outbox WHERE id='{dead}'",
            "single requeue preserves delivery");
        await Apply("block-tenant", owner.Tenant);
        await JobDenied(owner, EduFlow.Infrastructure.Accounts.WorkspaceResult.Unavailable, "CLI workspace lock");
        await Approve("restore-tenant", owner.Tenant);
        await Apply("revoke", owner.User);
        await Expect(browser, HttpMethod.Get, Students, System.Net.HttpStatusCode.Unauthorized);
        await Apply("block-user", owner.User);
        await JobDenied(owner, EduFlow.Infrastructure.Accounts.WorkspaceResult.Forbidden, "CLI user lock");
        await Approve("restore-user", owner.User);
        await Expect(browser, HttpMethod.Get, Students, System.Net.HttpStatusCode.Unauthorized);
        await SqlIs(admin, """
            SELECT count(*) FILTER(WHERE outcome='requested')=count(*) FILTER(WHERE outcome<>'requested')
                AND bool_or(outcome='denied') AND bool_or(outcome='ok') FROM ef.audit WHERE ticket='OPS-123'
            """, "operator audit");
        Console.WriteLine("A8 CLI, audit, revocation and monitoring checks passed.");
    }
}
