using EduFlow.Application.Interfaces;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var conn = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(conn))
    throw new InvalidOperationException("Set ConnectionStrings__Default for the runtime role.");

builder.Services.AddDbContext<AppDbContext>(o => DatabaseOptions.Configure(o, conn));

// MVP: CoreService работает с абстрактным DbContext, чтобы Application не зависел от Infrastructure
builder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<AppDbContext>());

var appSettings = new AppSettings(
    TutorName: builder.Configuration["App:TutorName"] ?? "Репетитор",
    BotUsername: builder.Configuration["App:BotUsername"] ?? "eduflow_bot",
    AdminToken: builder.Configuration["App:AdminToken"] ?? Environment.GetEnvironmentVariable("ADMIN_TOKEN") ?? "change-me-admin",
    BotToken: builder.Configuration["App:BotToken"] ?? Environment.GetEnvironmentVariable("BOT_API_TOKEN") ?? "change-me-bot");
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
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseAuthorization();
app.MapControllers();

app.Run();
