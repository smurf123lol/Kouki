using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.Registry;
using Kouki.PluginHost;
using Kouki.Shimi.Context;
using Kouki.Shimi.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Tests.PluginHost;

/// <summary>
/// Гейт межмодульных вызовов (T144 П2, §4.2): хост вызывает всё, модуль — свои команды
/// и чужие с <c>Public</c>; чужое <c>Internal</c> отдаёт <c>command_forbidden</c>.
/// </summary>
public sealed class CommandGuardTests : PluginHostTestBase
{
    private const string DuplicateEntryType =
        "Kouki.Tests.PluginHost.Fixtures.DuplicateCommandModule.DuplicateCommandModule";

    private const string DuplicateFileName =
        "Kouki.Tests.PluginHost.Fixtures.DuplicateCommandModule.dll";

    private const string DuplicateInModuleEntryType =
        "Kouki.Tests.PluginHost.Fixtures.DuplicateCommandInModule.DuplicateInModuleModule";

    private const string DuplicateInModuleFileName =
        "Kouki.Tests.PluginHost.Fixtures.DuplicateCommandInModule.dll";

    [Fact]
    public async Task Host_calls_internal_command_of_module()
    {
        using ServiceProvider provider = BuildGuardedHost(out _);

        JsonNode result = await Router(provider).RouteAsync("fixture_internal", null);

        Assert.Null(Error(result));
    }

    [Fact]
    public async Task Module_calls_its_own_internal_command()
    {
        using ServiceProvider provider = BuildGuardedHost(out _);
        IRouter router = Router(provider);
        JsonNode result;

        // Вызов от имени модуля fake-a: его же Internal-команда разрешена.
        using (CommandCallScope.Push("fake-a"))
        {
            result = await router.RouteAsync("fixture_internal", null);
        }

        Assert.Null(Error(result));
    }

    [Fact]
    public async Task Foreign_module_internal_command_is_forbidden()
    {
        using ServiceProvider provider = BuildGuardedHost(out _);
        IRouter router = Router(provider);
        JsonNode result;

        using (CommandCallScope.Push("fake-b"))
        {
            result = await router.RouteAsync("fixture_internal", null);
        }

        JsonObject payload = Assert.IsType<JsonObject>(result);
        Assert.Equal("command_forbidden", payload["code"]!.GetValue<string>());
        Assert.Equal("fixture_internal", payload["command"]!.GetValue<string>());
    }

    [Fact]
    public async Task Foreign_module_public_command_is_allowed()
    {
        using ServiceProvider provider = BuildGuardedHost(out _);
        IRouter router = Router(provider);
        JsonNode result;

        using (CommandCallScope.Push("fake-b"))
        {
            result = await router.RouteAsync("fixture_public", null);
        }

        Assert.Null(Error(result));
    }

    [Fact]
    public void Duplicate_command_fails_one_module_but_host_survives()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-b", "1.0.0", "ModuleB", ModuleBFileName, ModuleBEntryType);
        StageModule(root, "duplicate-cmd", "1.0.0", "DuplicateCommandModule", DuplicateFileName, DuplicateEntryType);

        (PluginLoader loader, ModulesReport report) = LoadOnly(root);

        Assert.True(report.HasFailures);

        // Порядок детерминирован: модули грузятся по id, поэтому занятое имя достаётся
        // duplicate-cmd, а fake-b с тем же именем уходит в failed.
        ModuleInfo failed = Assert.Single(report.Modules.Where(module =>
            module.Status == ModuleLoadStatus.Failed));
        Assert.Equal("duplicate_command:fixture_b", failed.Error);

        ModuleInfo survived = Assert.Single(report.Modules.Where(module =>
            module.Status == ModuleLoadStatus.Loaded));
        Assert.Equal("duplicate-cmd", survived.Id);

        // Реестр строится без исключения: дубль отсечён до AddMugura.
        ServiceCollection services = new();
        services.AddShimiContext();
        services.AddCommandGuards(report);
        using ServiceProvider provider = BuildProvider(services, report);
        Assert.Contains("fixture_b", provider.GetRequiredService<CommandRegistry>().Names);

        // Отчёт той же загрузки: команда дубля в хост не пришла.
        Assert.DoesNotContain("duplicate", string.Join(",", report.CommandAssemblies.Select(assembly => assembly.GetName().Name)));
        GC.KeepAlive(loader);
    }

    [Fact]
    public void Duplicate_command_inside_one_module_fails_module_but_host_survives()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        StageModule(
            root,
            "duplicate-in-module",
            "1.0.0",
            "DuplicateCommandInModule",
            DuplicateInModuleFileName,
            DuplicateInModuleEntryType);

        (PluginLoader loader, ModulesReport report) = LoadOnly(root);

        Assert.True(report.HasFailures);

        // Дубль внутри одного модуля — ошибка модуля, а не хоста: имя встречается дважды
        // в его собственных сборках, значит модуль уходит в failed целиком.
        ModuleInfo failed = Assert.Single(report.Modules.Where(module =>
            module.Status == ModuleLoadStatus.Failed));
        Assert.Equal("duplicate-in-module", failed.Id);
        Assert.Equal("duplicate_command:dup_in_module", failed.Error);

        // Соседний честный модуль продолжает работать.
        ModuleInfo survived = Assert.Single(report.Modules.Where(module =>
            module.Status == ModuleLoadStatus.Loaded));
        Assert.Equal("fake-a", survived.Id);

        // Реестр строится без InvalidOperationException: дубль отсечён до AddMugura.
        ServiceCollection services = new();
        services.AddShimiContext();
        services.AddCommandGuards(report);
        using ServiceProvider provider = BuildProvider(services, report);
        Assert.DoesNotContain("dup_in_module", provider.GetRequiredService<CommandRegistry>().Names);
        GC.KeepAlive(loader);
    }

    [Fact]
    public async Task Guard_is_fail_closed_for_module_not_in_report()
    {
        using ServiceProvider provider = BuildGuardedHost(out _);
        IRouter router = Router(provider);
        JsonNode result;

        // Модуль, которого нет в отчёте, — не хост: чужие Internal ему закрыты.
        using (CommandCallScope.Push("ghost-module"))
        {
            result = await router.RouteAsync("fixture_internal", null);
        }

        JsonObject payload = Assert.IsType<JsonObject>(result);
        Assert.Equal("command_forbidden", payload["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Commands_of_failed_module_are_forbidden_even_for_host()
    {
        using ServiceProvider provider = BuildGuardedHost(out ModulesReport report);

        // Упавший на старте модуль остаётся владельцем сборок, но его команды не
        // должны исполняться через /api/command и общий реестр (T146 П2).
        report.MarkFailed("fake-a", "lifecycle_start: FixtureLifecycle: модуль не поднялся");

        JsonNode result = await Router(provider).RouteAsync("fixture_internal", null);

        JsonObject payload = Assert.IsType<JsonObject>(result);
        Assert.Equal("command_forbidden", payload["code"]!.GetValue<string>());
        Assert.Equal("fixture_internal", payload["command"]!.GetValue<string>());
        Assert.Contains("failed", payload["error"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private ServiceProvider BuildGuardedHost(out ModulesReport report)
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);
        StageModule(root, "fake-b", "1.0.0", "ModuleB", ModuleBFileName, ModuleBEntryType);

        ServiceCollection services = new();
        services.AddShimiContext();
        report = LoadModules(services, root);
        services.AddCommandGuards(report);

        ServiceProvider provider = BuildProvider(services, report);
        provider.GetRequiredService<IContextRegistry>().SetDefaultContext(TestHost.Context("guard-ctx"));
        return provider;
    }

    private static IRouter Router(ServiceProvider provider)
        => provider.GetRequiredService<IRouter>();

    private static JsonNode? Error(JsonNode result)
        => result is JsonObject payload ? payload["error"] : null;
}
