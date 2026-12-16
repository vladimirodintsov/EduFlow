using EduFlow.Application.Interfaces;
using EduFlow.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var conn = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(conn))
    conn = "Host=localhost;Port=5432;Database=eduflow;Username=eduflow;Password=changeme";

builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(conn));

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

// MVP-схема: создаём БД автоматически (в проде перейти на EF-миграции)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (app.Configuration.GetValue("App:AutoMigrateDb", true))
        db.Database.EnsureCreated();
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
