namespace Kouki.PluginHost;

/// <summary>
/// Настройки загрузчика модулей.
/// </summary>
/// <remarks>
/// В хостах Kouki приходят из секции <c>Kouki:Modules</c>: <c>ModulesPath</c> —
/// каталог с модулями, <c>EnabledModules</c> — необязательный белый список.
/// </remarks>
public sealed class PluginLoaderOptions
{
    /// <summary>Каталог, в подкаталогах которого лежат модули (<c>&lt;id&gt;/&lt;version&gt;/module.json</c>).</summary>
    public string ModulesPath { get; init; } = string.Empty;

    /// <summary>
    /// Белый список id модулей. Пустой список — грузить все модули с <c>enabled: true</c>.
    /// </summary>
    public IReadOnlyCollection<string> EnabledModules { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Таймаут одного вызова <see cref="Kouki.Kagedama.Contracts.Modules.IModuleLifecycle"/>
    /// (старт и остановка), секунды. По умолчанию 30 с; в хостах — настройка
    /// <c>Kouki:ModulesLifecycleTimeoutSeconds</c>.
    /// </summary>
    public int LifecycleTimeoutSeconds { get; init; } = 30;
}
