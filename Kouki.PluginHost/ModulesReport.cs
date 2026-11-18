using System.Reflection;
using Kouki.Kagedama.Contracts.Modules;

namespace Kouki.PluginHost;

/// <summary>
/// Итог загрузки каталога модулей.
/// </summary>
/// <remarks>
/// <para>
/// Отчёт — единственный источник данных для хоста: сборки с командами для
/// <c>AddMugura</c>, MCP-инструменты для <c>tools/list</c>, карта «сборка → модуль»
/// для политики доступа и список ошибок для health-эндпоинта.
/// </para>
/// <para>
/// Отчёт живёт дольше одной фазы: <see cref="PluginLoader.Load"/> создаёт его по
/// манифестам, а <see cref="PluginLoader.ApplyServices"/> может перевести модуль
/// в <see cref="ModuleLoadStatus.Failed"/>, если тот упал в
/// <see cref="IKoukiModule.ConfigureServices"/>. Поэтому свойства отчёта всегда
/// считаются по текущему списку модулей, а не по снимку времени загрузки.
/// </para>
/// </remarks>
public sealed class ModulesReport
{
    private readonly IReadOnlyDictionary<string, ModuleCapabilities> _capabilities;

    private IReadOnlyList<ModuleInfo> _modules;

    /// <summary>Создаёт отчёт по результатам загрузки.</summary>
    /// <param name="modules">Все модули в порядке обхода каталога.</param>
    /// <param name="capabilities">
    /// Объявленные возможности из <c>module.json</c> по id модуля; <c>null</c> — без объявлений.
    /// </param>
    public ModulesReport(
        IReadOnlyList<ModuleInfo> modules,
        IReadOnlyDictionary<string, ModuleCapabilities>? capabilities = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = modules;
        _capabilities = capabilities ?? new Dictionary<string, ModuleCapabilities>(StringComparer.Ordinal);
    }

    /// <summary>Все модули, включая пропущенные и сломанные.</summary>
    public IReadOnlyList<ModuleInfo> Modules => _modules;

    /// <summary>Только успешно загруженные модули.</summary>
    public IEnumerable<ModuleInfo> LoadedModules
        => _modules.Where(module => module.Status == ModuleLoadStatus.Loaded);

    /// <summary>Сборки с командами загруженных модулей (без повторов).</summary>
    public IReadOnlyCollection<Assembly> CommandAssemblies
        => AssemblyOwners.Keys.ToArray();

    /// <summary>MCP-инструменты, объявленные загруженными модулями.</summary>
    public IReadOnlyCollection<ModuleToolDescriptor> McpTools
        => LoadedModules
            .Where(module => module.Module is not null)
            .SelectMany(module => module.Module!.McpTools)
            .ToArray();

    /// <summary>
    /// Дескрипторы хуков загруженных модулей в порядке загрузки (T144).
    /// </summary>
    /// <remarks>
    /// Источник — <see cref="IHookModule.Hooks"/> модуля; ядро уже проверило, что
    /// каждый дескриптор объявлен в <c>capabilities.hooks.provide</c> и что имя не
    /// повторяется между модулями. Пустой список — штатное состояние: модулей с
    /// хуками нет.
    /// </remarks>
    public IReadOnlyList<HookDescriptor> Hooks
        => HookModules
            .Where(module => module.Module is IHookModule)
            .SelectMany(module => ((IHookModule)module.Module!).Hooks)
            .ToArray();

    /// <summary>Модули, объявившие чтение чужих хуков (<c>capabilities.hooks.read</c>).</summary>
    /// <remarks>
    /// Хосту эти id нужны, чтобы внедрить <see cref="IHookReader"/> именно читающим
    /// модулям; сам факт чтения ядро ещё раз проверяет по <see cref="HookDescriptor.Readers"/>.
    /// </remarks>
    public IReadOnlyList<string> HookReaderModuleIds
        => _modules
            .Where(module => module.Status == ModuleLoadStatus.Loaded)
            .Where(module => _capabilities.TryGetValue(module.Id, out ModuleCapabilities? capabilities)
                             && capabilities.Hooks?.Read is { Count: > 0 })
            .Select(module => module.Id)
            .ToArray();

    /// <summary>
    /// Модули, отдающие хуки (<see cref="IHookModule"/>), включая упавшие.
    /// </summary>
    /// <remarks>
    /// Упавший модуль остаётся в списке дескрипторов: клиент должен видеть, что хук
    /// есть, но сейчас недоступен (T146 П2: чтение такого хука даёт
    /// <c>hook_unavailable</c>, а не <c>hook_unknown</c>). Модуль без экземпляра
    /// (упал на загрузке/ConfigureServices) дескрипторов не приносит.
    /// </remarks>
    public IEnumerable<ModuleInfo> HookModules
        => _modules.Where(module => module.Module is IHookModule);

    /// <summary>Объявленные возможности модуля (T144); <c>null</c>, если манифест их не задавал.</summary>
    /// <param name="moduleId">Идентификатор модуля.</param>
    internal ModuleCapabilities? CapabilitiesOf(string moduleId)
        => _capabilities.TryGetValue(moduleId, out ModuleCapabilities? capabilities) ? capabilities : null;

    /// <summary>Карта «сборка с командами → id модуля-владельца».</summary>
    public IReadOnlyDictionary<Assembly, string> AssemblyOwners
    {
        get
        {
            var owners = new Dictionary<Assembly, string>();

            // Сломанный модуль остаётся в карте владельцев: гейт команд обязан узнать,
            // что команда принадлежит failed-модулю, и отказать, а не счесть её хостовой.
            foreach (ModuleInfo module in _modules)
            {
                if (module.Module is null)
                {
                    continue;
                }

                foreach (Assembly assembly in module.Module.CommandAssemblies)
                {
                    owners.TryAdd(assembly, module.Id);
                }
            }

            return owners;
        }
    }

    /// <summary>Были ли модули, которые не удалось загрузить.</summary>
    public bool HasFailures => _modules.Any(module => module.Status == ModuleLoadStatus.Failed);

    /// <summary>Ищет модуль по id.</summary>
    /// <param name="id">Идентификатор модуля.</param>
    /// <returns>Описание модуля или <c>null</c>.</returns>
    public ModuleInfo? Find(string id)
        => _modules.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Ограничение поверхностей из <c>module.json</c> для команды из указанной сборки.
    /// </summary>
    /// <param name="assembly">Сборка с командами.</param>
    /// <returns>Ограничение или <c>null</c>, если модуль не найден или ограничения нет.</returns>
    public CommandSurfaces? ManifestSurfacesOf(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        if (!AssemblyOwners.TryGetValue(assembly, out string? moduleId))
        {
            return null;
        }

        return Find(moduleId)?.Surfaces;
    }

    /// <summary>
    /// Помечает модуль сломанным, не останавливая хост: fail-closed на модуль.
    /// </summary>
    /// <remarks>
    /// Используется, когда модуль падает уже после загрузки — например, в
    /// <see cref="IKoukiWebModule.MapEndpoints"/>. Статус <c>failed</c> и текст причины
    /// видны в <c>health.modules</c>; остальные модули продолжают работать.
    /// </remarks>
    /// <param name="moduleId">Идентификатор модуля.</param>
    /// <param name="error">Причина отказа для health и логов.</param>
    public void MarkFailed(string moduleId, string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(error);

        ModuleInfo[] modules = [.. _modules];
        bool found = false;
        for (int index = 0; index < modules.Length; index++)
        {
            if (!string.Equals(modules[index].Id, moduleId, StringComparison.Ordinal))
            {
                continue;
            }

            found = true;
            modules[index] = modules[index] with
            {
                Status = ModuleLoadStatus.Failed,
                Lifecycle = ModuleLifecycleState.Failed,
                Error = error,
            };
        }

        if (!found)
        {
            throw new InvalidOperationException($"Модуль '{moduleId}' не найден в отчёте загрузки.");
        }

        _modules = modules;
    }

    /// <summary>Меняет состояние жизненного цикла модуля (T146).</summary>
    /// <param name="moduleId">Идентификатор модуля.</param>
    /// <param name="lifecycle">Новое состояние.</param>
    /// <exception cref="InvalidOperationException">Модуль не найден в отчёте.</exception>
    public void SetLifecycle(string moduleId, ModuleLifecycleState lifecycle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        ModuleInfo[] modules = [.. _modules];
        bool found = false;
        for (int index = 0; index < modules.Length; index++)
        {
            if (!string.Equals(modules[index].Id, moduleId, StringComparison.Ordinal))
            {
                continue;
            }

            found = true;
            modules[index] = modules[index] with { Lifecycle = lifecycle };
        }

        if (!found)
        {
            throw new InvalidOperationException($"Модуль '{moduleId}' не найден в отчёте загрузки.");
        }

        _modules = modules;
    }

    /// <summary>Текущее состояние жизненного цикла модуля (T146).</summary>
    /// <param name="moduleId">Идентификатор модуля.</param>
    /// <returns>Состояние; <see cref="ModuleLifecycleState.Pending"/>, если модуля нет в отчёте.</returns>
    public ModuleLifecycleState LifecycleOf(string moduleId)
        => Find(moduleId)?.Lifecycle ?? ModuleLifecycleState.Pending;

    /// <summary>
    /// Заменяет список модулей: загрузчик сообщает, что часть модулей упала на
    /// применении сервисов.
    /// </summary>
    /// <param name="modules">Новый список модулей.</param>
    internal void Update(IReadOnlyList<ModuleInfo> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _modules = modules;
    }
}
