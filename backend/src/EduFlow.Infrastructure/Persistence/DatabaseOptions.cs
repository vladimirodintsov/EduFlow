using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace EduFlow.Infrastructure.Persistence;

public sealed class DatabaseOptions : IDesignTimeDbContextFactory<AppDbContext>
{
    public static void Configure(DbContextOptionsBuilder options, string connection)
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = "public" };
        options.UseNpgsql(settings.ConnectionString, pg =>
            pg.MigrationsHistoryTable("__EFMigrationsHistory", "ef"));
    }

    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        Configure(options, "Host=localhost;Database=design;Username=design");
        return new AppDbContext(options.Options);
    }
}
