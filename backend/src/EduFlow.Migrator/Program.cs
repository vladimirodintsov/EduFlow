using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Migrator")
    ?? throw new InvalidOperationException("Set ConnectionStrings__Migrator for a separate, provisioned database.");
var options = new DbContextOptionsBuilder<AppDbContext>();
DatabaseOptions.Configure(options, connection);
await using var db = new AppDbContext(options.Options);
await db.Database.OpenConnectionAsync();
await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(72542198)");

var migrations = db.Database.GetMigrations().ToArray();
var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
if (migrations.Length == 0 || !migrations.Take(applied.Length).SequenceEqual(applied))
    throw new InvalidOperationException("Incompatible EF migration history. Check the database and release.");

if (applied.Length == 0)
{
    const string occupied = """
        SELECT EXISTS (
            SELECT FROM pg_namespace
            WHERE nspname NOT IN ('public', 'ef', 'information_schema') AND nspname !~ '^pg_'
            UNION ALL
            SELECT FROM pg_class WHERE relnamespace IN ('public'::regnamespace, to_regnamespace('ef'))
            UNION ALL
            SELECT FROM pg_proc WHERE pronamespace IN ('public'::regnamespace, to_regnamespace('ef'))
            UNION ALL
            SELECT FROM pg_type WHERE typnamespace IN ('public'::regnamespace, to_regnamespace('ef'))
        ) AS "Value"
        """;
    if (await db.Database.SqlQueryRaw<bool>(occupied).SingleAsync())
    {
        Console.Error.WriteLine("Refusing InitialCreate on a non-empty database without EF history.");
        return 2;
    }
}

if (applied.Length < migrations.Length)
{
    try
    {
        await db.Database.MigrateAsync();
    }
    catch (Npgsql.PostgresException ex) when (ex.SqlState == "EA301")
    {
        Console.Error.WriteLine(ex.MessageText);
        return 3;
    }
}
else
    Console.WriteLine("Schema is current.");
return 0;
