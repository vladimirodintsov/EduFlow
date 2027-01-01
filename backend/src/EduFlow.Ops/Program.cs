using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

Guid id = Guid.Empty;
if (args.Length == 0 || !(args switch
{
    ["inbox", _] => Regex.IsMatch(args[1], @"\A[0-9]{1,18}\z"),
    ["status"] => true,
    ["inspect", _] => Guid.TryParseExact(args[1], "D", out id),
    ["retry" or "release" or "unblock" or "block-user" or "block-tenant" or "restore-user"
        or "restore-tenant" or "revoke" or "purge-stale", _, _, "--apply"] =>
        Guid.TryParseExact(args[1], "D", out id) && id != Guid.Empty &&
        Regex.IsMatch(args[2], @"\AOPS-[1-9][0-9]{0,11}\z"),
    _ => false
}))
{
    Console.Error.WriteLine("status | inbox UPDATE_ID | inspect UUID | ACTION UUID OPS-123 --apply (see docs/OPERATIONS.md)");
    return 2;
}

try
{
    var path = Environment.GetEnvironmentVariable("EDUFLOW_OPS_FILE")!;
    await using var db = new NpgsqlConnection((await File.ReadAllTextAsync(path)).Trim());
    await db.OpenAsync();
    await using var command = new NpgsqlCommand("SELECT ef.ops($1,$2,$3)::text", db);
    command.Parameters.AddWithValue(args[0]);
    command.Parameters.AddWithValue(id);
    command.Parameters.AddWithValue(args.Length == 4 ? args[2] : args[0] == "inbox" ? args[1] : "");
    var output = (string)(await command.ExecuteScalarAsync())!;
    using var result = JsonDocument.Parse(output);
    Console.WriteLine(output);
    return result.RootElement.GetProperty("result").GetString() switch
    {
        "ok" => 0, "alert" => 3, "pending" => 4, _ => 1
    };
}
catch (Exception)
{
    Console.Error.WriteLine("Operation unavailable. Check credentials and audit before retry.");
    return 1;
}
