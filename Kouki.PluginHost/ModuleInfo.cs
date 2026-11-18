using Kouki.Kagedama.Contracts.Modules;

namespace Kouki.PluginHost;

/// <summary>
/// Результат загрузки одного модуля.
/// </summary>
/// <param name="Id">Идентификатор модуля из <c>module.json</c>.</param>
/// <param name="Version">Версия модуля, если манифест её разобрал.</param>
/// <param name="Status">Итог загрузки.</param>
/// <param name="Error">Причина неудачи или пропуска.</param>
/// <param name="Module">Загруженный модуль (только при <see cref="ModuleLoadStatus.Loaded"/>).</param>
/// <param name="EntryAssemblyPath">Путь к входной сборке модуля.</param>
/// <param name="Surfaces">Ограничение поверхностей из <c>module.json</c>; <c>null</c>, если не задано.</param>
public sealed record ModuleInfo(
    string Id,
    Version? Version,
    ModuleLoadStatus Status,
    string? Error,
    IKoukiModule? Module,
    string? EntryAssemblyPath,
    CommandSurfaces? Surfaces)
{
    /// <summary>
    /// Состояние жизненного цикла модуля (T146). Смена состояния — только через
    /// <see cref="ModulesReport.SetLifecycle"/> и <see cref="ModulesReport.MarkFailed"/>:
    /// отчёт остаётся живым и виден health/хукам.
    /// </summary>
    public ModuleLifecycleState Lifecycle { get; init; } = ModuleLifecycleState.Pending;
}
