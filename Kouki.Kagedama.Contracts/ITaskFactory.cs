namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Создание записи задачи из фразы.
/// </summary>
/// <remarks>
/// Задача рождается в одном месте — <c>TaskFactory</c> модуля задач. Контракт нужен
/// модулям, которые создают задачу сами (например, журнал при разметке), чтобы
/// не тянуть реализацию модуля задач.
/// </remarks>
public interface ITaskFactory
{
    /// <summary>
    /// Создаёт запись задачи из текста фразы.
    /// </summary>
    /// <param name="text">Фраза человека.</param>
    /// <param name="source">Источник, см. <see cref="TaskSources"/>.</param>
    /// <param name="status">Начальный статус, см. <see cref="TaskStatuses"/>.</param>
    /// <param name="metaJson">Служебная мета или null.</param>
    /// <param name="now">Момент создания; по умолчанию — текущий.</param>
    TaskRecord Create(
        string text,
        string source,
        string status = TaskStatuses.New,
        string? metaJson = null,
        DateTimeOffset? now = null);
}
