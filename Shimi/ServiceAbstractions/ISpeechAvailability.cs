namespace Kouki.Shimi.ServiceAbstractions;

/// <summary>
/// Необязательная возможность слуха: реализация сама знает, что распознавание или
/// синтез не подключены, и умеет назвать причину.
/// </summary>
/// <remarks>
/// Нужна эндпоинтам, которые отвечают 503 с человеческой причиной, не дожидаясь
/// исключения из <see cref="ISpeechTranscriber.TranscribeAsync"/>. Конкретные классы
/// реализации (например, заглушки модуля <c>un</c>) эндпоинтам знать не нужно —
/// это убирает зависимость модулей от чужой сборки (T149).
/// </remarks>
public interface ISpeechAvailability
{
    /// <summary>Подключён ли слух на самом деле.</summary>
    bool IsSpeechAvailable { get; }

    /// <summary>Причина, по которой слух недоступен; <c>null</c> — доступен.</summary>
    string? UnavailableReason { get; }
}

/// <summary>
/// Помощник для эндпоинтов: единая точка, где из распознавателя достаётся причина
/// недоступности, если он её сообщает.
/// </summary>
public static class SpeechAvailability
{
    /// <summary>
    /// Причина недоступности распознавания или <c>null</c>, если распознаватель
    /// не объявляет её (значит, его можно звать).
    /// </summary>
    /// <param name="transcriber">Распознаватель из DI.</param>
    /// <returns>Текст причины для 503 или <c>null</c>.</returns>
    public static string? UnavailableReasonOf(ISpeechTranscriber transcriber)
    {
        ArgumentNullException.ThrowIfNull(transcriber);
        return transcriber is ISpeechAvailability { IsSpeechAvailable: false } availability
            ? availability.UnavailableReason ?? "Распознавание речи недоступно."
            : null;
    }
}
