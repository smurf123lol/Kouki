using Kouki.Kagedama.Api;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kouki.Tests.PluginHost;

/// <summary>
/// Жизненный цикл модулей (T146): порядок старта/остановки, таймаут, запрет
/// <see cref="IHostedService"/> и изоляция сбоя одного модуля.
/// </summary>
public sealed class ModuleLifecycleTests : PluginHostTestBase
{
    private const string LifecyclePairAssembly = "Kouki.Tests.PluginHost.Fixtures.LifecyclePair.dll";
    private const string LifecyclePairNamespace = "Kouki.Tests.PluginHost.Fixtures.LifecyclePair";
    private const string LifecycleThrowingAssembly = "Kouki.Tests.PluginHost.Fixtures.LifecycleThrowing.dll";
    private const string LifecycleThrowingNamespace = "Kouki.Tests.PluginHost.Fixtures.LifecycleThrowing";
    private const string LifecycleTimeoutAssembly = "Kouki.Tests.PluginHost.Fixtures.LifecycleTimeout.dll";
    private const string LifecycleTimeoutNamespace = "Kouki.Tests.PluginHost.Fixtures.LifecycleTimeout";
    private const string HostedServiceAssembly = "Kouki.Tests.PluginHost.Fixtures.HostedServiceModule.dll";
    private const string HostedServiceNamespace = "Kouki.Tests.PluginHost.Fixtures.HostedServiceModule";

    [Fact]
    public async Task Start_and_stop_run_in_load_order_and_reverse()
    {
        string root = StageLifecyclePair(out string logPath);

        using ServiceProvider provider = BuildLifecycleProvider(root, out ModulesReport report);
        ModuleLifecycleHost host = new(report, provider, TimeSpan.FromSeconds(2));

        await host.StartAllAsync();

        Assert.Equal(["lifecycle-a", "lifecycle-b"], host.StartedModuleIds);
        Assert.Equal(["A.start", "B.start"], ReadLifecycleLog(logPath));
        Assert.DoesNotContain(report.Modules, module => module.Status == ModuleLoadStatus.Failed);
        Assert.Equal(ModuleLifecycleState.Running, report.LifecycleOf("lifecycle-a"));
        Assert.Equal(ModuleLifecycleState.Running, report.LifecycleOf("lifecycle-b"));

        await host.StopAllAsync();

        Assert.Equal(["A.start", "B.start", "B.stop", "A.stop"], ReadLifecycleLog(logPath));
        Assert.Empty(host.StartedModuleIds);
        Environment.SetEnvironmentVariable("KOUKI_TEST_LIFECYCLE_LOG", null);
        Assert.Equal(ModuleLifecycleState.Stopped, report.LifecycleOf("lifecycle-a"));
        Assert.Equal(ModuleLifecycleState.Stopped, report.LifecycleOf("lifecycle-b"));
    }

    [Fact]
    public async Task Throwing_lifecycle_fails_only_its_module()
    {
        string root = CreateModulesRoot();
        StageModule(
            root,
            "lifecycle-throw",
            "1.0.0",
            "LifecycleThrowing",
            LifecycleThrowingAssembly,
            LifecycleThrowingNamespace + ".ThrowingLifecycleModule");
        StageModule(
            root,
            "lifecycle-neighbor",
            "1.0.0",
            "LifecycleThrowing",
            LifecycleThrowingAssembly,
            LifecycleThrowingNamespace + ".NeighborLifecycleModule");

        using ServiceProvider provider = BuildLifecycleProvider(root, out ModulesReport report);
        ModuleLifecycleHost host = new(report, provider, TimeSpan.FromSeconds(2));

        await host.StartAllAsync();

        ModuleInfo? failed = report.Find("lifecycle-throw");
        Assert.NotNull(failed);
        Assert.Equal(ModuleLoadStatus.Failed, failed.Status);
        Assert.NotNull(failed.Error);
        Assert.StartsWith("lifecycle_start:", failed.Error, StringComparison.Ordinal);
        Assert.Contains("ThrowingLifecycle", failed.Error, StringComparison.Ordinal);
        Assert.Contains("жизненный цикл сломан", failed.Error, StringComparison.Ordinal);

        ModuleInfo? neighbor = report.Find("lifecycle-neighbor");
        Assert.NotNull(neighbor);
        Assert.Equal(ModuleLoadStatus.Loaded, neighbor.Status);
        Assert.NotNull(neighbor.Module);
        Assert.Equal(ModuleLifecycleState.Failed, failed.Lifecycle);
        Assert.Equal(ModuleLifecycleState.Running, neighbor.Lifecycle);

        Assert.Equal(["lifecycle-neighbor"], host.StartedModuleIds);
        Assert.True(report.HasFailures);
        Assert.DoesNotContain(report.LoadedModules, module => module.Id == "lifecycle-throw");
    }

    [Fact]
    public async Task Hanging_lifecycle_fails_module_by_timeout()
    {
        string root = CreateModulesRoot();
        StageModule(
            root,
            "lifecycle-timeout",
            "1.0.0",
            "LifecycleTimeout",
            LifecycleTimeoutAssembly,
            LifecycleTimeoutNamespace + ".TimeoutLifecycleModule");

        using ServiceProvider provider = BuildLifecycleProvider(root, out ModulesReport report);
        ModuleLifecycleHost host = new(report, provider, TimeSpan.FromMilliseconds(300));

        await host.StartAllAsync();

        ModuleInfo? failed = report.Find("lifecycle-timeout");
        Assert.NotNull(failed);
        Assert.Equal(ModuleLoadStatus.Failed, failed.Status);
        Assert.NotNull(failed.Error);
        Assert.StartsWith("lifecycle_start:", failed.Error, StringComparison.Ordinal);
        Assert.Contains("таймаут", failed.Error, StringComparison.Ordinal);
        Assert.Equal(ModuleLifecycleState.Failed, failed.Lifecycle);
        Assert.Empty(host.StartedModuleIds);
    }

    [Fact]
    public void Hosted_service_in_module_marks_it_failed()
    {
        string root = CreateModulesRoot();
        StageModule(
            root,
            "hosted-forbidden",
            "1.0.0",
            "HostedServiceModule",
            HostedServiceAssembly,
            HostedServiceNamespace + ".HostedServiceModuleFixture");

        ServiceCollection services = new();
        ModulesReport report = LoadModules(services, root);
        using ServiceProvider provider = services.BuildServiceProvider();

        ModuleInfo? failed = report.Find("hosted-forbidden");
        Assert.NotNull(failed);
        Assert.Equal(ModuleLoadStatus.Failed, failed.Status);
        Assert.Equal(ModuleLifecycleState.Failed, failed.Lifecycle);
        Assert.Equal("hosted_service_forbidden: используйте IModuleLifecycle", failed.Error);
        Assert.Empty(provider.GetServices<IHostedService>());
    }

    [Fact]
    public async Task Module_without_lifecycle_starts_silently()
    {
        string root = CreateModulesRoot();
        StageModule(
            root,
            "lifecycle-neighbor",
            "1.0.0",
            "LifecycleThrowing",
            LifecycleThrowingAssembly,
            LifecycleThrowingNamespace + ".NeighborLifecycleModule");

        using ServiceProvider provider = BuildLifecycleProvider(root, out ModulesReport report);
        ModuleLifecycleHost host = new(report, provider, TimeSpan.FromSeconds(2));

        await host.StartAllAsync();

        // Модуль без IModuleLifecycle по контракту сразу считается работающим:
        // он попадает в StartedModuleIds и получает состояние Running.
        Assert.Equal(["lifecycle-neighbor"], host.StartedModuleIds);
        ModuleInfo neighbor = report.Find("lifecycle-neighbor")!;
        Assert.Equal(ModuleLoadStatus.Loaded, neighbor.Status);
        Assert.Equal(ModuleLifecycleState.Running, neighbor.Lifecycle);
        Assert.False(report.HasFailures);
    }

    [Fact]
    public async Task Empty_report_starts_and_stops_without_actions()
    {
        ServiceCollection services = new();
        using ServiceProvider provider = services.BuildServiceProvider();
        ModulesReport report = new(Array.Empty<ModuleInfo>());
        ModuleLifecycleHost host = new(report, provider);

        await host.StartAllAsync();
        await host.StopAllAsync();

        Assert.Empty(host.StartedModuleIds);
        Assert.Equal(ModuleLifecycleHost.DefaultTimeout, host.Timeout);
    }

    [Fact]
    public void Lifecycle_timeout_comes_from_configuration()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{KoukiServerOptions.SectionName}:ModulesLifecycleTimeoutSeconds"] = "7",
            })
            .Build();

        KoukiServerOptions options =
            configuration.GetSection(KoukiServerOptions.SectionName).Get<KoukiServerOptions>()!;

        Assert.Equal(7, options.ModulesLifecycleTimeoutSeconds);
        Assert.Equal(30, new PluginLoaderOptions().LifecycleTimeoutSeconds);
    }

    private string StageLifecyclePair(out string logPath)
    {
        logPath = Path.Combine(Path.GetTempPath(), $"kouki-lifecycle-{Guid.NewGuid():N}.log");
        File.WriteAllText(logPath, string.Empty);
        Environment.SetEnvironmentVariable("KOUKI_TEST_LIFECYCLE_LOG", logPath);

        string root = CreateModulesRoot();
        StageModule(
            root,
            "lifecycle-a",
            "1.0.0",
            "LifecyclePair",
            LifecyclePairAssembly,
            LifecyclePairNamespace + ".LifecycleAModule");
        StageModule(
            root,
            "lifecycle-b",
            "1.0.0",
            "LifecyclePair",
            LifecyclePairAssembly,
            LifecyclePairNamespace + ".LifecycleBModule");
        return root;
    }

    private static ServiceProvider BuildLifecycleProvider(string root, out ModulesReport report)
    {
        ServiceCollection services = new();
        ModulesReport loaded = LoadModules(services, root);
        report = loaded;
        return services.BuildServiceProvider();
    }

    private static string[] ReadLifecycleLog(string path)
        => File.ReadAllLines(path)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
}
