using Kouki.Kagedama.Hosting;
using Kouki.Tasks;

namespace Kouki.Tests;

/// <summary>
/// Сборка настроек модуля задач из общих настроек хоста для тестов композиции.
/// В проде это делают сами хосты (composition root), в тестах — этот помощник.
/// </summary>
internal static class KoukiHostSettingsExtensions
{
    /// <summary>Настройки модуля задач из настроек хоста.</summary>
    /// <param name="settings">Настройки хоста.</param>
    /// <returns>Настройки модуля задач.</returns>
    public static TaskModuleOptions ToTaskModuleOptions(this KoukiHostSettings settings) => new()
    {
        ConfidenceThreshold = settings.ConfidenceThreshold,
        DefaultSource = settings.DefaultSource,
        TagMode = settings.TagMode,
        TagModeBySource = settings.TagModeBySource,
        IntentLlm = settings.IntentLlm,
    };
}
