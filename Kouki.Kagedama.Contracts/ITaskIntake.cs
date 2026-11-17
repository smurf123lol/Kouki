using System.Text.Json.Nodes;

namespace Kouki.Kagedama.Contracts;

/// <summary>
/// Вердикт классификатора в объёме, который нужен другим модулям.
/// </summary>
/// <param name="Intent">Имя интента.</param>
/// <param name="Score">Уверенность модели от 0 до 1.</param>
/// <param name="Model">Имя модели или набора правил, давшего ответ.</param>
/// <param name="JournalId">Запись журнала распознавания, если классификатор её сделал.</param>
public sealed record IntakeIntentSummary(string Intent, double Score, string Model, Guid? JournalId);

/// <summary>
/// Маршрут, по которому прошла фраза: что поняли и что исполнили.
/// </summary>
/// <param name="Intent">Вердикт классификатора.</param>
/// <param name="CommandName">Команда, в которую превратился интент.</param>
/// <param name="Result">Ответ команды, если она исполнялась.</param>
/// <param name="Executed">Была ли исполнена команда.</param>
/// <param name="Error">Причина, по которой команда не исполнена.</param>
public sealed record IntakeRouteView(
    IntakeIntentSummary Intent,
    string? CommandName,
    JsonNode? Result,
    bool Executed,
    string? Error);

/// <summary>
/// Результат приёма фразы в объёме, который нужен другим модулям.
/// </summary>
/// <param name="Task">Задача, которую создала исполненная команда; <c>null</c>, если команда задачу не создавала.</param>
/// <param name="Route">Вердикт распознавания.</param>
/// <param name="AutoExecuted">Была ли команда исполнена сразу.</param>
/// <param name="Outcome">Итог обработки фразы: см. <see cref="ActionOutcomes"/>.</param>
/// <param name="ActionId">Запись журнала действий, по которой можно разобрать, что произошло.</param>
public sealed record IntakeOutcome(
    TaskRecord? Task,
    IntakeRouteView Route,
    bool AutoExecuted,
    string Outcome,
    Guid? ActionId = null)
{
    /// <summary>
    /// Теги, которые действительно записаны задаче (и из фразы, и от модели).
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Приём фраз: текст → интент → команда.
/// </summary>
/// <remarks>
/// Контракт нужен модулям, которые сами фразу не принимают, но должны отдать её
/// единственному приёму (например, голосовому). Реализация живёт в модуле задач.
/// </remarks>
public interface ITaskIntake
{
    /// <summary>
    /// Принимает фразу и доводит её до команды.
    /// </summary>
    /// <param name="text">Фраза человека.</param>
    /// <param name="source">Источник: api, telegram, station, dashboard.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <param name="asrConfidence">Уверенность распознавания речи, если она есть.</param>
    /// <param name="audioPath">Путь к записи для журнала распознавания.</param>
    /// <param name="intentHint">Подсказка интента от сессии.</param>
    /// <param name="tags">Теги, уже вырезанные из фразы; <c>null</c> — вырезать на месте.</param>
    /// <param name="continueDialogue">Признак продолжения предыдущего хода диалога.</param>
    Task<IntakeOutcome> IntakeAsync(
        string text,
        string source,
        CancellationToken cancellationToken = default,
        double? asrConfidence = null,
        string? audioPath = null,
        string? intentHint = null,
        IReadOnlyList<string>? tags = null,
        bool continueDialogue = false);
}
