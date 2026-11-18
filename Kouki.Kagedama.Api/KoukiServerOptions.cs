using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Hosting;

namespace Kouki.Kagedama.Api;

/// <summary>
/// Настройки HTTP-хоста.
/// </summary>
public sealed class KoukiServerOptions
{
    /// <summary>Имя секции в конфигурации (общее с остальными хостами).</summary>
    public const string SectionName = KoukiHostSettings.SectionName;

    /// <summary>
    /// Путь к файлу SQLite. Относительный разрешается от каталога приложения
    /// (<see cref="AppContext.BaseDirectory"/>), а не от текущего каталога процесса.
    /// </summary>
    public string DatabasePath { get; set; } = "kouki.sqlite";

    /// <summary>
    /// Запретить относительные пути к базе, аудио и модели: на сервере «рядом с dll»
    /// не должно быть сюрпризом. При включении относительный путь — ошибка запуска.
    /// </summary>
    public bool RequireAbsolutePaths { get; set; }

    /// <summary>
    /// Bearer-токен. Пустой токен закрывает API: открытый доступ включается только
    /// явным <see cref="AllowAnonymous"/>.
    /// </summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Разрешить работу без токена. Только для локальной отладки: при выезде за пределы
    /// своей машины API без токена доступен любому в сети.
    /// </summary>
    public bool AllowAnonymous { get; set; }

    /// <summary>
    /// Таймаут одного шага жизненного цикла модуля (<c>IModuleLifecycle</c>), секунды.
    /// По умолчанию 30 с; настройка <c>Kouki:ModulesLifecycleTimeoutSeconds</c>.
    /// </summary>
    public int ModulesLifecycleTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Дополнительные пути API, доступные без токена (кроме всегда открытого <c>/api/health</c>).
    /// </summary>
    /// <remarks>
    /// Список здесь, а не в коде, чтобы временно открыть проверку или приёмник уведомлений
    /// без пересборки: <c>Kouki:PublicPaths:0=/api/telemetry</c>. Совпадение — по префиксу
    /// пути, регистр не важен.
    /// </remarks>
    public string[] PublicPaths { get; set; } = [];

    /// <summary>Порог уверенности распознавания.</summary>
    public double ConfidenceThreshold { get; set; } = 0.75d;

    /// <summary>Хранить аудио голосовых запросов.</summary>
    public bool StoreAudio { get; set; } = true;

    /// <summary>Каталог для аудиозаписей.</summary>
    public string AudioDirectory { get; set; } = "audio";

    /// <summary>Каталог для хранения телеметрии вейк-ворда (сэмплы, аудио).</summary>
    public string TelemetryDirectory { get; set; } = "telemetry";

    /// <summary>
    /// Срок хранения аудиозаписей в днях. По умолчанию 30.
    /// <c>0</c> или отрицательное значение — не удалять по возрасту (удаление по разметке остаётся).
    /// </summary>
    public int AudioRetentionDays { get; set; } = 30;

    /// <summary>
    /// Предел объёма аудио на диске в байтах. <c>0</c> — без предела.
    /// </summary>
    /// <remarks>
    /// Возраст не спасает, если за сутки прилетела тысяча записей: при превышении
    /// лимита чистка удаляет самые старые файлы, пока суммарный размер не влезет.
    /// На сервере стоит 2 ГиБ (<c>Kouki__AudioMaxBytes</c>).
    /// </remarks>
    public long AudioMaxBytes { get; set; }

    /// <summary>
    /// Сколько дней хранить аудио после того, как его разметили, по умолчанию 90.
    /// </summary>
    /// <remarks>
    /// Размеченная запись — это датасет, но одновременно это живая речь человека.
    /// Срок короче общего: пока разметки нет, запись нужна как материал; после разметки
    /// задача выполнена, и держать голос дольше незачем. <c>0</c> — не удалять размеченное
    /// вовсе (например, если собираем датасет для обучения всерьёз).
    /// </remarks>
    public int AudioLabeledRetentionDays { get; set; } = 90;

    /// <summary>
    /// Максимальная длина текста во входных запросах (<c>text</c> у приёма и сравнения
    /// классификаторов), символов. Длинный текст — это уже не фраза: обрезать молча нельзя,
    /// поэтому такой запрос отклоняется.
    /// </summary>
    public int MaxTextLength { get; set; } = 2000;

    /// <summary>
    /// Режим тегов по умолчанию: <c>extract</c> вырезает <c>#теги</c> из фразы, <c>keep</c> оставляет.
    /// Неизвестное значение — ошибка запуска (см. <c>KoukiHosting.AddKoukiCore</c>).
    /// </summary>
    public string TagMode { get; set; } = TagModes.Extract;

    /// <summary>
    /// Режим тегов на отдельный источник: ключ — <see cref="Kouki.Kagedama.Contracts.TaskSources"/>,
    /// значение — <see cref="TagModes"/>. Пример: <c>Kouki__TagModeBySource__station=keep</c>.
    /// </summary>
    public Dictionary<string, string> TagModeBySource { get; set; } = [];
    /// <summary>Максимальный размер голосовой записи, байт.</summary>
    public long MaxVoiceBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>Максимальная длительность голосовой записи, секунд.</summary>
    public int MaxVoiceSeconds { get; set; } = 30;

    /// <summary>
    /// Каталог с моделью sherpa-onnx. Используется только в сборке
    /// с <c>-p:KoukiEnableSherpa=true</c>.
    /// </summary>
    public string SpeechModelDirectory { get; set; } = "models";

    /// <summary>
    /// Язык распознавания. По умолчанию русский; пустая строка — автоопределение.
    /// </summary>
    public string SpeechLanguage { get; set; } = "ru";

    /// <summary>
    /// Каталог с моделью классификации интентов RuBERT (rubert-tiny2-intents.onnx, vocab.txt).
    /// </summary>
    public string IntentModelDirectory { get; set; } = "models/intent";

    /// <summary>
    /// Каталог голоса для озвучивания ответов (<c>*.onnx</c>, <c>tokens.txt</c>);
    /// пустая строка — озвучивание выключено, <c>/api/speech</c> отвечает 503.
    /// </summary>
    public string SpeechVoiceDirectory { get; set; } = "models/tts";

    /// <summary>
    /// Голос по умолчанию для озвучивания ответов (подкаталог в <see cref="SpeechVoiceDirectory"/>).
    /// </summary>
    public string SpeechVoice { get; set; } = "ru_RU-dmitri-medium";

    /// <summary>
    /// Максимальное число загруженных в память моделей голосов (LRU).
    /// </summary>
    public int SpeechMaxLoadedVoices { get; set; } = 2;

    /// <summary>
    /// Включить журнал обращений к API (/api/voice, /api/classify) и сбор телеметрии.
    /// </summary>
    public bool RequestLogEnabled { get; set; } = true;

    /// <summary>
    /// Максимальное число последних записей обращений в таблице actions (кольцевой буфер).
    /// <c>0</c> — не удалять старые записи.
    /// </summary>
    public int RequestLogMaxRows { get; set; } = 10000;

    /// <summary>
    /// Каталог с образами прошивок станции (kouki-station-*.bin) для OTA.
    /// Пустая строка — фича выключена, эндпоинты /api/firmware отвечают 404 firmware-not-configured.
    /// </summary>
    public string FirmwareDirectory { get; set; } = string.Empty;
}
