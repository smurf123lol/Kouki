using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kouki.PluginHost;

/// <summary>
/// Загружает модули Kouki из каталога в отдельные <c>AssemblyLoadContext</c>.
/// </summary>
/// <remarks>
/// <para>
/// Загрузка двухфазная, потому что хосту важно, <em>когда</em> сервисы модуля
/// попадают в контейнер. <see cref="Load"/> читает манифесты, создаёт контексты
/// загрузки, валидирует контракт и экземпляры — но ничего не регистрирует в
/// контейнере хоста. <see cref="ApplyServices"/> вызывается после
/// <c>AddKoukiCore</c>/<c>AddMugura</c>: сервисы каждого модуля собираются на
/// временной коллекции, а в хост переносятся только дескрипторы тех
/// <c>ServiceType</c>, которых у хоста ещё нет (<c>AddMugura</c> и ядро —
/// first-wins/TryAdd-семантика). Иначе модуль перекрывал бы ядро.
/// </para>
/// <para>
/// Загрузчик fail-closed на уровне модуля: сломанный модуль помечается
/// <see cref="ModuleLoadStatus.Failed"/> и не роняет хост; остальные модули
/// загружаются. Причина всегда попадает в <see cref="ModuleInfo.Error"/>,
/// чтобы health-эндпоинт хоста показал её человеку.
/// </para>
/// <para>
/// Раскладка каталога — <c>&lt;ModulesPath&gt;/&lt;id&gt;/&lt;version&gt;/module.json</c>.
/// Модуль может быть выложен несколькими версиями: загружается самая старшая
/// (с версией из манифеста, а не из числа), остальные версии того же id
/// помечаются <see cref="ModuleLoadStatus.Skipped"/> с причиной
/// «superseded by &lt;version&gt;». Белый список хоста
/// (<see cref="PluginLoaderOptions.EnabledModules"/>) понимает <c>id</c>
/// (последняя версия) и <c>id@1.2.3</c> (точная версия). Точный пин строгий:
/// если запрошенной версии в каталоге нет, модуль с этим id не загружается и
/// получает внятную ошибку. Отключённый модуль id не бронирует: включённая
/// версия того же id загрузится.
/// </para>
/// <para>
/// <see cref="IKoukiModule.ConfigureServices"/> проверяется во время
/// <see cref="Load"/> на одноразовой коллекции: модуль, падающий в конфигурации,
/// сразу получает <see cref="ModuleLoadStatus.Failed"/> и его сборки с командами
/// не попадают в <see cref="ModulesReport.CommandAssemblies"/> (иначе команды
/// нерабочего модуля оказались бы в реестре хоста). Хост применяет сервисы
/// отдельным вызовом <see cref="ApplyServices"/>.
/// </para>
/// <para>
/// Загрузчик ничего не знает о конкретных модулях: он читает <c>module.json</c>,
/// создаёт контекст загрузки, вызывает <see cref="IKoukiModule.ConfigureServices"/>
/// и отдаёт хосту отчёт со сборками команд, MCP-инструментами и картой
/// «сборка → модуль».
/// </para>
/// </remarks>
public sealed class PluginLoader
{
    private const string ManifestFileName = "module.json";

    private static readonly JsonSerializerOptions ManifestJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PluginLoaderOptions _options;
    private readonly ILogger<PluginLoader>? _logger;

    private readonly List<ModuleInfo> _modules = new();
    private readonly List<LoadedModule> _loaded = new();
    private readonly Dictionary<string, ModuleCapabilities> _capabilities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _hookOwners = new(StringComparer.Ordinal);

    private ModulesReport? _report;
    private bool _servicesApplied;

    /// <summary>Создаёт загрузчик.</summary>
    /// <param name="options">Каталог модулей и необязательный белый список.</param>
    /// <param name="logger">Логгер хоста; может быть <c>null</c>.</param>
    public PluginLoader(PluginLoaderOptions options, ILogger<PluginLoader>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.ModulesPath))
        {
            throw new ArgumentException(
                "PluginLoaderOptions.ModulesPath не задан: загрузчику нужен каталог модулей.",
                nameof(options));
        }

        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Загружает модули каталога: манифесты, контексты загрузки, экземпляры и
    /// проверка конфигурации. Сервисы в контейнер хоста не добавляются — для
    /// этого есть <see cref="ApplyServices"/>.
    /// </summary>
    /// <returns>Отчёт: что загружено, что пропущено и что сломалось.</returns>
    /// <exception cref="InvalidOperationException">Повторный вызов <see cref="Load"/>.</exception>
    public ModulesReport Load()
    {
        if (_report is not null)
        {
            throw new InvalidOperationException(
                "Load уже вызывался: загрузчик загружает каталог один раз, повторный вызов продублировал бы регистрации.");
        }

        _modules.Clear();
        _loaded.Clear();

        string modulesPath = _options.ModulesPath;
        if (!Directory.Exists(modulesPath))
        {
            _logger?.LogWarning("Каталог модулей {ModulesPath} не найден: загружать нечего.", modulesPath);
            _report = new ModulesReport(_modules, _capabilities);
            return _report;
        }

        string[] manifests = Directory.EnumerateFiles(modulesPath, ManifestFileName, SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        List<ModuleCandidate> candidates = new();
        foreach (string manifestPath in manifests)
        {
            ModuleCandidate? candidate = ReadCandidate(manifestPath, _modules);
            if (candidate is not null)
            {
                candidates.Add(candidate);
            }
        }

        // Отключённые и не прошедшие белый список модули отсеиваются до бронирования id:
        // отключённая версия не должна мешать загрузке включённой версии того же id.
        List<ModuleCandidate> eligible = new();
        foreach (ModuleCandidate candidate in candidates)
        {
            if (!candidate.Manifest.Enabled)
            {
                _logger?.LogInformation(
                    "Модуль {Id} {Version} пропущен: enabled: false.", candidate.Id, candidate.Version);
                _modules.Add(Skipped(candidate, "Модуль отключён в module.json (enabled: false)."));
                continue;
            }

            if (!IsAllowedByEnabledModules(candidate.Id, candidate.Version))
            {
                _logger?.LogInformation(
                    "Модуль {Id} {Version} пропущен: не входит в EnabledModules.", candidate.Id, candidate.Version);
                _modules.Add(Skipped(candidate, "Модуль не входит в EnabledModules хоста."));
                continue;
            }

            eligible.Add(candidate);
        }

        // Один id — одна загруженная версия: точный пин id@version, иначе самая старшая.
        foreach (IGrouping<string, ModuleCandidate> group in eligible
                     .GroupBy(candidate => candidate.Id, StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            ModuleCandidate[] versions = group.OrderByDescending(candidate => candidate.Version).ToArray();
            Version[] pins = PinsFor(group.Key);

            ModuleCandidate? winner;
            if (pins.Length > 0)
            {
                ModuleCandidate[] pinnedVersions = versions
                    .Where(candidate => pins.Contains(candidate.Version))
                    .ToArray();

                if (pinnedVersions.Length == 0)
                {
                    string requested = string.Join(", ", pins.Select(version => version.ToString()));
                    foreach (ModuleCandidate candidate in versions)
                    {
                        _modules.Add(Failed(candidate,
                            $"Запрошенная версия {requested} модуля '{candidate.Id}' не найдена в каталоге."));
                    }

                    continue;
                }

                winner = pinnedVersions[0];
            }
            else
            {
                winner = versions[0];
            }

            foreach (ModuleCandidate candidate in versions)
            {
                if (ReferenceEquals(candidate, winner))
                {
                    continue;
                }

                if (candidate.Version == winner.Version)
                {
                    _modules.Add(Failed(candidate,
                        $"Дубликат id модуля '{candidate.Id}': версия {candidate.Version} уже занята другим каталогом."));
                    continue;
                }

                _modules.Add(Skipped(candidate,
                    $"superseded by {winner.Version}: загружается версия {winner.Version}."));
            }

            ModuleInfo info = LoadCandidate(winner);
            if (info.Status == ModuleLoadStatus.Loaded && info.Module is not null)
            {
                if (_capabilities.Count > 0 || winner.Capabilities is not null)
                {
                    _capabilities[winner.Id] = winner.Capabilities ?? new ModuleCapabilities();
                }
            }

            _modules.Add(info);
            if (info.Status == ModuleLoadStatus.Loaded && info.Module is not null)
            {
                _loaded.Add(new LoadedModule(info, info.Module, winner.Capabilities));
            }
        }

        // Дубли имён команд между модулями и объявления хуков проверяются после того,
        // как состав загрузки определён: обе проверки могут перевести модуль в failed,
        // и его команды/хуки не должны попасть в отчёт.
        DetectDuplicateCommands();
        ApplyHooksValidation();

        _report = new ModulesReport(_modules, _capabilities);
        return _report;
    }

    /// <summary>
    /// Ищет дубли имён команд: внутри одного модуля и между модулями — модуль failed.
    /// </summary>
    /// <remarks>
    /// <see cref="Mugura.Registry.CommandRegistry"/> бросает на дубле, и падал бы весь хост.
    /// Поэтому конфликт разрешается здесь, до <c>AddMugura</c>: модуль, объявивший имя
    /// дважды или уже занятое другим модулем, уходит в <c>failed</c> с причиной
    /// <c>duplicate_command:&lt;name&gt;</c>, остальные работают. Дубли внутри модуля
    /// проверяются по его собственным сборкам: имя, встреченное второй раз в том же
    /// наборе, — тоже ошибка модуля, а не хоста.
    /// </remarks>
    private void DetectDuplicateCommands()
    {
        Dictionary<string, string> owners = new(StringComparer.Ordinal);

        foreach (LoadedModule loaded in _loaded.ToArray())
        {
            List<string> names = new();
            foreach (Assembly assembly in loaded.Module.CommandAssemblies)
            {
                foreach (CommandSurfaceInfo command in CommandSurfaceCatalog.Describe(assembly))
                {
                    names.Add(command.CommandName);
                }
            }

            string? duplicate = FindDuplicateCommand(names, owners, loaded.Info.Id);

            if (duplicate is not null)
            {
                FailLoaded(loaded.Info.Id, $"duplicate_command:{duplicate}");
                continue;
            }

            foreach (string name in names)
            {
                owners[name] = loaded.Info.Id;
            }
        }
    }

    /// <summary>
    /// Первое имя, которое модуль объявляет повторно или которое занято другим модулем.
    /// </summary>
    /// <param name="names">Имена команд модуля в порядке объявления.</param>
    /// <param name="owners">Имя команды → модуль, уже занявший его.</param>
    /// <param name="moduleId">Идентификатор проверяемого модуля.</param>
    /// <returns>Дублирующееся имя или <c>null</c>, если конфликтов нет.</returns>
    private static string? FindDuplicateCommand(
        List<string> names,
        Dictionary<string, string> owners,
        string moduleId)
    {
        HashSet<string> localNames = new(StringComparer.Ordinal);

        foreach (string name in names)
        {
            // Дубль внутри модуля: то же имя уже объявлено его предыдущей командой.
            if (!localNames.Add(name))
            {
                return name;
            }

            if (owners.TryGetValue(name, out string? owner)
                && !string.Equals(owner, moduleId, StringComparison.Ordinal))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>Проверяет объявленные хуки у модулей, оставшихся загруженными.</summary>
    private void ApplyHooksValidation()
    {
        foreach (LoadedModule loaded in _loaded.ToArray())
        {
            string? hooksError = ValidateHooks(loaded.Info.Id, loaded.Capabilities, loaded.Module);
            if (hooksError is not null)
            {
                FailLoaded(loaded.Info.Id, hooksError);
            }
        }
    }

    /// <summary>Переводит уже добавленный загруженный модуль в <c>failed</c> и убирает его из состава.</summary>
    private void FailLoaded(string moduleId, string error)
    {
        ModuleInfo[] modules = [.. _modules];
        for (int index = 0; index < modules.Length; index++)
        {
            if (!string.Equals(modules[index].Id, moduleId, StringComparison.Ordinal)
                || modules[index].Status != ModuleLoadStatus.Loaded)
            {
                continue;
            }

            modules[index] = Failed(moduleId, modules[index].Version, error);
        }

        _modules.Clear();
        _modules.AddRange(modules);
        _loaded.RemoveAll(loaded => string.Equals(loaded.Info.Id, moduleId, StringComparison.Ordinal));
    }

    /// <summary>
    /// Применяет сервисы загруженных модулей к контейнеру хоста.
    /// </summary>
    /// <remarks>
    /// Вызывается после <c>AddKoukiCore</c>/<c>AddMugura</c>: модуль конфигурирует
    /// временную <see cref="ServiceCollection"/>, а в хост копируются только
    /// дескрипторы типов, которых у хоста нет. Это сохраняет first-wins-семантику
    /// ядра и модулей Kouki: модуль не может перекрыть уже зарегистрированный сервис.
    /// </remarks>
    /// <param name="services">Коллекция сервисов хоста.</param>
    /// <exception cref="InvalidOperationException">Вызов до <see cref="Load"/> или повторный вызов.</exception>
    public void ApplyServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (_report is null)
        {
            throw new InvalidOperationException("Сначала вызовите Load(): применять сервисы модулей нечего.");
        }

        if (_servicesApplied)
        {
            throw new InvalidOperationException(
                "ApplyServices уже вызывался: повторное применение сервисов модулей запрещено.");
        }

        _servicesApplied = true;

        // Типы, которые уже заняты хостом (ядро, модули Kouki, регистрации хоста):
        // дескрипторы модуля для них не переносим — иначе модуль перекрыл бы хост.
        // Коллекционные типы (IHookProvider, ICommandHandler<>, ICommandValidator<>)
        // копятся из всех модулей: иначе первый загруженный модуль занимал бы
        // ServiceType и провайдеры остальных терялись. IHostedService в модулях
        // запрещён (T146: модуль уходит в failed, вместо него — IModuleLifecycle),
        // поэтому коллекцией он не считается.
        var hostTypes = new HashSet<Type>(services.Select(descriptor => descriptor.ServiceType));
        var appliedTypes = new HashSet<Type>();
        List<ModuleInfo> modules = _modules.ToList();

        foreach (LoadedModule loaded in _loaded)
        {
            ServiceCollection staging = new();
            try
            {
                loaded.Module.ConfigureServices(staging);
            }
            catch (Exception exception)
            {
                string error =
                    $"ConfigureServices модуля упал: {exception.GetType().Name}: {exception.Message}";
                _logger?.LogWarning("Модуль {Id} не применён: {Error}", loaded.Info.Id, error);

                int index = modules.FindIndex(module =>
                    string.Equals(module.Id, loaded.Info.Id, StringComparison.Ordinal) &&
                    module.Version == loaded.Info.Version);
                if (index >= 0)
                {
                    modules[index] = loaded.Info with
                    {
                        Status = ModuleLoadStatus.Failed,
                        Lifecycle = ModuleLifecycleState.Failed,
                        Error = error,
                        Module = null,
                        EntryAssemblyPath = null,
                    };
                }

                continue;
            }

            if (staging.Any(descriptor =>
                    descriptor.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)))
            {
                string error = "hosted_service_forbidden: используйте IModuleLifecycle";
                _logger?.LogWarning("Модуль {Id} не применён: {Error}", loaded.Info.Id, error);

                int index = modules.FindIndex(module =>
                    string.Equals(module.Id, loaded.Info.Id, StringComparison.Ordinal) &&
                    module.Version == loaded.Info.Version);
                if (index >= 0)
                {
                    modules[index] = loaded.Info with
                    {
                        Status = ModuleLoadStatus.Failed,
                        Lifecycle = ModuleLifecycleState.Failed,
                        Error = error,
                        Module = null,
                        EntryAssemblyPath = null,
                    };
                }

                continue;
            }

            foreach (IGrouping<Type, ServiceDescriptor> group in staging.GroupBy(d => d.ServiceType))
            {
                if (group.Key == typeof(IModuleLifecycle))
                {
                    // Жизненный цикл модуля живёт в DI хоста под ключом = id модуля:
                    // ModuleLifecycleHost находит реализации по отчёту, не задевая
                    // одноимённые сервисы других модулей.
                    foreach (ServiceDescriptor descriptor in group)
                    {
                        services.Add(ToKeyedLifecycle(descriptor, loaded.Info.Id));
                    }

                    continue;
                }

                if (hostTypes.Contains(group.Key))
                {
                    continue;
                }

                bool collects = IsMultiRegistration(group.Key);
                if (!collects && !appliedTypes.Add(group.Key))
                {
                    continue;
                }

                appliedTypes.Add(group.Key);
                foreach (ServiceDescriptor descriptor in group)
                {
                    services.Add(descriptor);
                }
            }

            if (_capabilities.TryGetValue(loaded.Info.Id, out ModuleCapabilities? capabilities)
                && capabilities.Hooks?.Read is { Count: > 0 })
            {
                string readerId = loaded.Info.Id;
                services.AddKeyedSingleton<IHookReader>(
                    readerId,
                    (provider, _) => new HookReader(provider.GetRequiredService<HookRegistry>(), readerId));
            }
        }

        _modules.Clear();
        _modules.AddRange(modules);
        _report.Update(modules);
    }

    /// <summary>
    /// Тип-коллекция: его дескрипторы от разных модулей не конфликтуют, а копятся
    /// (<see cref="IEnumerable{T}"/>-резолв). Для остальных типов хост применяет
    /// first-wins, как и раньше. <c>IHostedService</c> здесь намеренно нет:
    /// в модулях он запрещён (T146), официальный механизм — <see cref="IModuleLifecycle"/>.
    /// </summary>
    private static bool IsMultiRegistration(Type serviceType)
    {
        if (serviceType == typeof(IHookProvider))
        {
            return true;
        }

        if (!serviceType.IsGenericType)
        {
            return false;
        }

        Type definition = serviceType.GetGenericTypeDefinition();
        return definition == typeof(Kouki.Mugura.Handlers.ICommandHandler<>)
            || definition == typeof(Kouki.Mugura.Validators.ICommandValidator<>);
    }

    /// <summary>
    /// Переносит дескриптор <see cref="IModuleLifecycle"/> в хост keyed-регистрацией
    /// с ключом = id модуля: разные модули не перекрывают друг друга, а
    /// <see cref="ModuleLifecycleHost"/> находит реализацию по отчёту.
    /// </summary>
    private static ServiceDescriptor ToKeyedLifecycle(ServiceDescriptor descriptor, string moduleId)
    {
        if (descriptor.ImplementationInstance is IModuleLifecycle instance)
        {
            return ServiceDescriptor.KeyedSingleton<IModuleLifecycle>(moduleId, instance);
        }

        if (descriptor.ImplementationFactory is not null)
        {
            Func<IServiceProvider, object> factory = descriptor.ImplementationFactory;
            return ServiceDescriptor.KeyedSingleton<IModuleLifecycle>(
                moduleId,
                (provider, _) => (IModuleLifecycle)factory(provider));
        }

        if (descriptor.ImplementationType is not null)
        {
            return ServiceDescriptor.KeyedSingleton(
                typeof(IModuleLifecycle), moduleId, descriptor.ImplementationType);
        }

        throw new InvalidOperationException(
            $"Не удалось перенести IModuleLifecycle модуля '{moduleId}': " +
            "дескриптор не содержит ни типа, ни фабрики, ни экземпляра.");
    }

    /// <summary>Читает и валидирует манифест; ошибки складывает в <paramref name="failures"/>.</summary>
    private ModuleCandidate? ReadCandidate(string manifestPath, List<ModuleInfo> failures)
    {
        string moduleDirectory = Path.GetDirectoryName(manifestPath) ?? string.Empty;
        string fallbackId = Path.GetFileName(
            Path.GetDirectoryName(Path.GetDirectoryName(manifestPath)) ?? string.Empty);

        ModuleManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ModuleManifest>(File.ReadAllText(manifestPath), ManifestJsonOptions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            failures.Add(Failed(fallbackId, null, $"module.json не читается как JSON: {exception.Message}"));
            return null;
        }

        if (manifest is null)
        {
            failures.Add(Failed(fallbackId, null, "module.json пуст: ожидался объект манифеста."));
            return null;
        }

        string id = manifest.Id?.Trim() ?? string.Empty;
        if (id.Length == 0)
        {
            failures.Add(Failed(fallbackId, null, "module.json: не задан id."));
            return null;
        }

        if (!Regex.IsMatch(id, KoukiModuleContract.IdPattern, RegexOptions.CultureInvariant))
        {
            failures.Add(Failed(id, null,
                $"Недопустимый id модуля '{id}': ожидается шаблон {KoukiModuleContract.IdPattern}."));
            return null;
        }

        if (!Version.TryParse(manifest.Version, out Version? version))
        {
            failures.Add(Failed(id, null,
                $"module.json: version '{manifest.Version}' не разбирается как System.Version."));
            return null;
        }

        if (manifest.ApiVersion != KoukiModuleContract.Version)
        {
            failures.Add(Failed(id, version,
                $"Несовместимая версия контракта модуля: apiVersion {manifest.ApiVersion}, хост поддерживает {KoukiModuleContract.Version}."));
            return null;
        }

        if (!ModuleSurfacePolicy.TryParse(manifest.Surfaces, out CommandSurfaces surfaces, out string? surfacesError))
        {
            failures.Add(Failed(id, version, surfacesError!));
            return null;
        }

        if (!TryValidateCapabilities(id, version, manifest.Capabilities, failures))
        {
            return null;
        }

        CommandSurfaces? manifestSurfaces = manifest.Surfaces is null ? null : surfaces;
        return new ModuleCandidate(id, version, moduleDirectory, manifest, manifestSurfaces, manifest.Capabilities);
    }

    /// <summary>Проверяет модуль по белому списку хоста: <c>id</c> или <c>id@version</c>.</summary>
    private bool IsAllowedByEnabledModules(string id, Version version)
    {
        if (_options.EnabledModules.Count == 0)
        {
            return true;
        }

        foreach (string? raw in _options.EnabledModules)
        {
            string entry = raw?.Trim() ?? string.Empty;
            if (entry.Length == 0)
            {
                continue;
            }

            if (string.Equals(entry, id, StringComparison.Ordinal) ||
                string.Equals(entry, $"{id}@{version}", StringComparison.Ordinal))
            {
                return true;
            }

            // Для id есть точный пин: версия выбирается ниже, остальные версии получат
            // «superseded by <pin>», а не «не входит в EnabledModules».
            if (entry.StartsWith($"{id}@", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Точные пины <c>id@version</c> из белого списка хоста.</summary>
    private Version[] PinsFor(string id)
    {
        List<Version> pins = new();
        string prefix = $"{id}@";

        foreach (string? raw in _options.EnabledModules)
        {
            string entry = raw?.Trim() ?? string.Empty;
            if (!entry.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (Version.TryParse(entry[prefix.Length..], out Version? version))
            {
                pins.Add(version);
            }
        }

        return pins.ToArray();
    }

    /// <summary>Загружает выбранную версию модуля (без регистрации сервисов в хосте).</summary>
    private ModuleInfo LoadCandidate(ModuleCandidate candidate)
    {
        string id = candidate.Id;
        Version version = candidate.Version;
        ModuleManifest manifest = candidate.Manifest;
        string moduleDirectory = candidate.ModuleDirectory;

        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
        {
            return Failed(candidate, "module.json: не задан entryAssembly.");
        }

        if (manifest.EntryAssembly != Path.GetFileName(manifest.EntryAssembly))
        {
            return Failed(candidate,
                $"module.json: entryAssembly '{manifest.EntryAssembly}' должен быть именем файла без каталогов.");
        }

        string entryAssemblyPath = Path.GetFullPath(Path.Combine(moduleDirectory, manifest.EntryAssembly!));
        if (!File.Exists(entryAssemblyPath))
        {
            return Failed(candidate, $"Входная сборка модуля не найдена: {entryAssemblyPath}.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            return Failed(candidate, "module.json: не задан entryType.");
        }

        try
        {
            ModuleLoadContext context = new(id, entryAssemblyPath);
            Assembly assembly = context.LoadFromAssemblyPath(entryAssemblyPath);
            Type? entryType = assembly.GetType(manifest.EntryType!, throwOnError: false);
            if (entryType is null)
            {
                return Failed(candidate, $"Тип входа не найден в сборке модуля: {manifest.EntryType}.");
            }

            if (!typeof(IKoukiModule).IsAssignableFrom(entryType))
            {
                return Failed(candidate, $"Тип входа не реализует IKoukiModule: {manifest.EntryType}.");
            }

            IKoukiModule module;
            try
            {
                module = (IKoukiModule)Activator.CreateInstance(entryType)!;
            }
            catch (Exception exception)
            {
                return Failed(candidate,
                    $"Не удалось создать экземпляр модуля: {exception.GetType().Name}: {exception.Message}");
            }

            if (module.ApiVersion != KoukiModuleContract.Version)
            {
                return Failed(candidate,
                    $"Модуль объявляет ApiVersion {module.ApiVersion}, хост поддерживает {KoukiModuleContract.Version}.");
            }

            if (!string.Equals(module.Id, id, StringComparison.Ordinal))
            {
                return Failed(candidate, $"Модуль объявляет id '{module.Id}', а module.json — '{id}'.");
            }

            if (module.CommandAssemblies is null)
            {
                return Failed(candidate, "Модуль вернул null вместо CommandAssemblies.");
            }

            // Проверка конфигурации: модуль, падающий в ConfigureServices, не должен
            // попасть в CommandAssemblies — команды сломанного модуля в реестре хоста
            // вводили бы в заблуждение (сервисы-то не применились). Сам перенос
            // дескрипторов делает ApplyServices; здесь — одноразовая коллекция.
            ServiceCollection staging = new();
            try
            {
                module.ConfigureServices(staging);
            }
            catch (Exception exception)
            {
                return Failed(candidate,
                    $"ConfigureServices модуля упал: {exception.GetType().Name}: {exception.Message}");
            }

            _logger?.LogInformation("Модуль {Id} {Version} загружен из {Path}.", id, version, entryAssemblyPath);
            return new ModuleInfo(
                id, version, ModuleLoadStatus.Loaded, null, module, entryAssemblyPath, candidate.ManifestSurfaces);
        }
        catch (Exception exception)
        {
            return Failed(candidate,
                $"Не удалось загрузить входную сборку модуля: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// Проверяет объявленные возможности до загрузки модуля: владение БД, требование
    /// аутентификации и синтаксис имён хуков.
    /// </summary>
    private static bool TryValidateCapabilities(
        string id,
        Version version,
        ModuleCapabilities? capabilities,
        List<ModuleInfo> failures)
    {
        if (capabilities is null)
        {
            return true;
        }

        string? db = capabilities.Db;
        if (!string.IsNullOrWhiteSpace(db) && db is not ("own" or "none"))
        {
            failures.Add(new ModuleInfo(
                id, version, ModuleLoadStatus.Failed,
                $"module.json: capabilities.db '{db}' — ожидается 'own' или 'none'.", null, null, null)
                {
                    Lifecycle = ModuleLifecycleState.Failed,
                });
            return false;
        }

        string? auth = capabilities.Auth;
        if (!string.IsNullOrWhiteSpace(auth) && auth is not ("host" or "module" or "none"))
        {
            failures.Add(new ModuleInfo(
                id, version, ModuleLoadStatus.Failed,
                $"module.json: capabilities.auth '{auth}' — ожидается 'host', 'module' или 'none'.", null, null, null)
                {
                    Lifecycle = ModuleLifecycleState.Failed,
                });
            return false;
        }

        HashSet<string> provided = new(StringComparer.Ordinal);
        foreach (string? raw in capabilities.Hooks?.Provide ?? Array.Empty<string>())
        {
            string name = raw?.Trim() ?? string.Empty;
            if (!IsHookNameOf(id, name))
            {
                failures.Add(new ModuleInfo(
                    id, version, ModuleLoadStatus.Failed,
                    $"module.json: capabilities.hooks.provide '{raw}' вне пространства модуля '{id}'.", null, null, null)
                {
                    Lifecycle = ModuleLifecycleState.Failed,
                });
                return false;
            }

            if (!provided.Add(name))
            {
                failures.Add(new ModuleInfo(
                    id, version, ModuleLoadStatus.Failed,
                    $"module.json: capabilities.hooks.provide повторяет хук '{name}'.", null, null, null)
                {
                    Lifecycle = ModuleLifecycleState.Failed,
                });
                return false;
            }
        }

        foreach (string? raw in capabilities.Hooks?.Read ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                failures.Add(new ModuleInfo(
                    id, version, ModuleLoadStatus.Failed,
                    "module.json: capabilities.hooks.read содержит пустое имя хука.", null, null, null)
                {
                    Lifecycle = ModuleLifecycleState.Failed,
                });
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Сверяет фактическую реализацию <see cref="IHookModule"/> с объявленными
    /// возможностями: дескрипторы в пространстве модуля, объявленные в
    /// <c>capabilities.hooks.provide</c>, без повторов между модулями.
    /// </summary>
    private string? ValidateHooks(string moduleId, ModuleCapabilities? capabilities, IKoukiModule module)
    {
        ModuleHooksCapabilities? declared = capabilities?.Hooks;
        IReadOnlyList<string> provide = declared?.Provide ?? Array.Empty<string>();

        if (module is not IHookModule hookModule)
        {
            return provide.Count == 0
                ? null
                : $"module.json объявляет хуки ({string.Join(", ", provide)}), но модуль не реализует IHookModule.";
        }

        IReadOnlyList<HookDescriptor> hooks = hookModule.Hooks ?? Array.Empty<HookDescriptor>();
        if (hooks.Count == 0)
        {
            return provide.Count == 0
                ? null
                : $"module.json объявляет хуки ({string.Join(", ", provide)}), но модуль не вернул ни одного дескриптора.";
        }

        HashSet<string> declaredNames = new(StringComparer.Ordinal);
        foreach (HookDescriptor hook in hooks)
        {
            if (!IsHookNameOf(moduleId, hook.Name) || !string.Equals(hook.Owner, moduleId, StringComparison.Ordinal))
            {
                return $"Дескриптор хука '{hook.Name}' вне пространства модуля '{moduleId}' (owner '{hook.Owner}').";
            }

            if (hook.Version <= 0)
            {
                return $"Дескриптор хука '{hook.Name}': version должна быть положительной.";
            }

            if (hook.TtlMs < 0)
            {
                return $"Дескриптор хука '{hook.Name}': ttlMs не может быть отрицательным.";
            }

            if (!Enum.IsDefined(hook.Mode))
            {
                return $"Дескриптор хука '{hook.Name}': неизвестный mode '{(int)hook.Mode}'.";
            }

            if (hook.Auth is not (HookAuth.Host or HookAuth.Module or HookAuth.Public))
            {
                return $"Дескриптор хука '{hook.Name}': auth '{hook.Auth}' — ожидается host, module или public.";
            }

            if (hook.MaxLimit <= 0)
            {
                return $"Дескриптор хука '{hook.Name}': maxLimit должен быть положительным.";
            }

            if (hook.Readers is null || hook.Readers.Count == 0)
            {
                return $"Дескриптор хука '{hook.Name}': readers пуст — хук никто не прочитает.";
            }

            foreach (string? reader in hook.Readers)
            {
                if (!IsValidHookReader(reader))
                {
                    return $"Дескриптор хука '{hook.Name}': недопустимый readers '{reader}'.";
                }
            }

            if (!provide.Contains(hook.Name, StringComparer.Ordinal))
            {
                return $"Хук '{hook.Name}' реализован, но не объявлен в capabilities.hooks.provide.";
            }

            if (!declaredNames.Add(hook.Name))
            {
                return $"Дубликат дескриптора хука '{hook.Name}' в модуле '{moduleId}'.";
            }

            if (_hookOwners.TryGetValue(hook.Name, out string? owner))
            {
                return $"Хук '{hook.Name}' уже объявлен модулем '{owner}': имена хуков уникальны.";
            }
        }

        foreach (string declaredName in provide)
        {
            if (!declaredNames.Contains(declaredName))
            {
                return $"module.json объявляет провайдер '{declaredName}', но модуль не вернул его дескриптор.";
            }
        }

        foreach (string name in declaredNames)
        {
            _hookOwners[name] = moduleId;
        }

        return null;
    }

    private static bool IsHookNameOf(string owner, string? hookName)
    {
        if (string.IsNullOrWhiteSpace(hookName))
        {
            return false;
        }

        return hookName!.StartsWith(owner + ".", StringComparison.Ordinal) &&
               hookName.Length > owner.Length + 1 &&
               !hookName.Any(char.IsWhiteSpace);
    }

    private static bool IsValidHookReader(string? reader)
    {
        if (string.IsNullOrWhiteSpace(reader))
        {
            return false;
        }

        return reader is HookCallers.Host or HookCallers.Any ||
               (reader!.StartsWith(HookCallers.ModulePrefix, StringComparison.Ordinal) &&
                reader.Length > HookCallers.ModulePrefix.Length);
    }

    private ModuleInfo Failed(ModuleCandidate candidate, string error)
        => Failed(candidate.Id, candidate.Version, error);

    private ModuleInfo Failed(string id, Version? version, string error)
    {
        _logger?.LogWarning("Модуль {Id} не загружен: {Error}", id, error);
        return new ModuleInfo(id, version, ModuleLoadStatus.Failed, error, null, null, null)
        {
            Lifecycle = ModuleLifecycleState.Failed,
        };
    }

    private ModuleInfo Skipped(ModuleCandidate candidate, string reason)
        => new(candidate.Id, candidate.Version, ModuleLoadStatus.Skipped, reason, null, null,
            candidate.ManifestSurfaces)
        {
            Lifecycle = ModuleLifecycleState.Stopped,
        };

    /// <summary>Разобранный кандидат на загрузку (ещё до выбора версии).</summary>
    private sealed record ModuleCandidate(
        string Id,
        Version Version,
        string ModuleDirectory,
        ModuleManifest Manifest,
        CommandSurfaces? ManifestSurfaces,
        ModuleCapabilities? Capabilities);

    /// <summary>Загруженный модуль, чьи сервисы ещё нужно применить.</summary>
    private sealed record LoadedModule(ModuleInfo Info, IKoukiModule Module, ModuleCapabilities? Capabilities);
}
