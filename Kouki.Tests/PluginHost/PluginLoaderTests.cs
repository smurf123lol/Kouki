using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.DependencyInjection;
using Kouki.PluginHost;
using Kouki.Shimi.Context;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost;

/// <summary>Загрузка модулей, отчёт и команды модуля в общем реестре Mugura.</summary>
public class PluginLoaderTests : PluginHostTestBase
{
    [Fact]
    public void Missing_modules_directory_gives_empty_report()
    {
        ServiceCollection services = new();
        string missing = Path.Combine(Path.GetTempPath(), "kouki-pluginhost-tests", "nope-" + Guid.NewGuid().ToString("N"));

        ModulesReport report = LoadModules(services, missing);

        Assert.Empty(report.Modules);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public void Empty_modules_directory_gives_empty_report()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();

        ModulesReport report = LoadModules(services, root);

        Assert.Empty(report.Modules);
        Assert.Empty(report.CommandAssemblies);
        Assert.Empty(report.McpTools);
    }

    [Fact]
    public void Valid_module_loads_and_registers_services()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);

        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Loaded, module.Status);
        Assert.Equal("fake-a", module.Id);
        Assert.Equal(new Version(1, 0, 0), module.Version);
        Assert.Null(module.Error);
        Assert.False(report.HasFailures);

        // ConfigureServices модуля реально вызван: его сервис лежит в коллекции хоста.
        Assert.Contains(services, descriptor => descriptor.ServiceType.Name == "ConfiguredService");
    }

    [Fact]
    public async Task Command_from_module_is_routed_through_IRouter()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        ModulesReport report = LoadModules(services, root);

        using ServiceProvider provider = BuildProvider(services, report);
        JsonNode result = await RouteAsync(provider, "fixture_public");

        Assert.Equal("fixture_public", result!["command"]!.GetValue<string>());
        Assert.Equal("fake-a", result["module"]!.GetValue<string>());
    }

    [Fact]
    public async Task Module_private_dependency_version_wins_over_host_version()
    {
        // Хост до этого уже загрузил зависимость версии 1.0.0 (тестовая сборка на неё ссылается).
        Assert.Equal("1.0.0", HostDependencyVersion);

        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        ModulesReport report = LoadModules(services, root);

        using ServiceProvider provider = BuildProvider(services, report);
        JsonNode result = await RouteAsync(provider, "fixture_dep_version");

        // Модуль видит свою версию из своего AssemblyLoadContext, а не хостовую.
        Assert.Equal("2.0.0", result!.GetValue<string>());
    }

    [Fact]
    public async Task Core_context_type_is_shared_between_host_and_module()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        ModulesReport report = LoadModules(services, root);

        using ServiceProvider provider = BuildProvider(services, report);
        IExecutionContext context = TestHost.Context("module-test");
        JsonNode result = await RouteAsync(provider, "fixture_context_name", context);

        // Если бы Shimi загрузилась в контекст модуля, здесь было бы "no-context" или исключение приведения.
        Assert.Equal("module-test", result!.GetValue<string>());
    }

    [Fact]
    public void Incompatible_api_version_fails_module()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType,
            manifest => manifest["apiVersion"] = 2);

        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("apiVersion 2", module.Error, StringComparison.OrdinalIgnoreCase);
        Assert.True(report.HasFailures);
    }

    [Fact]
    public void Broken_entry_assembly_fails_only_that_module()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType, corruptEntryAssembly: true);
        StageModule(root, "fake-b", "1.0.0", "ModuleB", ModuleBFileName, ModuleBEntryType);

        ModulesReport report = LoadModules(services, root);

        Assert.Equal(ModuleLoadStatus.Failed, report.Find("fake-a")!.Status);
        Assert.Equal(ModuleLoadStatus.Loaded, report.Find("fake-b")!.Status);
        Assert.True(report.HasFailures);
        Assert.Equal(2, report.Modules.Count);
    }

    [Fact]
    public void Missing_entry_type_fails_module()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName,
            "Kouki.Tests.PluginHost.Fixtures.ModuleA.NoSuchModule");

        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("Тип входа не найден", module.Error);
    }

    [Fact]
    public void Disabled_module_is_skipped()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType,
            manifest => manifest["enabled"] = false);

        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Skipped, module.Status);
        Assert.Empty(report.CommandAssemblies);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public void Enabled_modules_filter_skips_other_modules()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        StageModule(root, "fake-b", "1.0.0", "ModuleB", ModuleBFileName, ModuleBEntryType);

        ModulesReport report = LoadModules(services, root, new[] { "fake-b" });

        Assert.Equal(ModuleLoadStatus.Skipped, report.Find("fake-a")!.Status);
        Assert.Equal(ModuleLoadStatus.Loaded, report.Find("fake-b")!.Status);
        Assert.Single(report.CommandAssemblies);
    }

    [Fact]
    public void Unknown_surface_name_fails_module()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType,
            manifest => manifest["surfaces"] = new[] { "api", "telepathy" });

        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("Неизвестная поверхность", module.Error);
    }

    [Fact]
    public void Duplicate_module_id_fails_second_module()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        StageModule(root, "fake-a", "2.0.0", "ModuleB", ModuleBFileName, ModuleBEntryType);

        ModulesReport report = LoadModules(services, root);

        Assert.Equal(2, report.Modules.Count);
        Assert.Equal(ModuleLoadStatus.Loaded, report.Modules[0].Status);
        Assert.Equal(ModuleLoadStatus.Failed, report.Modules[1].Status);
        Assert.Contains("Дубликат id", report.Modules[1].Error);
    }

    [Fact]
    public void Two_modules_load_and_commands_do_not_collide()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        StageModule(root, "fake-b", "1.0.0", "ModuleB", ModuleBFileName, ModuleBEntryType);

        ModulesReport report = LoadModules(services, root);

        Assert.Equal(2, report.Modules.Count);
        Assert.All(report.Modules, module => Assert.Equal(ModuleLoadStatus.Loaded, module.Status));
        Assert.Equal(2, report.CommandAssemblies.Count);

        using ServiceProvider provider = BuildProvider(services, report);
        Assert.Equal("fixture_b", RouteAsync(provider, "fixture_b").GetAwaiter().GetResult()!.GetValue<string>());
        Assert.NotNull(RouteAsync(provider, "fixture_public").GetAwaiter().GetResult());
    }

    [Fact]
    public void Assembly_owners_map_commands_to_module_ids()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        ModulesReport report = LoadModules(services, root);

        ModuleInfo module = report.Find("fake-a")!;
        var moduleAssembly = Assert.Single(module.Module!.CommandAssemblies);

        Assert.True(report.AssemblyOwners.TryGetValue(moduleAssembly, out string? owner));
        Assert.Equal("fake-a", owner);
    }

    [Fact]
    public void Mcp_tools_come_only_from_declared_descriptors()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        ModulesReport report = LoadModules(services, root);

        ModuleToolDescriptor tool = Assert.Single(report.McpTools);
        Assert.Equal("fixture_mcp", tool.Name);
        Assert.Equal("fixture_mcp", tool.Command);
        Assert.Equal("object", tool.InputSchema["type"]!.GetValue<string>());
        Assert.False(tool.RequiresConfirmation);

        // Поверхность Mcp без дескриптора ничего не публикует: инструментов ровно один — объявленный.
        Assert.DoesNotContain(report.McpTools, descriptor => descriptor.Name == "fixture_internal");
    }

    private static async Task<JsonNode> RouteAsync(IServiceProvider provider, string command, IExecutionContext? context = null)
    {
        IRouter router = provider.GetRequiredService<IRouter>();
        // Контекст передаём явно: без IContextRegistry роутер не может взять контекст по умолчанию.
        return await router.RouteAsync(command, new JsonObject(), context ?? TestHost.Context("plugin-host-test"));
    }
}
