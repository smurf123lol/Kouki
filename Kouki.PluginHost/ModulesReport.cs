using System.Reflection;
using Kouki.Kagedama.Contracts.Modules;

namespace Kouki.PluginHost;

/// <summary>
/// Итог загрузки каталога модулей.
/// </summary>
/// <remarks>
/// Отчёт — единственный источник данных для хоста: сборки с командами для
/// <c>AddMugura</c>, MCP-инструменты для <c>tools/list</c>, карта «сборка → модуль»
/// для политики доступа и список ошибок для health-эндпоинта.
/// </remarks>
public sealed class ModulesReport
{
    private readonly Dictionary<Assembly, string> _assemblyOwners = new();

    /// <summary>Создаёт отчёт по результатам загрузки.</summary>
    /// <param name="modules">Все модули в порядке обхода каталога.</param>
    public ModulesReport(IReadOnlyList<ModuleInfo> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        Modules = modules;

        foreach (ModuleInfo module in modules)
        {
            if (module.Status != ModuleLoadStatus.Loaded || module.Module is null)
            {
                continue;
            }

            foreach (Assembly assembly in module.Module.CommandAssemblies)
            {
                _assemblyOwners.TryAdd(assembly, module.Id);
            }
        }

        CommandAssemblies = _assemblyOwners.Keys.ToArray();
        McpTools = modules
            .Where(module => module.Status == ModuleLoadStatus.Loaded && module.Module is not null)
            .SelectMany(module => module.Module!.McpTools)
            .ToArray();
    }

    /// <summary>Все модули, включая пропущенные и сломанные.</summary>
    public IReadOnlyList<ModuleInfo> Modules { get; }

    /// <summary>Только успешно загруженные модули.</summary>
    public IEnumerable<ModuleInfo> LoadedModules
        => Modules.Where(module => module.Status == ModuleLoadStatus.Loaded);

    /// <summary>Сборки с командами загруженных модулей (без повторов).</summary>
    public IReadOnlyCollection<Assembly> CommandAssemblies { get; }

    /// <summary>MCP-инструменты, объявленные загруженными модулями.</summary>
    public IReadOnlyCollection<ModuleToolDescriptor> McpTools { get; }

    /// <summary>Карта «сборка с командами → id модуля-владельца».</summary>
    public IReadOnlyDictionary<Assembly, string> AssemblyOwners => _assemblyOwners;

    /// <summary>Были ли модули, которые не удалось загрузить.</summary>
    public bool HasFailures => Modules.Any(module => module.Status == ModuleLoadStatus.Failed);

    /// <summary>Ищет модуль по id.</summary>
    /// <param name="id">Идентификатор модуля.</param>
    /// <returns>Описание модуля или <c>null</c>.</returns>
    public ModuleInfo? Find(string id)
        => Modules.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal));
}
