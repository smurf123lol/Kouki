using System.Net;
using System.Text.Json.Nodes;

using Kouki.Kagedama.Api.Api;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kouki.Tests.PluginHost;

/// <summary>
/// Хуки ядра (T144 П1): дескрипторы, конверт, права читателей, кэш, HTTP-эндпоинты
/// и сверка объявленных возможностей с реализацией модуля.
/// </summary>
public sealed class HooksTests : PluginHostTestBase
{
    private const string HookModuleEntryType = "Kouki.Tests.PluginHost.Fixtures.HookModule.FixtureHookModule";
    private const string HookModuleFileName = "Kouki.Tests.PluginHost.Fixtures.HookModule.dll";
    private const string StateHook = "demo.state";
    private const string FeedHook = "demo.feed";
    private const string ModuleStateHook = "hookmod.state";
    private const string ModuleFeedHook = "hookmod.feed";

    [Fact]
    public void Descriptors_come_from_loaded_modules_between_plugins()
    {
        HookRegistry registry = NewRegistry(out _);

        Assert.Equal(2, registry.Descriptors.Count);
        Assert.Equal(StateHook, registry.Descriptors[0].Name);
        Assert.Equal("demo", registry.Descriptors[0].Owner);
        Assert.Equal(HookMode.Snapshot, registry.Descriptors[0].Mode);
        Assert.Equal(FeedHook, registry.Descriptors[1].Name);
        Assert.Equal(HookMode.Append, registry.Descriptors[1].Mode);
    }

    [Fact]
    public async Task Read_returns_validated_envelope_for_host()
    {
        HookRegistry registry = NewRegistry(out _);

        HookEnvelope envelope = await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);

        Assert.Equal(StateHook, envelope.Hook);
        Assert.Equal("demo", envelope.Owner);
        Assert.Equal(HookMode.Snapshot, envelope.Mode);
        Assert.NotNull(envelope.Seq);
        Assert.Equal("ok", envelope.Data["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Readers_gate_module_callers()
    {
        HookRegistry registry = NewRegistry(out _);

        HookEnvelope allowed = await registry.ReadAsync(
            StateHook, HookCallers.Module("reader"), new HookQuery(), CancellationToken.None);
        Assert.Equal(StateHook, allowed.Hook);

        HookException forbidden = await Assert.ThrowsAsync<HookException>(() => registry
            .ReadAsync(StateHook, HookCallers.Module("other"), new HookQuery(), CancellationToken.None).AsTask());
        Assert.Equal(HookErrorCodes.Forbidden, forbidden.Code);

        HookException feedForbidden = await Assert.ThrowsAsync<HookException>(() => registry
            .ReadAsync(FeedHook, HookCallers.Module("reader"), new HookQuery(), CancellationToken.None).AsTask());
        Assert.Equal(HookErrorCodes.Forbidden, feedForbidden.Code);
    }

    [Fact]
    public async Task Unknown_hook_returns_code()
    {
        HookRegistry registry = NewRegistry(out _);

        HookException unknown = await Assert.ThrowsAsync<HookException>(() => registry
            .ReadAsync("demo.missing", HookCallers.Host, new HookQuery(), CancellationToken.None).AsTask());
        Assert.Equal(HookErrorCodes.Unknown, unknown.Code);
    }

    [Fact]
    public async Task Snapshot_rejects_cursor_and_append_accepts_it()
    {
        HookRegistry registry = NewRegistry(out _);

        HookException badCursor = await Assert.ThrowsAsync<HookException>(() => registry
            .ReadAsync(StateHook, HookCallers.Host, new HookQuery(Cursor: "abc"), CancellationToken.None).AsTask());
        Assert.Equal(HookErrorCodes.BadCursor, badCursor.Code);

        HookEnvelope feed = await registry.ReadAsync(
            FeedHook, HookCallers.Host, new HookQuery(Cursor: "c1"), CancellationToken.None);
        Assert.Equal("c1", feed.NextCursor);
        Assert.True(feed.HasMore);
    }

    [Fact]
    public async Task Limit_is_clamped_by_descriptor()
    {
        HookRegistry registry = NewRegistry(out _);

        HookEnvelope tooLarge = await registry.ReadAsync(
            FeedHook, HookCallers.Host, new HookQuery(Limit: 1000), CancellationToken.None);
        Assert.Equal(2, tooLarge.Data["limit"]!.GetValue<int>());

        HookEnvelope tooSmall = await registry.ReadAsync(
            FeedHook, HookCallers.Host, new HookQuery(Limit: 0), CancellationToken.None);
        Assert.Equal(1, tooSmall.Data["limit"]!.GetValue<int>());
    }

    [Fact]
    public void Envelope_with_unknown_head_field_is_invalid()
    {
        HookDescriptor descriptor = DescriptorOf(StateHook);
        JsonObject envelope = EnvelopeJson(descriptor);
        envelope["extra"] = "лишнее";

        HookException exception = Assert.Throws<HookException>(() => HookEnvelopes.ValidateJson(descriptor, envelope));
        Assert.Equal(HookErrorCodes.InvalidEnvelope, exception.Code);
    }

    [Fact]
    public void Envelope_with_too_large_data_is_invalid()
    {
        HookDescriptor descriptor = DescriptorOf(StateHook);
        JsonObject envelope = EnvelopeJson(descriptor);
        envelope["data"] = new JsonObject { ["blob"] = new string('x', HookEnvelopes.MaxDataBytes + 16) };

        HookException exception = Assert.Throws<HookException>(() => HookEnvelopes.ValidateJson(descriptor, envelope));
        Assert.Equal(HookErrorCodes.InvalidEnvelope, exception.Code);
        Assert.Contains("байт", exception.Message);
    }

    [Fact]
    public void Envelope_with_too_deep_data_is_invalid()
    {
        HookDescriptor descriptor = DescriptorOf(StateHook);
        JsonNode node = new JsonObject { ["leaf"] = "x" };
        for (int level = 0; level < HookEnvelopes.MaxDataDepth; level++)
        {
            node = new JsonObject { ["nested"] = node };
        }

        JsonObject envelope = EnvelopeJson(descriptor);
        envelope["data"] = node;

        HookException exception = Assert.Throws<HookException>(() => HookEnvelopes.ValidateJson(descriptor, envelope));
        Assert.Equal(HookErrorCodes.InvalidEnvelope, exception.Code);
        Assert.Contains("глубина", exception.Message);
    }

    [Fact]
    public void Typed_envelope_with_head_mismatch_is_invalid()
    {
        HookDescriptor descriptor = DescriptorOf(StateHook);
        HookEnvelope wrongOwner = new(
            descriptor.Name,
            "чужой",
            descriptor.Version,
            descriptor.Mode,
            DateTimeOffset.UtcNow,
            1,
            null,
            false,
            descriptor.TtlMs,
            new JsonObject());

        HookException exception = Assert.Throws<HookException>(() => HookEnvelopes.Validate(descriptor, wrongOwner));
        Assert.Equal(HookErrorCodes.InvalidEnvelope, exception.Code);
    }

    [Fact]
    public async Task Cache_serves_reads_within_ttl_and_refreshes_after()
    {
        ManualTimeProvider time = new();
        CountingProvider provider = new(StateHook, mode: HookMode.Snapshot, ttlMs: 1000);
        HookRegistry registry = NewRegistry(out _, provider, time);

        await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        Assert.Equal(1, provider.Calls);

        time.Now = time.Now.AddMilliseconds(1500);
        await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Force_query_bypasses_cache_within_ttl()
    {
        ManualTimeProvider time = new();
        CountingProvider provider = new(StateHook, mode: HookMode.Snapshot, ttlMs: 1000);
        HookRegistry registry = NewRegistry(out _, provider, time);

        await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        Assert.Equal(1, provider.Calls);

        // Force = true сбрасывает проверку кэша и вызывает провайдер даже при неистекшем TTL
        await registry.ReadAsync(StateHook, HookCallers.Host, new HookQuery(Force: true), CancellationToken.None);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public void HookDescriptor_supports_optional_InitContext()
    {
        var init = new JsonObject
        {
            ["poll"] = false,
            ["card"] = new JsonObject { ["type"] = "AdaptiveCard" }
        };

        var descriptor = new HookDescriptor(
            "demo.card", "demo", 1, HookMode.Snapshot, 1000, HookAuth.Host,
            new[] { HookCallers.Host },
            InitContext: init);

        Assert.NotNull(descriptor.InitContext);
        Assert.False(descriptor.InitContext["poll"]!.GetValue<bool>());
        Assert.Equal("AdaptiveCard", descriptor.InitContext["card"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void ETag_is_stable_and_depends_on_head()
    {
        HookDescriptor descriptor = DescriptorOf(StateHook);
        HookEnvelope first = new(
            descriptor.Name, descriptor.Owner, descriptor.Version, descriptor.Mode,
            DateTimeOffset.UtcNow, 1, null, false, descriptor.TtlMs, new JsonObject());
        HookEnvelope same = first with { Data = new JsonObject { ["different"] = true } };
        HookEnvelope next = first with { Seq = 2 };

        Assert.Equal(HookETags.Of(first), HookETags.Of(same));
        Assert.NotEqual(HookETags.Of(first), HookETags.Of(next));
    }

    [Fact]
    public async Task Loader_loads_module_with_declared_hooks()
    {
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: new[] { ModuleStateHook });

        (_, ModulesReport report) = LoadOnly(root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Loaded, module.Status);
        Assert.Equal(2, report.Hooks.Count);
        Assert.All(report.Hooks, hook => Assert.Equal("hookmod", hook.Owner));
        Assert.Contains("hookmod", report.HookReaderModuleIds);
    }

    [Fact]
    public void Loader_fails_module_that_provides_undeclared_hook()
    {
        string root = CreateModulesRoot();
        StageModule(root, "hookmod", "1.0.0", "HookModule", HookModuleFileName, HookModuleEntryType);

        (_, ModulesReport report) = LoadOnly(root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("не объявлен в capabilities.hooks.provide", module.Error);
    }

    [Fact]
    public void Loader_fails_declared_hook_without_descriptor()
    {
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook, "hookmod.ghost" }, read: Array.Empty<string>());

        (_, ModulesReport report) = LoadOnly(root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("не вернул его дескриптор", module.Error);
    }

    [Fact]
    public void Loader_fails_duplicate_declared_hook()
    {
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleStateHook, ModuleFeedHook }, read: Array.Empty<string>());

        (_, ModulesReport report) = LoadOnly(root);

        ModuleInfo module = Assert.Single(report.Modules);
        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains("повторяет хук", module.Error);
    }

    [Theory]
    [InlineData("shared", "host", "capabilities.db")]
    [InlineData("own", "open", "capabilities.auth")]
    [InlineData("own", "host", null)]
    public void Loader_validates_declared_capabilities(string db, string auth, string? expectedErrorFragment)
    {
        string root = CreateModulesRoot();
        StageHookModule(
            root,
            provide: new[] { ModuleStateHook, ModuleFeedHook },
            read: Array.Empty<string>(),
            db: db,
            auth: auth);

        (_, ModulesReport report) = LoadOnly(root);

        ModuleInfo module = Assert.Single(report.Modules);
        if (expectedErrorFragment is null)
        {
            Assert.True(module.Status == ModuleLoadStatus.Loaded, $"модуль ушёл в failed: {module.Error}");
            return;
        }

        Assert.Equal(ModuleLoadStatus.Failed, module.Status);
        Assert.Contains(expectedErrorFragment, module.Error);
    }

    [Fact]
    public async Task Hook_of_failed_module_is_unavailable_but_still_listed()
    {
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: Array.Empty<string>());
        ServiceCollection services = new();
        ModulesReport report = LoadModules(services, root);

        Assert.Equal(2, report.Hooks.Count);

        // Жизненный цикл/старт упал уже после загрузки: модуль остаётся владельцем
        // хуков, дескрипторы видны, но чтение отвечает hook_unavailable (T146 П2).
        report.MarkFailed("hookmod", "lifecycle_start: FixtureLifecycle: модуль не поднялся");

        HookRegistry registry = new(report, Array.Empty<IHookProvider>());
        Assert.Equal(2, registry.Descriptors.Count);

        HookException exception = await Assert.ThrowsAsync<HookException>(() => registry
            .ReadAsync(ModuleStateHook, HookCallers.Host, new HookQuery(), CancellationToken.None)
            .AsTask());

        Assert.Equal(HookErrorCodes.Unavailable, exception.Code);
        Assert.Contains("failed", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loader_registers_reader_for_read_capable_module()
    {
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: new[] { ModuleStateHook });

        ServiceCollection services = new();
        ModulesReport report = LoadModules(services, root);
        services.AddHookRegistry(report);
        using ServiceProvider provider = services.BuildServiceProvider();

        IHookReader reader = provider.GetRequiredKeyedService<IHookReader>("hookmod");

        // N5 (T144 П2): модулям общий реестр не виден — только keyed host и их HookReader.
        Assert.Null(provider.GetService<IHookRegistry>());
        Assert.NotNull(provider.GetRequiredKeyedService<IHookRegistry>(HookCallers.Host));

        // Владелец хука сам решает, кого пускать: объявленной возможности мало.
        HookException forbidden = await Assert.ThrowsAsync<HookException>(() => reader
            .ReadAsync(ModuleStateHook, new HookQuery(), CancellationToken.None).AsTask());
        Assert.Equal(HookErrorCodes.Forbidden, forbidden.Code);
    }

    [Fact]
    public void Loader_does_not_register_reader_without_read_capability()
    {
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: Array.Empty<string>());

        ServiceCollection services = new();
        ModulesReport report = LoadModules(services, root);
        services.AddHookRegistry(report);
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Null(provider.GetKeyedService<IHookReader>("hookmod"));
    }

    [Fact]
    public async Task Throwing_provider_does_not_break_other_hooks()
    {
        // T157: 19.11.2026 модуль obsidian падал в конструкторе провайдера
        // (SQLite Error 14: unable to open database file), и 500 отвечали ВСЕ хуки,
        // включая хуки ядра и живых модулей. Реестр обязан пережить одного упавшего.
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: Array.Empty<string>());

        ServiceCollection services = new();
        ModulesReport report = LoadModules(services, root);
        services.AddSingleton<IHookProvider, ThrowingProvider>();
        services.AddHookRegistry(report, hostHooks: new[]
        {
            new HookDescriptor(
                ThrowingProvider.Hook,
                "broken",
                Version: 1,
                HookMode.Snapshot,
                TtlMs: 0,
                HookAuth.Host,
                new[] { HookCallers.Host }),
        });
        using ServiceProvider provider = services.BuildServiceProvider();

        IHookRegistry registry = provider.GetRequiredKeyedService<IHookRegistry>(HookCallers.Host);

        // Дескриптор упавшего владельца остаётся в списке: клиент видит хук и его 503.
        Assert.Contains(registry.Descriptors, descriptor => descriptor.Name == ThrowingProvider.Hook);

        // Живой модуль продолжает отдавать данные.
        HookEnvelope envelope = await registry.ReadAsync(
            ModuleStateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        Assert.Equal(ModuleStateHook, envelope.Hook);

        HookException failure = await Assert.ThrowsAsync<HookException>(() => registry
            .ReadAsync(ThrowingProvider.Hook, HookCallers.Host, new HookQuery(), CancellationToken.None)
            .AsTask());

        Assert.Equal(HookErrorCodes.Unavailable, failure.Code);
        Assert.Contains("провайдер не создался", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provider_registered_after_add_hook_registry_is_resolved()
    {
        // D1 из ревью T157: хостовые провайдеры (system.health, modules.info) регистрируются
        // ПОСЛЕ AddHookRegistry — см. Kouki.Kagedama.Api/Program.cs (AddHookRegistry :173,
        // AddSingleton<IHookProvider> :174-181). Снимок регистраций в момент вызова ломал их:
        // /api/hooks/system.health отвечал 503. Снимок обязан браться при создании реестра.
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: Array.Empty<string>());

        ServiceCollection services = new();
        ModulesReport report = LoadModules(services, root);
        services.AddHookRegistry(report, hostHooks: new[]
        {
            new HookDescriptor(
                LateProvider.Hook,
                "host",
                Version: 1,
                HookMode.Snapshot,
                TtlMs: 0,
                HookAuth.Host,
                new[] { HookCallers.Host }),
        });

        // Провайдер хоста приходит после реестра — ровно как в Program.cs.
        services.AddSingleton<IHookProvider, LateProvider>();

        using ServiceProvider provider = services.BuildServiceProvider();
        IHookRegistry registry = provider.GetRequiredKeyedService<IHookRegistry>(HookCallers.Host);

        // Обычный (неупавший) провайдер из модуля виден, поздно зарегистрированный — тоже.
        HookEnvelope moduleHook = await registry.ReadAsync(
            ModuleStateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        Assert.Equal(ModuleStateHook, moduleHook.Hook);

        HookEnvelope lateHook = await registry.ReadAsync(
            LateProvider.Hook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        Assert.Equal(LateProvider.Hook, lateHook.Hook);
    }

    [Fact]
    public async Task Hooks_endpoint_lists_descriptors_without_data()
    {
        (WebApplication app, HttpClient client) = await StartHookHostAsync(NewRegistry(out _));
        try
        {
            HttpResponseMessage response = await client.GetAsync(new Uri("/api/hooks", UriKind.Relative));
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(StateHook, body);
            Assert.Contains("\"mode\":\"snapshot\"", body);
            Assert.Contains("\"maxLimit\":50", body);
            Assert.DoesNotContain("\"data\"", body);
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Hooks_endpoint_returns_envelope_with_etag_and_304()
    {
        (WebApplication app, HttpClient client) = await StartHookHostAsync(NewRegistry(out _));
        try
        {
            HttpResponseMessage response = await client.GetAsync(
                new Uri($"/api/hooks/{StateHook}", UriKind.Relative));
            string body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("\"hook\":\"demo.state\"", body);
            Assert.Contains("\"seq\":1", body);
            Assert.Contains("\"data\":{\"status\":\"ok\"", body);

            string etag = Assert.Single(response.Headers.GetValues("ETag"));
            Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.CacheControl?.MaxAge);

            using HttpRequestMessage conditional = new(HttpMethod.Get, new Uri($"/api/hooks/{StateHook}", UriKind.Relative));
            conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);
            HttpResponseMessage notModified = await client.SendAsync(conditional);
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Hooks_endpoint_returns_error_contract()
    {
        (WebApplication app, HttpClient client) = await StartHookHostAsync(NewRegistry(out _));
        try
        {
            HttpResponseMessage unknown = await client.GetAsync(new Uri("/api/hooks/demo.missing", UriKind.Relative));
            string unknownBody = await unknown.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Contains("\"code\":\"hook_unknown\"", unknownBody);

            HttpResponseMessage badCursor = await client.GetAsync(
                new Uri($"/api/hooks/{StateHook}?cursor=abc", UriKind.Relative));
            Assert.Equal(HttpStatusCode.BadRequest, badCursor.StatusCode);
            Assert.Contains("\"code\":\"bad_cursor\"", await badCursor.Content.ReadAsStringAsync());
        }
        finally
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task ApplyServices_keeps_hook_providers_of_every_module()
    {
        // T144 П4: провайдеры хуков — коллекционный сервис. Раньше ApplyServices
        // переносил дескрипторы только первого модуля с IHookProvider, и у остальных
        // хуки отдавались с hook_unavailable.
        string root = CreateModulesRoot();
        StageHookModule(root, provide: new[] { ModuleStateHook, ModuleFeedHook }, read: Array.Empty<string>());
        StageModule(
            root,
            "hookmodb",
            "1.0.0",
            "HookModuleB",
            "Kouki.Tests.PluginHost.Fixtures.HookModuleB.dll",
            "Kouki.Tests.PluginHost.Fixtures.HookModuleB.FixtureHookModuleB",
            manifest =>
            {
                manifest["capabilities"] = new Dictionary<string, object?>
                {
                    ["hooks"] = new Dictionary<string, object?>
                    {
                        ["provide"] = new[] { "hookmodb.state", "hookmodb.feed" },
                        ["read"] = Array.Empty<string>(),
                    },
                    ["db"] = "own",
                    ["auth"] = "host",
                };
            });

        var services = new ServiceCollection();
        ModulesReport report = LoadModules(services, root);
        using ServiceProvider provider = BuildProvider(services, report);
        var registry = new HookRegistry(report, provider.GetServices<IHookProvider>(), TimeProvider.System);

        HookEnvelope first = await registry.ReadAsync(ModuleStateHook, HookCallers.Host, new HookQuery(), CancellationToken.None);
        HookEnvelope second = await registry.ReadAsync("hookmodb.state", HookCallers.Host, new HookQuery(), CancellationToken.None);

        Assert.Equal("ok", first.Data["status"]!.GetValue<string>());
        Assert.Equal("ok", second.Data["status"]!.GetValue<string>());
    }

    private void StageHookModule(
        string root,
        string[] provide,
        string[] read,
        string db = "own",
        string auth = "host")
    {
        StageModule(
            root,
            "hookmod",
            "1.0.0",
            "HookModule",
            HookModuleFileName,
            HookModuleEntryType,
            manifest =>
            {
                manifest["capabilities"] = new Dictionary<string, object?>
                {
                    ["hooks"] = new Dictionary<string, object?>
                    {
                        ["provide"] = provide,
                        ["read"] = read,
                    },
                    ["db"] = db,
                    ["auth"] = auth,
                };
            });
    }

    [Fact]
    public void Snapshot_envelope_requires_seq()
    {
        HookDescriptor descriptor = DescriptorOf(StateHook);
        HookEnvelope snapshot = new(
            descriptor.Name,
            descriptor.Owner,
            descriptor.Version,
            descriptor.Mode,
            DateTimeOffset.UtcNow,
            null,
            null,
            false,
            descriptor.TtlMs,
            new JsonObject());

        HookException typed = Assert.Throws<HookException>(() => HookEnvelopes.Validate(descriptor, snapshot));
        Assert.Equal(HookErrorCodes.InvalidEnvelope, typed.Code);
        Assert.Contains("seq", typed.Message);

        JsonObject json = EnvelopeJson(descriptor);
        json.Remove("seq");
        HookException invalid = Assert.Throws<HookException>(() => HookEnvelopes.ValidateJson(descriptor, json));
        Assert.Equal(HookErrorCodes.InvalidEnvelope, invalid.Code);
        Assert.Contains("seq", invalid.Message);
    }

    [Theory]
    [InlineData("demo.forbidden", System.Net.HttpStatusCode.Forbidden)]
    [InlineData("demo.unavailable", System.Net.HttpStatusCode.ServiceUnavailable)]
    public async Task Hooks_endpoint_maps_hook_errors(string hook, System.Net.HttpStatusCode expected)
    {
        (WebApplication app, HttpClient client) = await StartHookHostAsync(new ThrowingRegistry());

        HttpResponseMessage response = await client.GetAsync($"/api/hooks/{hook}");
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(expected, response.StatusCode);
        Assert.Contains(expected == System.Net.HttpStatusCode.Forbidden
            ? HookErrorCodes.Forbidden
            : HookErrorCodes.Unavailable, body);
        await app.StopAsync();
        await app.DisposeAsync();
    }



    [Fact]
    public async Task Hooks_endpoint_force_bypasses_etag_304()
    {
        CountingProvider provider = new(StateHook, HookMode.Snapshot, ttlMs: 1000);
        HookRegistry registry = NewRegistry(out _, provider);
        (WebApplication app, HttpClient client) = await StartHookHostAsync(registry);

        HttpResponseMessage first = await client.GetAsync($"/api/hooks/{StateHook}");
        Assert.Equal(System.Net.HttpStatusCode.OK, first.StatusCode);
        string etag = first.Headers.ETag!.Tag;

        HttpRequestMessage notModifiedRequest = new(HttpMethod.Get, $"/api/hooks/{StateHook}");
        notModifiedRequest.Headers.TryAddWithoutValidation("If-None-Match", etag);
        HttpResponseMessage notModifiedResponse = await client.SendAsync(notModifiedRequest);
        Assert.Equal(System.Net.HttpStatusCode.NotModified, notModifiedResponse.StatusCode);

        HttpRequestMessage forceRequest = new(HttpMethod.Get, $"/api/hooks/{StateHook}?force=true");
        forceRequest.Headers.TryAddWithoutValidation("If-None-Match", etag);
        HttpResponseMessage forceResponse = await client.SendAsync(forceRequest);
        Assert.Equal(System.Net.HttpStatusCode.OK, forceResponse.StatusCode);

        await app.StopAsync();
        await app.DisposeAsync();
    }

    [Fact]
    public async Task Mcp_HooksList_filters_card_widgets_unless_target_is_mcp()
    {
        var cardWidget = new HookDescriptor(
            "test.widget", "test", 1, HookMode.Snapshot, 1000, HookAuth.Host,
            new[] { HookCallers.Host },
            InitContext: new JsonObject { ["card"] = new JsonObject { ["type"] = "AdaptiveCard" } });

        var mcpHook = new HookDescriptor(
            "test.mcphook", "test", 1, HookMode.Snapshot, 1000, HookAuth.Host,
            new[] { HookCallers.Host },
            InitContext: new JsonObject { ["target"] = "mcp" });

        var plainHook = new HookDescriptor(
            "test.plain", "test", 1, HookMode.Snapshot, 1000, HookAuth.Host,
            new[] { HookCallers.Host });

        SimpleHookRegistry registry = new(new[] { cardWidget, mcpHook, plainHook });

        Kouki.Kagedama.Mcp.KoukiMcpTools tools = new(
            new DummyRouter(),
            new Kouki.Shimi.Context.ContextRegistry(),
            new ModulesReport(Array.Empty<ModuleInfo>()),
            new Kouki.Mugura.Registry.CommandRegistry(Array.Empty<System.Reflection.Assembly>()),
            registry);

        string json = await tools.InvokeAsync("hooks_list", null, CancellationToken.None);
        var parsed = JsonNode.Parse(json)!;
        var hooks = parsed["hooks"]!.AsArray();

        Assert.DoesNotContain(hooks, h => h!["hook"]!.GetValue<string>() == "test.widget");
        Assert.Contains(hooks, h => h!["hook"]!.GetValue<string>() == "test.mcphook");
        Assert.Contains(hooks, h => h!["hook"]!.GetValue<string>() == "test.plain");
    }

    private sealed class SimpleHookRegistry(IReadOnlyList<HookDescriptor> descriptors) : IHookRegistry
    {
        public IReadOnlyList<HookDescriptor> Descriptors => descriptors;

        public ValueTask<HookEnvelope> ReadAsync(
            string hook,
            string caller,
            HookQuery query,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();
    }

    private sealed class DummyRouter : Kouki.Mugura.Dispatcher.IRouter
    {
        public Task<JsonNode> RouteAsync(
            string commandName,
            JsonNode? argument,
            Kouki.Shimi.Context.IExecutionContext? context = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult<JsonNode>(new JsonObject());
    }

    private static HookRegistry NewRegistry(
        out CountingProvider counting,
        IHookProvider? provider = null,
        TimeProvider? time = null)
    {
        LocalHooksModule module = new();
        ModulesReport report = new(new[]
        {
            new ModuleInfo("demo", module.Version, ModuleLoadStatus.Loaded, null, module, null, null),
        });

        counting = new CountingProvider(StateHook, HookMode.Snapshot, ttlMs: 1000);
        IHookProvider state = provider ?? counting;
        return new HookRegistry(
            report,
            new IHookProvider[] { state, new FeedProvider() },
            time ?? TimeProvider.System);
    }

    private static HookDescriptor DescriptorOf(string name)
        => new LocalHooksModule().Hooks.Single(hook => hook.Name == name);

    private static JsonObject EnvelopeJson(HookDescriptor descriptor)
        => new()
        {
            ["hook"] = descriptor.Name,
            ["owner"] = descriptor.Owner,
            ["version"] = descriptor.Version,
            ["mode"] = descriptor.Mode.ToString().ToLowerInvariant(),
            ["generatedAt"] = DateTimeOffset.UtcNow.ToString("O"),
            ["seq"] = 1,
            ["nextCursor"] = null,
            ["hasMore"] = false,
            ["ttlMs"] = descriptor.TtlMs,
            ["data"] = new JsonObject { ["status"] = "ok" },
        };

    private static async Task<(WebApplication App, HttpClient Client)> StartHookHostAsync(IHookRegistry registry)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Test",
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        // Хост получает реестр keyed (T144 П2, N5): общий IHookRegistry модулям не виден.
        builder.Services.AddKeyedSingleton<IHookRegistry>(HookCallers.Host, registry);
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("api", limiter =>
        {
            limiter.PermitLimit = 1000;
            limiter.Window = TimeSpan.FromMinutes(1);
        }));

        WebApplication app = builder.Build();
        app.UseRateLimiter();
        app.MapHookEndpoints();
        await app.StartAsync();

        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    /// <summary>Реестр-заглушка для проверки HTTP-маппинга 403/503 (T144 П2, N6).</summary>
    private sealed class ThrowingRegistry : IHookRegistry
    {
        public IReadOnlyList<HookDescriptor> Descriptors => Array.Empty<HookDescriptor>();

        public ValueTask<HookEnvelope> ReadAsync(
            string hook,
            string caller,
            HookQuery query,
            CancellationToken cancellationToken)
        {
            _ = caller;
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();

            throw hook.EndsWith(".forbidden", StringComparison.Ordinal)
                ? new HookException(HookErrorCodes.Forbidden, $"Читатель не допущен к '{hook}'.")
                : new HookException(HookErrorCodes.Unavailable, $"У хука '{hook}' нет провайдера.");
        }
    }

    /// <summary>Модуль-фикстура для тестов реестра: два хука без загрузчика.</summary>
    private sealed class LocalHooksModule : IKoukiModule, IHookModule
    {
        public string Id => "demo";

        public Version Version => new(1, 0, 0);

        public int ApiVersion => KoukiModuleContract.Version;

        public IReadOnlyCollection<System.Reflection.Assembly> CommandAssemblies { get; }
            = Array.Empty<System.Reflection.Assembly>();

        public IReadOnlyList<HookDescriptor> Hooks { get; } = new[]
        {
            new HookDescriptor(
                StateHook,
                "demo",
                Version: 1,
                HookMode.Snapshot,
                TtlMs: 1000,
                HookAuth.Host,
                new[] { HookCallers.Host, HookCallers.Module("reader") },
                MaxLimit: 50),
            new HookDescriptor(
                FeedHook,
                "demo",
                Version: 1,
                HookMode.Append,
                TtlMs: 0,
                HookAuth.Host,
                new[] { HookCallers.Host },
                MaxLimit: 2),
        };

        public void ConfigureServices(IServiceCollection services)
        {
        }
    }

    /// <summary>Провайдер хоста, зарегистрированный после <c>AddHookRegistry</c> (D1 ревью T157).</summary>
    private sealed class LateProvider : IHookProvider
    {
        public const string Hook = "host.late";

        public string HookName => Hook;

        public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
            => ValueTask.FromResult(new HookEnvelope(
                Hook,
                "host",
                1,
                HookMode.Snapshot,
                DateTimeOffset.UtcNow,
                Seq: 1,
                NextCursor: null,
                HasMore: false,
                0,
                new JsonObject { ["status"] = "ok" }));
    }

    /// <summary>
    /// Провайдер, падающий в конструкторе (T157): так ведёт себя модуль, который не смог
    /// открыть свою БД при регистрации сервисов.
    /// </summary>
    private sealed class ThrowingProvider : IHookProvider
    {
        public const string Hook = "broken.state";

        public ThrowingProvider()
        {
            throw new InvalidOperationException(
                "SQLite Error 14: 'unable to open database file'.");
        }

        public string HookName => Hook;

        public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
            => throw new InvalidOperationException("Провайдер не создался.");
    }

    /// <summary>Провайдер-счётчик: тесты кэша видят, сколько раз его позвали.</summary>
    private sealed class CountingProvider : IHookProvider
    {
        private readonly HookMode _mode;
        private readonly int _ttlMs;

        public CountingProvider(string hookName, HookMode mode, int ttlMs)
        {
            HookName = hookName;
            _mode = mode;
            _ttlMs = ttlMs;
        }

        public string HookName { get; }

        public int Calls { get; private set; }

        public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(new HookEnvelope(
                HookName,
                "demo",
                1,
                _mode,
                DateTimeOffset.UtcNow,
                Seq: Calls,
                NextCursor: null,
                HasMore: false,
                _ttlMs,
                new JsonObject { ["status"] = "ok", ["calls"] = Calls }));
        }
    }

    private sealed class FeedProvider : IHookProvider
    {
        public string HookName => FeedHook;

        public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
            => ValueTask.FromResult(new HookEnvelope(
                HookName,
                "demo",
                1,
                HookMode.Append,
                DateTimeOffset.UtcNow,
                Seq: null,
                NextCursor: "c1",
                HasMore: true,
                TtlMs: 0,
                new JsonObject { ["items"] = new JsonArray(), ["limit"] = query.Limit ?? 0 }));
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
