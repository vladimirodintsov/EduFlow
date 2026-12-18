using EduFlow.Api.Accounts;
using EduFlow.Application.Interfaces;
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

builder.Services.AddDbContext<AppDbContext>(o => DatabaseOptions.Configure(o, conn));

// MVP: CoreService работает с абстрактным DbContext, чтобы Application не зависел от Infrastructure
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AppDbContext>());

var profileId = builder.Environment.IsDevelopment()
    ? builder.Configuration.GetValue<Guid?>("App:SyntheticTutorId")
    : null;
var appSettings = new AppSettings(
    TutorName: builder.Configuration["App:TutorName"] ?? "Репетитор",
    BotUsername: builder.Configuration["App:BotUsername"] ?? "eduflow_bot",
    AdminToken: builder.Configuration["App:AdminToken"] ?? Environment.GetEnvironmentVariable("ADMIN_TOKEN") ?? "change-me-admin",
    BotToken: builder.Configuration["App:BotToken"] ?? Environment.GetEnvironmentVariable("BOT_API_TOKEN") ?? "change-me-bot",
    SyntheticTutorId: profileId);
builder.Services.AddSingleton(appSettings);
builder.Services.AddScoped<ICoreService, CoreService>();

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

    if (profileId is null || profileId == Guid.Empty)
        throw new InvalidOperationException("Legacy API requires Development and App__SyntheticTutorId until A6.");
    if (!await db.Tutors.AnyAsync(t => t.Id == profileId))
        await SyntheticProfile.CreateAsync(db, profileId.Value, appSettings.TutorName);
    await scope.ServiceProvider.GetRequiredService<ICoreService>().GetTutorAsync();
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
});
app.UseCors();
app.UseRateLimiter();
app.UseWhen(context => context.Request.Path.StartsWithSegments("/api/v1"), branch => branch.UseAuthentication());
app.UseAuthorization();
app.MapControllers();

app.Run();

public partial class Program;
