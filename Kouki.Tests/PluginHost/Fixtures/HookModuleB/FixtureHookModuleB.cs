using System.Reflection;
using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.Tests.PluginHost.Fixtures.HookModuleB;

/// <summary>
/// Тестовый модуль с двумя хуками: снимок состояния и лента изменений.
/// </summary>
/// <remarks>
/// Используется тестами загрузчика: ядро сверяет дескрипторы с
/// <c>capabilities.hooks.provide</c> из <c>module.json</c> и выдаёт
/// <see cref="IHookReader"/> только модулям с <c>capabilities.hooks.read</c>.
/// </remarks>
public sealed class FixtureHookModuleB : IKoukiModule, IHookModule
{
    /// <summary>Имя хука-снимка.</summary>
    public const string StateHook = "hookmodb.state";

    /// <summary>Имя хука-ленты.</summary>
    public const string FeedHook = "hookmodb.feed";

    /// <inheritdoc />
    public string Id => "hookmodb";

    /// <inheritdoc />
    public Version Version => new(1, 0, 0);

    /// <inheritdoc />
    public int ApiVersion => KoukiModuleContract.Version;

    /// <inheritdoc />
    public IReadOnlyCollection<Assembly> CommandAssemblies { get; } = Array.Empty<Assembly>();

    /// <inheritdoc />
    public IReadOnlyList<HookDescriptor> Hooks { get; } = new[]
    {
        new HookDescriptor(
            StateHook,
            "hookmodb",
            Version: 1,
            HookMode.Snapshot,
            TtlMs: 1000,
            HookAuth.Host,
            new[] { HookCallers.Host, HookCallers.Module("reader") },
            MaxLimit: 50),
        new HookDescriptor(
            FeedHook,
            "hookmodb",
            Version: 1,
            HookMode.Append,
            TtlMs: 0,
            HookAuth.Host,
            new[] { HookCallers.Host },
            MaxLimit: 2),
    };

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        // Внимание: TryAdd для одного ServiceType оставляет только первого —
        // у модуля может быть несколько провайдеров, поэтому Add.
        services.AddSingleton<IHookProvider, FixtureStateProvider>();
        services.AddSingleton<IHookProvider, FixtureFeedProvider>();
    }
}

/// <summary>Провайдер хука-снимка: отдаёт валидный конверт с seq.</summary>
public sealed class FixtureStateProvider : IHookProvider
{
    /// <inheritdoc />
    public string HookName => FixtureHookModuleB.StateHook;

    /// <inheritdoc />
    public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
        => ValueTask.FromResult(new HookEnvelope(
            HookName,
            "hookmodb",
            1,
            HookMode.Snapshot,
            DateTimeOffset.UtcNow,
            Seq: 7,
            NextCursor: null,
            HasMore: false,
            TtlMs: 1000,
            new JsonObject { ["status"] = "ok", ["count"] = 42 }));
}

/// <summary>Провайдер хука-ленты: отдаёт страницу и курсор.</summary>
public sealed class FixtureFeedProvider : IHookProvider
{
    /// <inheritdoc />
    public string HookName => FixtureHookModuleB.FeedHook;

    /// <inheritdoc />
    public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
        => ValueTask.FromResult(new HookEnvelope(
            HookName,
            "hookmodb",
            1,
            HookMode.Append,
            DateTimeOffset.UtcNow,
            Seq: null,
            NextCursor: "c1",
            HasMore: true,
            TtlMs: 0,
            new JsonObject { ["items"] = new JsonArray(), ["limit"] = query.Limit ?? 0 }));
}
