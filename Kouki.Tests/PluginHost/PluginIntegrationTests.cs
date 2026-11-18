using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

using Kouki.Kagedama.Api;
using Kouki.Kagedama.Api.Api;
using Kouki.Kagedama.Api.Auth;
using Kouki.Adapters.Console.DependencyInjection;
using Kouki.Kagedama.Contracts;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.Kagedama.Hosting;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.Registry;
using Kouki.PluginHost;
using Kouki.Shimi.ServiceAbstractions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kouki.Tests.PluginHost;

/// <summary>
/// Интеграция загрузчика с хостом: две фазы, host wins, веб-модули и фасады API/MCP.
/// </summary>
public sealed class PluginIntegrationTests : PluginHostTestBase
{
    private const string Token = "plugin-integration-token";

    [Fact]
    public void ApplyServices_registers_only_missing_services()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);

        (PluginLoader loader, ModulesReport report) = LoadOnly(root);
        Type configuredServiceType = ConfiguredServiceType(report);

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == configuredServiceType);
        loader.ApplyServices(services);
        Assert.Contains(services, descriptor => descriptor.ServiceType == configuredServiceType);

        // Host wins: провайдер вернёт зарегистрированный хостом экземпляр.
        ServiceCollection hostOnly = new();
        object hostInstance = Activator.CreateInstance(configuredServiceType)!;
        hostOnly.AddSingleton(configuredServiceType, hostInstance);
        (PluginLoader secondLoader, _) = LoadOnly(root);
        secondLoader.ApplyServices(hostOnly);
        using ServiceProvider provider = hostOnly.BuildServiceProvider();
        Assert.Same(hostInstance, provider.GetRequiredService(configuredServiceType));
    }

    [Fact]
    public void Load_does_not_touch_host_services()
    {
        ServiceCollection services = new();
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);

        (_, ModulesReport report) = LoadOnly(root);

        Assert.Single(report.LoadedModules);
        Assert.Empty(services);
    }

    [Fact]
    public void Missing_pinned_version_fails_the_module()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);

        (_, ModulesReport report) = LoadOnly(root, new[] { "fake-a@9.9.9" });

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("Запрошенная версия 9.9.9", module.Error);
        Assert.True(report.HasFailures);
    }

    [Fact]
    public async Task Host_maps_web_module_endpoints()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-web", "1.0.0", "WebModule", WebModuleFileName, WebModuleEntryType);

        (WebApplication app, HttpClient client, _) = await StartHostAsync(root, includeApi: false, withToken: false);
        try
        {
            string body = await client.GetStringAsync(new Uri("/fixture/web", UriKind.Relative));
            Assert.Equal("fake-web", body);
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Throwing_web_module_does_not_crash_host()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-web", "1.0.0", "WebModule", WebModuleFileName, WebModuleEntryType);
        StageModule(
            root,
            "throwing-web",
            "1.0.0",
            "ThrowingWebModule",
            ThrowingWebModuleFileName,
            ThrowingWebModuleEntryType);

        (WebApplication app, HttpClient client, ModulesReport report) =
            await StartHostAsync(root, includeApi: true, withToken: true);
        try
        {
            // Хост поднялся, встроенные эндпоинты и валидный веб-модуль работают.
            string webBody = await client.GetStringAsync(new Uri("/fixture/web", UriKind.Relative));
            Assert.Equal("fake-web", webBody);

            string health = await client.GetStringAsync(new Uri("/api/health", UriKind.Relative));
            Assert.Contains("\"id\":\"throwing-web\"", health);
            Assert.Contains("\"status\":\"failed\"", health);
            Assert.Contains("MapEndpoints модуля упал", health);
            Assert.Contains("\"id\":\"fake-web\"", health);
            Assert.Contains("\"status\":\"loaded\"", health);

            // Состояние жизненного цикла (T146 П2) — в health рядом со статусом:
            // упавший на старте модуль виден как failed. Старта тут не было,
            // поэтому живой модуль остаётся pending до StartAllAsync.
            Assert.Contains("\"lifecycle\":\"failed\"", health);
            Assert.Contains("\"lifecycle\":\"pending\"", health);

            // Fail-closed на модуль: статус в отчёте, остальные модули не задеты.
            Assert.Equal(ModuleLoadStatus.Failed, report.Find("throwing-web")!.Status);
            Assert.Equal(ModuleLoadStatus.Loaded, report.Find("fake-web")!.Status);
            Assert.Equal(
                ModuleLifecycleState.Failed, report.LifecycleOf("throwing-web"));
            Assert.Equal(
                ModuleLifecycleState.Pending, report.LifecycleOf("fake-web"));
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Api_command_enforces_surfaces_health_and_confirmation()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);

        (WebApplication app, HttpClient client, _) = await StartHostAsync(root, includeApi: true, withToken: true);
        try
        {
            using HttpResponseMessage healthResponse = await client.GetAsync(new Uri("/api/health", UriKind.Relative));
            string health = await healthResponse.Content.ReadAsStringAsync();
            Assert.True(healthResponse.IsSuccessStatusCode, $"health {(int)healthResponse.StatusCode}: {health}");
            Assert.Contains("fake-a", health);
            Assert.Contains("\"status\":\"loaded\"", health);

            using HttpResponseMessage publicResponse = await PostCommandAsync(client, "fixture_public");
            Assert.Equal(HttpStatusCode.OK, publicResponse.StatusCode);
            Assert.Contains("fixture_public", await publicResponse.Content.ReadAsStringAsync());

            using HttpResponseMessage internalResponse = await PostCommandAsync(client, "fixture_internal");
            Assert.Equal(HttpStatusCode.NotFound, internalResponse.StatusCode);

            using HttpResponseMessage dangerousResponse = await PostCommandAsync(client, "fixture_dangerous");
            Assert.Equal(HttpStatusCode.OK, dangerousResponse.StatusCode);
            Assert.Contains("requiresConfirmation", await dangerousResponse.Content.ReadAsStringAsync());

            using HttpClient anonymous = new() { BaseAddress = client.BaseAddress };
            using HttpResponseMessage unauthorized = await anonymous.PostAsync(
                new Uri("/api/command", UriKind.Relative),
                new StringContent("{\"command\":\"fixture_public\"}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Mcp_tools_include_only_mcp_surface_module_tools()
    {
        string root = CreateModulesRoot();
        StageModule(root, "fake-a", "1.0.0", "ModuleA", ModuleAFileName, ModuleAEntryType);

        ServiceCollection services = new();
        (PluginLoader loader, ModulesReport report) = LoadOnly(root);
        KoukiServerOptions options = NewServerOptions(Path.Combine(root, "mcp-tools"));
        services.AddSingleton(options);
        services.AddSingleton<IOptions<KoukiServerOptions>>(Options.Create(options));
        loader.ApplyServices(services);
        Assembly[] commandAssemblies = report.CommandAssemblies.Distinct().ToArray();
        KoukiHostSettings settings = new()
        {
            DatabasePath = options.DatabasePath,
            CommandAssemblies = commandAssemblies,
            ModulesPath = root,
        };
        services.AddKoukiCore(settings);
        services.AddConsoleAdapters();
        services.AddSingleton<IModuleHostSettings>(new TestModuleHostSettings(options));


        services.AddSingleton(report);
        services.AddHookRegistry(report);
        using ServiceProvider provider = services.BuildServiceProvider();
        KoukiHosting.InitializeKouki(provider, "mcp-tools-test");

        Kouki.Kagedama.Mcp.KoukiMcpTools tools = new(
            provider.GetRequiredService<IRouter>(),
            provider.GetRequiredService<Kouki.Shimi.Context.IContextRegistry>(),
            provider.GetRequiredService<ModulesReport>(),
            provider.GetRequiredService<CommandRegistry>(),
            provider.GetRequiredKeyedService<IHookRegistry>(HookCallers.Host));

        Assert.Contains(tools.Tools, tool => tool.Name == "fixture_mcp");
        Assert.Contains(tools.Tools, tool => tool.Name == "hooks_list");
        Assert.Contains(tools.Tools, tool => tool.Name == "hook_read");
        Assert.DoesNotContain(tools.Tools, tool => tool.Name == "fixture_internal");
        Assert.Equal(Kouki.Kagedama.Mcp.KoukiMcpTools.BuiltInTools.Count + 1, tools.Tools.Count);

        Kouki.Kagedama.Mcp.McpSession session = new(tools);
        StringBuilder requests = new();
        requests.AppendLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}");
        requests.AppendLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
        StringWriter output = new();
        await session.RunAsync(new StringReader(requests.ToString()), output, CancellationToken.None);
        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string listResponse = lines[^1];
        Assert.Contains("fixture_mcp", listResponse);
        Assert.Contains("kouki_context", listResponse);
    }

    private async Task<(WebApplication App, HttpClient Client, ModulesReport Report)> StartHostAsync(
        string modulesRoot,
        bool includeApi,
        bool withToken)
    {
        string hostDirectory = Path.Combine(modulesRoot, "host");
        Directory.CreateDirectory(hostDirectory);
        KoukiServerOptions options = NewServerOptions(hostDirectory);
        if (!withToken)
        {
            options.Token = string.Empty;
            options.AllowAnonymous = true;
        }

        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Test",
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<IOptions<KoukiServerOptions>>(Options.Create(options));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<ICommandConfirmation, ApiCommandConfirmation>();

        PluginLoader loader = new(new PluginLoaderOptions { ModulesPath = modulesRoot });
        ModulesReport report = loader.Load();
        Assembly[] commandAssemblies = report.CommandAssemblies.Distinct().ToArray();
        KoukiHostSettings settings = new()
        {
            DatabasePath = options.DatabasePath,
            CommandAssemblies = commandAssemblies,
            ModulesPath = modulesRoot,
        };
        builder.Services.AddKoukiCore(settings);
        builder.Services.AddConsoleAdapters();
        builder.Services.AddSingleton<IModuleHostSettings>(new TestModuleHostSettings(options));

        loader.ApplyServices(builder.Services);
        builder.Services.AddSingleton(loader);
        builder.Services.AddSingleton(report);
        builder.Services.AddHookRegistry(report);

        if (includeApi)
        {
            // Метаданные маршрутов резолвятся целиком при первом запросе: все типы
            // параметров /api должны быть в контейнере, даже если тест их не зовёт.
            builder.Services.AddSingleton(
                System.Threading.Channels.Channel.CreateUnbounded<string>(
                    new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true }));
            builder.Services.AddSingleton<ISpeechTranscriber, StubSpeechTranscriber>();
            builder.Services.AddSingleton<ISpeechSynthesizer, StubSpeechSynthesizer>();
        }

        WebApplication app = builder.Build();
        KoukiHosting.InitializeKouki(app.Services, "test");
        app.UseMiddleware<TokenAuthMiddleware>();
        if (includeApi)
        {
            app.MapKoukiApi();
        }

        WebModuleEndpoints.MapAll(app, report, app.Logger);

        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();
        HttpClient client = new() { BaseAddress = new Uri(address) };
        if (withToken)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        }

        return (app, client, report);
    }

    private static KoukiServerOptions NewServerOptions(string directory) => new()
    {
        DatabasePath = Path.Combine(directory, "kouki.sqlite"),
        AudioDirectory = Path.Combine(directory, "audio"),
        TelemetryDirectory = Path.Combine(directory, "telemetry"),
        Token = Token,
        MaxTextLength = 2000,
        TagMode = TagModes.Extract,
    };

    private static async Task<HttpResponseMessage> PostCommandAsync(HttpClient client, string command)
    {
        string payload = new JsonObject { ["command"] = command, ["args"] = new JsonObject() }.ToJsonString();
        return await client.PostAsync(
            new Uri("/api/command", UriKind.Relative),
            new StringContent(payload, Encoding.UTF8, "application/json"));
    }

    private static Type ConfiguredServiceType(ModulesReport report)
    {
        ModuleInfo module = Assert.Single(report.LoadedModules);
        return module.Module!.CommandAssemblies.Single()
            .GetType("Kouki.Tests.PluginHost.Fixtures.ModuleA.ConfiguredService")
            ?? throw new InvalidOperationException("В сборке модуля нет типа ConfiguredService.");
    }

    private sealed class TestModuleHostSettings(KoukiServerOptions options) : IModuleHostSettings
    {
        public string HostKind => "test";

        public string DefaultSource => TaskSources.Station;

        public double ConfidenceThreshold => 0.75d;

        public int MaxTextLength => options.MaxTextLength;

        public string TagMode => options.TagMode;

        public IReadOnlyDictionary<string, string> TagModeBySource { get; } = new Dictionary<string, string>();

        public bool RequestLogEnabled => false;

        public int RequestLogMaxRows => 0;

        public string? AudioDirectory => options.AudioDirectory;

        public bool StoreAudio => false;

        public long AudioMaxBytes => 0;

        public int AudioRetentionDays => 0;

        public int AudioLabeledRetentionDays => 0;

        public long MaxVoiceBytes => 5 * 1024 * 1024;

        public int MaxVoiceSeconds => 30;
    }

    private sealed class StubSpeechSynthesizer : ISpeechSynthesizer
    {
        public bool IsConfigured => false;

        public string? UnavailableReason => "test";

        public Task<SpeechSynthesisResult> SynthesizeAsync(
            string text,
            string? voice,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Синтез в тесте не подключён.");
    }

    private sealed class StubSpeechTranscriber : ISpeechTranscriber
    {
        public Task<TranscriptionResult> TranscribeAsync(
            Stream audio,
            AudioFormat format,
            CancellationToken cancellationToken = default)
            => Task.FromResult(TranscriptionResult.Empty);
    }
}
