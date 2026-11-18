namespace Kouki.PluginHost;

/// <summary>Итог попытки загрузить модуль.</summary>
public enum ModuleLoadStatus
{
    /// <summary>Модуль загружен, сервисы зарегистрированы.</summary>
    Loaded,

    /// <summary>Модуль загрузить не удалось; причина в <c>Error</c>.</summary>
    Failed,

    /// <summary>Модуль сознательно пропущен (отключён в манифесте или не входит в EnabledModules).</summary>
    Skipped,
}
