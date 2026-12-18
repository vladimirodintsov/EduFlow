namespace EduFlow.Application.Interfaces;

/// <summary>Настройки приложения (маппятся из appsettings/env в Api).</summary>
public record AppSettings(
    string TutorName = "Репетитор",
    string BotUsername = "eduflow_bot",
    string AdminToken = "change-me-admin",
    string? BotToken = null,
    Guid? SyntheticTutorId = null);
