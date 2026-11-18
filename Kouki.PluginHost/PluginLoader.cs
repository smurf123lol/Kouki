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
/// Загрузчик fail-closed на уровне модуля: сломанный модуль помечается
/// <see cref="ModuleLoadStatus.Failed"/> и не роняет хост; остальные модули
/// загружаются. Причина всегда попадает в <see cref="ModuleInfo.Error"/>,
/// чтобы health-эндпоинт хоста показал её человеку.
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
    /// Загружает все модули каталога и регистрирует их сервисы в <paramref name="services"/>.
    /// </summary>
    /// <param name="services">Коллекция сервисов хоста.</param>
    /// <returns>Отчёт: что загружено, что пропущено и что сломалось.</returns>
    public ModulesReport Load(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        string modulesPath = _options.ModulesPath;
        List<ModuleInfo> modules = new();
        if (!Directory.Exists(modulesPath))
        {
            _logger?.LogWarning("Каталог модулей {ModulesPath} не найден: загружать нечего.", modulesPath);
            return new ModulesReport(modules);
        }

        string[] manifests = Directory.EnumerateFiles(modulesPath, ManifestFileName, SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        HashSet<string> seenIds = new(StringComparer.Ordinal);
        foreach (string manifestPath in manifests)
        {
            string fallbackId = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(manifestPath)) ?? string.Empty);
            ModuleInfo info = LoadSingle(services, manifestPath, fallbackId, seenIds);
            modules.Add(info);
        }

        return new ModulesReport(modules);
    }

    private ModuleInfo LoadSingle(
        IServiceCollection services,
        string manifestPath,
        string fallbackId,
        HashSet<string> seenIds)
    {
        string moduleDirectory = Path.GetDirectoryName(manifestPath) ?? string.Empty;

        ModuleManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ModuleManifest>(File.ReadAllText(manifestPath), ManifestJsonOptions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return Failed(fallbackId, null, $"module.json не читается как JSON: {exception.Message}");
        }

        if (manifest is null)
        {
            return Failed(fallbackId, null, "module.json пуст: ожидался объект манифеста.");
        }

        string id = manifest.Id?.Trim() ?? string.Empty;
        if (id.Length == 0)
        {
            return Failed(fallbackId, null, "module.json: не задан id.");
        }

        if (!Regex.IsMatch(id, KoukiModuleContract.IdPattern, RegexOptions.CultureInvariant))
        {
            return Failed(id, null, $"Недопустимый id модуля '{id}': ожидается шаблон {KoukiModuleContract.IdPattern}.");
        }

        if (!seenIds.Add(id))
        {
            return Failed(id, null, $"Дубликат id модуля '{id}': такой модуль уже встретился в каталоге.");
        }

        if (!Version.TryParse(manifest.Version, out Version? version))
        {
            return Failed(id, null, $"module.json: version '{manifest.Version}' не разбирается как System.Version.");
        }

        if (manifest.ApiVersion != KoukiModuleContract.Version)
        {
            return Failed(
                id,
                version,
                $"Несовместимая версия контракта модуля: apiVersion {manifest.ApiVersion}, хост поддерживает {KoukiModuleContract.Version}.");
        }

        if (!ModuleSurfacePolicy.TryParse(manifest.Surfaces, out CommandSurfaces surfaces, out string? surfacesError))
        {
            return Failed(id, version, surfacesError!);
        }

        CommandSurfaces? manifestSurfaces = manifest.Surfaces is null ? null : surfaces;

        if (!manifest.Enabled)
        {
            _logger?.LogInformation("Модуль {Id} {Version} пропущен: enabled: false.", id, version);
            return Skipped(id, version, surfaces, "Модуль отключён в module.json (enabled: false).");
        }

        if (_options.EnabledModules.Count > 0 && !_options.EnabledModules.Contains(id, StringComparer.Ordinal))
        {
            _logger?.LogInformation("Модуль {Id} {Version} пропущен: не входит в EnabledModules.", id, version);
            return Skipped(id, version, surfaces, "Модуль не входит в EnabledModules хоста.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
        {
            return Failed(id, version, "module.json: не задан entryAssembly.");
        }

        if (manifest.EntryAssembly != Path.GetFileName(manifest.EntryAssembly))
        {
            return Failed(id, version, $"module.json: entryAssembly '{manifest.EntryAssembly}' должен быть именем файла без каталогов.");
        }

        string entryAssemblyPath = Path.GetFullPath(Path.Combine(moduleDirectory, manifest.EntryAssembly));
        if (!File.Exists(entryAssemblyPath))
        {
            return Failed(id, version, $"Входная сборка модуля не найдена: {entryAssemblyPath}.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            return Failed(id, version, "module.json: не задан entryType.");
        }

        try
        {
            ModuleLoadContext context = new(id, entryAssemblyPath);
            Assembly assembly = context.LoadFromAssemblyPath(entryAssemblyPath);
            Type? entryType = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (entryType is null)
            {
                return Failed(id, version, $"Тип входа не найден в сборке модуля: {manifest.EntryType}.");
            }

            if (!typeof(IKoukiModule).IsAssignableFrom(entryType))
            {
                return Failed(id, version, $"Тип входа не реализует IKoukiModule: {manifest.EntryType}.");
            }

            IKoukiModule module;
            try
            {
                module = (IKoukiModule)Activator.CreateInstance(entryType)!;
            }
            catch (Exception exception)
            {
                return Failed(
                    id,
                    version,
                    $"Не удалось создать экземпляр модуля: {exception.GetType().Name}: {exception.Message}");
            }

            if (module.ApiVersion != KoukiModuleContract.Version)
            {
                return Failed(
                    id,
                    version,
                    $"Модуль объявляет ApiVersion {module.ApiVersion}, хост поддерживает {KoukiModuleContract.Version}.");
            }

            if (!string.Equals(module.Id, id, StringComparison.Ordinal))
            {
                return Failed(id, version, $"Модуль объявляет id '{module.Id}', а module.json — '{id}'.");
            }

            if (module.CommandAssemblies is null)
            {
                return Failed(id, version, "Модуль вернул null вместо CommandAssemblies.");
            }

            try
            {
                module.ConfigureServices(services);
            }
            catch (Exception exception)
            {
                return Failed(
                    id,
                    version,
                    $"ConfigureServices модуля упал: {exception.GetType().Name}: {exception.Message}");
            }

            _logger?.LogInformation("Модуль {Id} {Version} загружен из {Path}.", id, version, entryAssemblyPath);
            return new ModuleInfo(id, version, ModuleLoadStatus.Loaded, null, module, entryAssemblyPath, manifestSurfaces);
        }
        catch (Exception exception)
        {
            return Failed(
                id,
                version,
                $"Не удалось загрузить входную сборку модуля: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private ModuleInfo Failed(string id, Version? version, string error)
    {
        _logger?.LogWarning("Модуль {Id} не загружен: {Error}", id, error);
        return new ModuleInfo(id, version, ModuleLoadStatus.Failed, error, null, null, null);
    }

    private ModuleInfo Skipped(string id, Version? version, CommandSurfaces surfaces, string reason)
        => new(id, version, ModuleLoadStatus.Skipped, reason, null, null, surfaces);
}
