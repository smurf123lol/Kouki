using Kouki.Kagedama.Contracts;

namespace Kouki.Tasks;

/// <summary>
/// Единственный способ создать задачу — через <see cref="TaskFactory"/>.
/// Контракт отдаёт его модулям, которым нужен тот же рецепт создания.
/// </summary>
public sealed class TaskFactoryAdapter : ITaskFactory
{
    /// <inheritdoc />
    public TaskRecord Create(
        string text,
        string source,
        string status = TaskStatuses.New,
        string? metaJson = null,
        DateTimeOffset? now = null) =>
        TaskFactory.Create(text, source, status, metaJson, now);
}
