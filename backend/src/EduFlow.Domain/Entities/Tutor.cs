namespace EduFlow.Domain.Entities;

/// <summary>Репетитор — единственный тип аккаунта в веб-кабинете. MVP без регистрации: один tutor-аккаунт.</summary>
public class Tutor
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Chat id преподавателя в Telegram для уведомлений и дайджеста.</summary>
    public long? TelegramChatId { get; set; }
    /// <summary>Токен для внутренних вызовов из telegram-бота (заголовок X-Bot-Token).</summary>
    public string BotApiToken { get; set; } = string.Empty;
    /// <summary>Правило отмен по умолчанию: за сколько часов ученик может отменить/перенести бесплатно.</summary>
    public int DefaultCancelCutoffHours { get; set; } = 24;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
