namespace Kouki.Reminders;

/// <summary>
/// Настройки модуля напоминаний.
/// </summary>
public sealed record ReminderModuleOptions
{
    /// <summary>
    /// Пояс из настроек хоста; <c>null</c> — переменная окружения <c>KOUKI_TIMEZONE</c>
    /// или пояс сервера.
    /// </summary>
    public string? TimeZone { get; init; }
}
