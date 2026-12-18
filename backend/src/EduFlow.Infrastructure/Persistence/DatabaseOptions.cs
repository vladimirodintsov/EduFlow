using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace EduFlow.Infrastructure.Persistence;

public sealed class DatabaseOptions : IDesignTimeDbContextFactory<AppDbContext>
{
    public static void Configure(DbContextOptionsBuilder options, string connection)
    {
        var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = "public", NoResetOnClose = false, Multiplexing = false };
        options.UseNpgsql(settings.ConnectionString, pg =>
            pg.MigrationsHistoryTable("__EFMigrationsHistory", "ef"));
    }

    public static async Task RequireRoleAsync(DbContext db, string role)
    {
        var valid = await db.Database.SqlQuery<bool>($"""
            SELECT current_user = {role} AND session_user = {role}
                AND NOT (rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb OR rolinherit)
                AND NOT EXISTS (SELECT FROM pg_auth_members WHERE member = r.oid)
                AND NOT EXISTS (SELECT FROM pg_class WHERE relowner = r.oid)
                AS "Value"
            FROM pg_roles r WHERE r.rolname = current_user
            """).SingleAsync();
        if (!valid)
            throw new InvalidOperationException($"Expected the restricted PostgreSQL role {role}.");
    }

    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        Configure(options, "Host=localhost;Database=design;Username=design");
        return new AppDbContext(options.Options);
    }
}
