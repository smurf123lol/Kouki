namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Настройки хоста, которые нужны модульным веб-эндпоинтам: лимиты приёма, телеметрия,
/// каталог аудио и режим источника. Хост регистрирует реализацию в DI; модуль читает её
/// через <see cref="IServiceProvider"/> и не зависит от типов конкретного хоста.
/// </summary>
public interface IModuleHostSettings
{
    /// <summary>Вид хоста: <c>api</c>, <c>mcp</c> или <c>bot</c>; от него зависит источник по умолчанию.</summary>
    string HostKind { get; }

    /// <summary>Источник по умолчанию для приёма фраз (см. <see cref="TaskSources"/>).</summary>
    string DefaultSource { get; }

    /// <summary>Порог уверенности классификатора.</summary>
    double ConfidenceThreshold { get; }

    /// <summary>Максимальная длина текста, принимаемая хостом.</summary>
    int MaxTextLength { get; }

    /// <summary>Режим тегов приёма: <c>extract</c> или <c>keep</c>.</summary>
    string TagMode { get; }

    /// <summary>Режим тегов на источник (пусто — как <see cref="TagMode"/>).</summary>
    IReadOnlyDictionary<string, string> TagModeBySource { get; }

    /// <summary>Писать ли журнал запросов телеметрии.</summary>
    bool RequestLogEnabled { get; }

    /// <summary>Сколько строк журнала хранить.</summary>
    int RequestLogMaxRows { get; }

    /// <summary>Каталог аудиозаписей журнала; <c>null</c> — не задан.</summary>
    string? AudioDirectory { get; }

    /// <summary>Предел суммарного объёма аудио в байтах; <c>0</c> — без предела.</summary>
    long AudioMaxBytes { get; }

    /// <summary>Срок хранения аудио в днях; <c>0</c> — не удалять по возрасту.</summary>
    int AudioRetentionDays { get; }

    /// <summary>Срок хранения размеченного аудио в днях; <c>0</c> — как обычного.</summary>
    int AudioLabeledRetentionDays { get; }

    /// <summary>Предел размера голосовой записи в байтах.</summary>
    long MaxVoiceBytes { get; }

    /// <summary>Предел длительности голосовой записи в секундах.</summary>
    int MaxVoiceSeconds { get; }

    /// <summary>Сохранять ли аудио голосового приёма в журнал.</summary>
    bool StoreAudio { get; }
}
