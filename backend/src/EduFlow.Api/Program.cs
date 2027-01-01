using EduFlow.Api.Accounts;
using EduFlow.Api.Controllers;
using EduFlow.Api.Workspaces;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
// Telegram's redirect includes the authorization code and state in the request query.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddAccounts(builder.Configuration);

var conn = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(conn))
    throw new InvalidOperationException("Set ConnectionStrings__Default for the runtime role.");

var accountsConn = builder.Configuration.GetConnectionString("Accounts");
builder.Services.AddDbContext<AppDbContext>(o => DatabaseOptions.Configure(o, conn));
builder.Services.AddDbContext<AccountsDbContext>(o => DatabaseOptions.Configure(o, accountsConn ??
    throw new InvalidOperationException("Set ConnectionStrings__Accounts for the separate Accounts role.")));
if (builder.Configuration.GetConnectionString("Bot") is { } botConnection)
{
    builder.Services.AddDbContext<DeliveryDb>(o => DatabaseOptions.Configure(o, botConnection));
    builder.Services.AddDbContext<BotJobDb>(o => DatabaseOptions.Configure(o,
        builder.Configuration.GetConnectionString("BotJob") ?? throw new InvalidOperationException("Set ConnectionStrings__BotJob.")));
}
builder.Services.AddScoped<TenantOperation>();
builder.Services.AddScoped<WorkspaceScopeFilter>();
builder.Services.AddAuthorization(options => options.AddPolicy(WorkspaceHttp.SessionPolicy, policy =>
    policy.AddAuthenticationSchemes(AccountAuthentication.SchemeName).RequireAuthenticatedUser()));

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(builder.Configuration["Frontend:Origin"] ?? "http://localhost:5173")
              .AllowAnyHeader()
              .AllowAnyMethod());
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var expected = db.Database.GetMigrations().ToArray();
    if (expected.Length == 0 || !expected.SequenceEqual(await db.Database.GetAppliedMigrationsAsync()))
        throw new InvalidOperationException("Missing or incompatible database schema. Check the release and run EduFlow.Migrator.");

    await DatabaseOptions.RequireRoleAsync(db, "eduflow_runtime");
    if (scope.ServiceProvider.GetService<DeliveryDb>() is { } delivery)
    {
        await DatabaseOptions.RequireRoleAsync(delivery, "eduflow_bot");
        await DatabaseOptions.RequireRoleAsync(scope.ServiceProvider.GetRequiredService<BotJobDb>(), "eduflow_bot_job");
    }
    await DatabaseOptions.RequireRoleAsync(scope.ServiceProvider.GetRequiredService<AccountsDbContext>(), "eduflow_accounts");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1"))
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
    await next();
    if (context.Response.StatusCode >= 400)
        app.Logger.LogWarning("Audit HTTP {Status} endpoint {Endpoint} trace {Trace}",
            context.Response.StatusCode, context.GetEndpoint()?.DisplayName, context.TraceIdentifier);
});
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();

public partial class Program;
