namespace Kouki.PluginHost;

/// <summary>
/// Блок <c>capabilities</c> в <c>module.json</c>: что модуль объявляет до загрузки.
/// </summary>
/// <remarks>
/// Объявления — не украшение: ядро сверяет их с фактической реализацией модуля и
/// помечает модуль <see cref="ModuleLoadStatus.Failed"/>, если провайдер хука или
/// читатель не объявлен, объявлен лишний или значение <see cref="Db"/>/<see cref="Auth"/>
/// вне допустимого набора.
/// </remarks>
public sealed class ModuleCapabilities
{
    /// <summary>Хуки: что модуль отдаёт и что читает.</summary>
    public ModuleHooksCapabilities? Hooks { get; set; }

    /// <summary>Владение БД: <c>own</c> или <c>none</c>.</summary>
    public string? Db { get; set; }

    /// <summary>Требование аутентификации эндпоинтов модуля: <c>host</c>, <c>module</c>, <c>none</c>.</summary>
    public string? Auth { get; set; }
}

/// <summary>Хуки в <c>capabilities</c>: объявленные провайдеры и читатели.</summary>
public sealed class ModuleHooksCapabilities
{
    /// <summary>Имена хуков, которые модуль отдаёт.</summary>
    public IReadOnlyList<string>? Provide { get; set; }

    /// <summary>Имена хуков, которые модуль читает через <c>IHookReader</c>.</summary>
    public IReadOnlyList<string>? Read { get; set; }
}
