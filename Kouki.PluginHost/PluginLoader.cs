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
            _report = new ModulesReport(_modules);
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
            _modules.Add(info);
            if (info.Status == ModuleLoadStatus.Loaded && info.Module is not null)
            {
                _loaded.Add(new LoadedModule(info, info.Module));
            }
        }

        _report = new ModulesReport(_modules);
        return _report;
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
        var existingTypes = new HashSet<Type>(services.Select(descriptor => descriptor.ServiceType));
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
                        Error = error,
                        Module = null,
                        EntryAssemblyPath = null,
                    };
                }

                continue;
            }

            foreach (IGrouping<Type, ServiceDescriptor> group in staging.GroupBy(d => d.ServiceType))
            {
                if (!existingTypes.Add(group.Key))
                {
                    continue;
                }

                foreach (ServiceDescriptor descriptor in group)
                {
                    services.Add(descriptor);
                }
            }
        }

        _modules.Clear();
        _modules.AddRange(modules);
        _report.Update(modules);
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

        CommandSurfaces? manifestSurfaces = manifest.Surfaces is null ? null : surfaces;
        return new ModuleCandidate(id, version, moduleDirectory, manifest, manifestSurfaces);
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

    private ModuleInfo Failed(ModuleCandidate candidate, string error)
        => Failed(candidate.Id, candidate.Version, error);

    private ModuleInfo Failed(string id, Version? version, string error)
    {
        _logger?.LogWarning("Модуль {Id} не загружен: {Error}", id, error);
        return new ModuleInfo(id, version, ModuleLoadStatus.Failed, error, null, null, null);
    }

    private ModuleInfo Skipped(ModuleCandidate candidate, string reason)
        => new(candidate.Id, candidate.Version, ModuleLoadStatus.Skipped, reason, null, null,
            candidate.ManifestSurfaces);

    /// <summary>Разобранный кандидат на загрузку (ещё до выбора версии).</summary>
    private sealed record ModuleCandidate(
        string Id,
        Version Version,
        string ModuleDirectory,
        ModuleManifest Manifest,
        CommandSurfaces? ManifestSurfaces);

    /// <summary>Загруженный модуль, чьи сервисы ещё нужно применить.</summary>
    private sealed record LoadedModule(ModuleInfo Info, IKoukiModule Module);
}
