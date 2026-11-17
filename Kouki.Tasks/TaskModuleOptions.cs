using Kouki.Kagedama.Contracts;
using Kouki.Yasabi;

namespace Kouki.Tasks;

/// <summary>
/// То, что хост передаёт модулю задач при регистрации: порог уверенности,
/// источник по умолчанию, режимы тегов и настройки модели для заголовков.
/// </summary>
/// <remarks>
/// Хосты читают свои конфиги и складывают сюда только нужное модулю, поэтому
/// тип не зависит от конфигурации конкретного хоста (api, MCP, бот).
/// </remarks>
public sealed record TaskModuleOptions
{
    /// <summary>Порог уверенности распознавания; ниже него фраза уходит на разбор.</summary>
    public double ConfidenceThreshold { get; init; } = IntakeOptions.DefaultConfidenceThreshold;

    /// <summary>Источник фраз, если запрос его не указал, см. <see cref="TaskSources"/>.</summary>
    public string DefaultSource { get; init; } = TaskSources.Api;

    /// <summary>Режим тегов по умолчанию, см. <see cref="TagModes"/>.</summary>
    public string TagMode { get; init; } = TagModes.Extract;

    /// <summary>
    /// Режим тегов на конкретный источник: ключ — <see cref="TaskSources"/>, значение — <see cref="TagModes"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> TagModeBySource { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Языковая модель для заголовка задачи и автотегов; <c>null</c> или <c>Enabled = false</c> —
    /// работают правила.
    /// </summary>
    public LlmIntentOptions? IntentLlm { get; init; }
}
