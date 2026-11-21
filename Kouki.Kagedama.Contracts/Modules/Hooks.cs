using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kouki.Kagedama.Contracts.Modules;

/// <summary>
/// Режим хука.
/// </summary>
public enum HookMode
{
    /// <summary>Снимок состояния: голова несёт <see cref="HookEnvelope.Seq"/>, курсора нет.</summary>
    Snapshot,

    /// <summary>Лента: читатель двигается курсором <see cref="HookEnvelope.NextCursor"/>.</summary>
    Append,
}

/// <summary>
/// Дескриптор хука — публичное описание того, что модуль отдаёт наружу.
/// </summary>
/// <remarks>
/// <para>
/// Дескриптор валидируется ядром при загрузке модуля: имя обязано начинаться с
/// <c>&lt;owner&gt;.</c>, <see cref="Owner"/> — совпадать с префиксом имени, а
/// <see cref="Version"/>/<see cref="Mode"/>/<see cref="TtlMs"/> — быть теми, что
/// хост применит к конверту (модуль не может подменить их в ответе).
/// </para>
/// <para>
/// <see cref="MaxLimit"/> — верхняя граница <c>limit</c> для чтения; запрос
/// клампится хостом в диапазон <c>1..MaxLimit</c>. Поле добавлено ядром P1 T144:
/// спецификация требует кламп «по дескриптору», но в сигнатуре §2.2 поля не было;
/// значение по умолчанию — 200.
/// </para>
/// </remarks>
/// <param name="Name">Имя хука вида <c>&lt;owner&gt;.&lt;что&gt;</c>.</param>
/// <param name="Owner">Владелец — id модуля, отдающего хук.</param>
/// <param name="Version">Версия тела; несовместимое изменение тела — <c>version+1</c>.</param>
/// <param name="Mode">Режим: снимок или лента.</param>
/// <param name="TtlMs">Время жизни кэша ответа в миллисекундах.</param>
/// <param name="Auth">Требование аутентификации: <see cref="HookAuth.Host"/>, <see cref="HookAuth.Module"/> или <see cref="HookAuth.Public"/>.</param>
/// <param name="Readers">Кто может читать: <c>host</c>, <c>*</c>, <c>module:&lt;id&gt;</c>.</param>
/// <param name="DocsPath">Путь к странице банка знаний с описанием тела (необязательно).</param>
/// <param name="MaxLimit">Максимальный <c>limit</c> чтения; кламп <c>1..MaxLimit</c>.</param>
/// <param name="InitContext">Паспорт хука: схема, Adaptive Card шаблон, настройки опроса (необязательно).</param>
public sealed record HookDescriptor(
    string Name,
    string Owner,
    int Version,
    HookMode Mode,
    int TtlMs,
    string Auth,
    IReadOnlyList<string> Readers,
    string? DocsPath = null,
    int MaxLimit = 200,
    JsonObject? InitContext = null);

/// <summary>
/// Запрос чтения хука: параметры страницы ленты.
/// </summary>
/// <param name="Since">Нижняя граница выборки (формат определяет модуль-владелец).</param>
/// <param name="Cursor">Курсор следующей страницы ленты.</param>
/// <param name="Limit">Сколько записей вернуть; хост клампит по дескриптору.</param>
/// <param name="Force">Принудительное чтение в обход TTL-кэша.</param>
public sealed record HookQuery(string? Since = null, string? Cursor = null, int? Limit = null, bool Force = false);

/// <summary>
/// Конверт ответа хука: голова ядра + свободное тело модуля.
/// </summary>
/// <remarks>
/// Голова — правила ядра: <see cref="Hook"/>, <see cref="Owner"/>, <see cref="Version"/>,
/// <see cref="Mode"/> и <see cref="TtlMs"/> сверяются с дескриптором, <see cref="Data"/>
/// ограничивается по размеру и глубине. Тело (<see cref="Data"/>) — правила модуля;
/// ядро не знает предметных полей.
/// </remarks>
/// <param name="Hook">Имя хука.</param>
/// <param name="Owner">Владелец — префикс имени.</param>
/// <param name="Version">Версия тела.</param>
/// <param name="Mode">Режим.</param>
/// <param name="GeneratedAt">Момент формирования ответа.</param>
/// <param name="Seq">Для снимка: последний известный seq.</param>
/// <param name="NextCursor">Для ленты: курсор следующей страницы.</param>
/// <param name="HasMore">Есть ли ещё страница.</param>
/// <param name="TtlMs">Время жизни кэша ответа.</param>
/// <param name="Data">Тело: JSON-объект, ≤ 1 MiB, глубина ≤ 8.</param>
public sealed record HookEnvelope(
    string Hook,
    string Owner,
    int Version,
    HookMode Mode,
    DateTimeOffset GeneratedAt,
    long? Seq,
    string? NextCursor,
    bool HasMore,
    int TtlMs,
    JsonObject Data);

/// <summary>
/// Провайдер хука: модуль-владелец отдаёт данные через него.
/// </summary>
/// <remarks>
/// Регистрируется модулем в DI (<c>ConfigureServices</c>); имя обязано совпадать с
/// дескриптором из <see cref="IHookModule.Hooks"/>. Ядро валидирует конверт и кэширует
/// ответ по <see cref="HookDescriptor.TtlMs"/>.
/// </remarks>
public interface IHookProvider
{
    /// <summary>Имя хука — должно быть объявлено дескриптором модуля.</summary>
    string HookName { get; }

    /// <summary>Читает конверт хука.</summary>
    /// <param name="query">Параметры чтения (limit уже кламплен хостом).</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Конверт хука.</returns>
    ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Чтение хуков из модуля-читателя; внедряется только модулям с
/// <c>capabilities.hooks.read</c>.
/// </summary>
/// <remarks>
/// Связи между модулями идут через ядро: модуль получает читалку, а ядро сверяет
/// <see cref="HookDescriptor.Readers"/> с его id. При наличии разрешения читалка
/// вызывает тот же реестр, что и хост-эндпоинты.
/// </remarks>
public interface IHookReader
{
    /// <summary>Читает хук от имени модуля-читателя.</summary>
    /// <param name="hook">Имя хука.</param>
    /// <param name="query">Параметры чтения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Конверт хука.</returns>
    ValueTask<HookEnvelope> ReadAsync(string hook, HookQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Реестр хуков: дескрипторы загруженных модулей и чтение с проверками ядра.
/// </summary>
public interface IHookRegistry
{
    /// <summary>Все объявленные дескрипторы (по одному на имя хука).</summary>
    IReadOnlyList<HookDescriptor> Descriptors { get; }

    /// <summary>
    /// Читает конверт хука от имени <paramref name="caller"/>.
    /// </summary>
    /// <param name="hook">Имя хука.</param>
    /// <param name="caller">Читатель: <c>host</c> или <c>module:&lt;id&gt;</c>.</param>
    /// <param name="query">Параметры чтения; <c>limit</c> клампится по дескриптору.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Проверенный конверт.</returns>
    /// <exception cref="HookException">Хук неизвестен, читатель запрещён, конверт невалиден.</exception>
    ValueTask<HookEnvelope> ReadAsync(string hook, string caller, HookQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Модуль, отдающий хуки: объявляет дескрипторы, которые ядро проверяет по
/// <c>capabilities.hooks.provide</c> в <c>module.json</c>.
/// </summary>
public interface IHookModule
{
    /// <summary>Дескрипторы хуков модуля.</summary>
    IReadOnlyList<HookDescriptor> Hooks { get; }
}

/// <summary>Требования аутентификации хука/эндпоинтов модуля.</summary>
public static class HookAuth
{
    /// <summary>Хостовый токен (по умолчанию).</summary>
    public const string Host = "host";

    /// <summary>Собственный Bearer модуля.</summary>
    public const string Module = "module";

    /// <summary>Публично — только явным решением в манифесте, по умолчанию не используется.</summary>
    public const string Public = "public";
}

/// <summary>Идентификаторы читателей в <see cref="HookDescriptor.Readers"/>.</summary>
public static class HookCallers
{
    /// <summary>Хост: читает всё.</summary>
    public const string Host = "host";

    /// <summary>Префикс читателя-модуля: <c>module:&lt;id&gt;</c>.</summary>
    public const string ModulePrefix = "module:";

    /// <summary>Любой читатель (осознанное решение владельца).</summary>
    public const string Any = "*";

    /// <summary>Собирает идентификатор читателя-модуля.</summary>
    /// <param name="moduleId">id модуля.</param>
    /// <returns>Строка <c>module:&lt;id&gt;</c>.</returns>
    public static string Module(string moduleId) => ModulePrefix + moduleId;
}

/// <summary>Коды ошибок чтения хуков: попадают в ответ <c>/api/hooks</c> и MCP.</summary>
public static class HookErrorCodes
{
    /// <summary>Хук не объявлен ни одним загруженным модулем.</summary>
    public const string Unknown = "hook_unknown";

    /// <summary>Читатель не указан в <see cref="HookDescriptor.Readers"/>.</summary>
    public const string Forbidden = "hook_forbidden";

    /// <summary>Курсор не разбирается или не применим к режиму хука.</summary>
    public const string BadCursor = "bad_cursor";

    /// <summary>Провайдер отдал конверт, нарушающий правила головы.</summary>
    public const string InvalidEnvelope = "invalid_envelope";

    /// <summary>Для хука нет провайдера (модуль не зарегистрировал реализацию).</summary>
    public const string Unavailable = "hook_unavailable";
}

/// <summary>Ошибка чтения хука с машинным кодом.</summary>
public sealed class HookException : Exception
{
    /// <summary>Создаёт ошибку чтения хука.</summary>
    /// <param name="code">Код из <see cref="HookErrorCodes"/>.</param>
    /// <param name="message">Текст для человека.</param>
    public HookException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Машинный код ошибки.</summary>
    public string Code { get; }
}

/// <summary>
/// Сериализация контракта хуков: camelCase, режим строкой (<c>snapshot</c>/<c>append</c>).
/// </summary>
/// <remarks>
/// Единые настройки для HTTP-эндпоинтов, MCP-инструментов и проверки конверта:
/// ETag/304 и тесты должны видеть один и тот же JSON.
/// </remarks>
public static class HookJson
{
    /// <summary>Настройки сериализации конверта и дескрипторов.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
