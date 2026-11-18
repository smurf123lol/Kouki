using System.Text.Json;
using Kouki.Mugura.DependencyInjection;
using Kouki.PluginHost;
using Kouki.Tests.PluginHost.Fixtures.Dep;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost;

/// <summary>
/// Общая обвязка тестов плагин-хоста: временный каталог модулей, копирование фикстур
/// и подготовка <c>module.json</c>.
/// </summary>
public abstract class PluginHostTestBase : IDisposable
{
    private readonly List<string> _roots = new();

    /// <summary>Строка точки входа модуля A.</summary>
    protected const string ModuleAEntryType = "Kouki.Tests.PluginHost.Fixtures.ModuleA.FakeModule";

    /// <summary>Строка точки входа модуля B.</summary>
    protected const string ModuleBEntryType = "Kouki.Tests.PluginHost.Fixtures.ModuleB.FakeModuleB";

    /// <summary>Имя сборки модуля A.</summary>
    protected const string ModuleAFileName = "Kouki.Tests.PluginHost.Fixtures.ModuleA.dll";

    /// <summary>Строка точки входа веб-модуля.</summary>
    protected const string WebModuleEntryType = "Kouki.Tests.PluginHost.Fixtures.WebModule.FakeWebModule";

    /// <summary>Строка точки входа сломанного веб-модуля (бросает из MapEndpoints).</summary>
    protected const string ThrowingWebModuleEntryType =
        "Kouki.Tests.PluginHost.Fixtures.ThrowingWebModule.ThrowingWebModule";

    /// <summary>Строка точки входа модуля с падающим ConfigureServices.</summary>
    protected const string ThrowingModuleEntryType = "Kouki.Tests.PluginHost.Fixtures.ModuleB.ThrowingModule";

    /// <summary>Имя сборки модуля B.</summary>
    protected const string ModuleBFileName = "Kouki.Tests.PluginHost.Fixtures.ModuleB.dll";

    /// <summary>Имя сборки веб-модуля.</summary>
    protected const string WebModuleFileName = "Kouki.Tests.PluginHost.Fixtures.WebModule.dll";

    /// <summary>Имя сборки сломанного веб-модуля.</summary>
    protected const string ThrowingWebModuleFileName =
        "Kouki.Tests.PluginHost.Fixtures.ThrowingWebModule.dll";

    /// <summary>Хостовая версия зависимости (её же видит основной AssemblyLoadContext).</summary>
    protected static string HostDependencyVersion => DepMarker.Version;

    /// <summary>Создаёт пустой временный каталог модулей.</summary>
    protected string CreateModulesRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "kouki-pluginhost-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    /// <summary>Копирует фикстуру в каталог модуля и пишет манифест.</summary>
    protected string StageModule(
        string modulesRoot,
        string id,
        string version,
        string fixtureFolder,
        string entryAssemblyFileName,
        string entryType,
        Action<Dictionary<string, object?>>? configureManifest = null,
        bool corruptEntryAssembly = false)
    {
        string moduleDirectory = Path.Combine(modulesRoot, id, version);
        Directory.CreateDirectory(moduleDirectory);

        string source = FixtureOutputDirectory(fixtureFolder, entryAssemblyFileName);
        CopyDirectory(source, moduleDirectory);

        Dictionary<string, object?> manifest = new()
        {
            ["id"] = id,
            ["version"] = version,
            ["apiVersion"] = 1,
            ["entryAssembly"] = entryAssemblyFileName,
            ["entryType"] = entryType,
            ["enabled"] = true,
        };
        configureManifest?.Invoke(manifest);

        File.WriteAllText(
            Path.Combine(moduleDirectory, "module.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));

        if (corruptEntryAssembly)
        {
            File.WriteAllText(Path.Combine(moduleDirectory, entryAssemblyFileName), "это не dll");
        }

        return moduleDirectory;
    }

    /// <summary>Первая фаза загрузки: манифесты, ALC и экземпляры модулей, без сервисов.</summary>
    protected static (PluginLoader Loader, ModulesReport Report) LoadOnly(string modulesPath, string[]? enabledModules = null)
    {
        PluginLoader loader = new(new PluginLoaderOptions
        {
            ModulesPath = modulesPath,
            EnabledModules = enabledModules ?? Array.Empty<string>(),
        });
        ModulesReport report = loader.Load();
        return (loader, report);
    }

    /// <summary>Загружает каталог модулей без белого списка.</summary>
    protected static ModulesReport LoadModules(IServiceCollection services, string modulesPath)
        => LoadModules(services, modulesPath, Array.Empty<string>());

    /// <summary>Обе фазы загрузки: Load, затем ApplyServices.</summary>
    protected static ModulesReport LoadModules(IServiceCollection services, string modulesPath, string[]? enabledModules)
    {
        (PluginLoader loader, ModulesReport report) = LoadOnly(modulesPath, enabledModules);
        loader.ApplyServices(services);
        return report;
    }

    /// <summary>Строит провайдер: команды модулей регистрируются в Mugura поверх отчёта.</summary>
    protected static ServiceProvider BuildProvider(IServiceCollection services, ModulesReport report)
    {
        services.AddMugura(report.CommandAssemblies.ToArray());
        return services.BuildServiceProvider();
    }

    /// <summary>Ищет каталог вывода фикстуры (артефакты или обычный bin).</summary>
    private static string FixtureOutputDirectory(string fixtureFolder, string entryAssemblyFileName)
    {
        // С --artifacts-path тесты лежат в <artifacts>/bin/Kouki.Tests/<config>/,
        // фикстура — в <artifacts>/bin/<ProjectName>/<config>/.
        string configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Name;
        string artifactsCandidate = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", fixtureFolder, configuration));
        if (File.Exists(Path.Combine(artifactsCandidate, entryAssemblyFileName)))
        {
            return artifactsCandidate;
        }

        // Обычный bin: Kouki.Tests/PluginHost/Fixtures/<Folder>/bin/<Config>/<tfm>/.
        string fixtureRoot = TestPaths.Path("Kouki.Tests", "PluginHost", "Fixtures", fixtureFolder);
        string binRoot = Path.Combine(fixtureRoot, "bin");
        if (Directory.Exists(binRoot))
        {
            foreach (string configurationDirectory in Directory.EnumerateDirectories(binRoot))
            {
                foreach (string targetFrameworkDirectory in Directory.EnumerateDirectories(configurationDirectory))
                {
                    if (File.Exists(Path.Combine(targetFrameworkDirectory, entryAssemblyFileName)))
                    {
                        return targetFrameworkDirectory;
                    }
                }
            }
        }

        throw new InvalidOperationException(
            $"Не найден вывод фикстуры '{fixtureFolder}' ({entryAssemblyFileName}): проверьте, что проекты фикстур собираются вместе с тестами.");
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)), overwrite: true);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (string root in _roots)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
                // Не чистим любой ценой: временный каталог не влияет на результат теста.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        _roots.Clear();
    }
}
