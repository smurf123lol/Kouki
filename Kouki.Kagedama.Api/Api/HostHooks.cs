using System.Globalization;
using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Kouki.PluginHost;

namespace Kouki.Kagedama.Api.Api;

/// <summary>
/// Хостовые хуки T144 П4: <c>system.health</c> и <c>modules.info</c>.
/// </summary>
/// <remarks>
/// <para>
/// Эти хуки объявляет само ядро (а не модуль): дашборд — санкционированный читатель
/// состояния ядра, и по правилу T144 «чтение наружу только через <c>/api/hooks</c>»
/// он не должен ходить за этим на предметные эндпоинты.
/// </para>
/// <para>
/// Дескрипторы передаются в <see cref="HookRegistry"/> снаружи (они не проходят через
/// загрузчик модулей), а провайдеры регистрируются в DI хоста как обычные
/// <see cref="IHookProvider"/>.
/// </para>
/// </remarks>
public static class HostHooks
{
    /// <summary>Имя хука сводного состояния ядра.</summary>
    public const string SystemHealth = "system.health";

    /// <summary>Имя хука состава модулей.</summary>
    public const string ModulesInfo = "modules.info";

    /// <summary>Дескрипторы хостовых хуков.</summary>
    public static IReadOnlyList<HookDescriptor> Descriptors { get; } = new[]
    {
        new HookDescriptor(
            SystemHealth,
            Owner: "system",
            Version: 1,
            HookMode.Snapshot,
            TtlMs: 15_000,
            HookAuth.Host,
            Readers: new[] { HookCallers.Host },
            DocsPath: "hooks/system.health.md"),
        new HookDescriptor(
            ModulesInfo,
            Owner: "modules",
            Version: 1,
            HookMode.Snapshot,
            TtlMs: 5_000,
            HookAuth.Host,
            Readers: new[] { HookCallers.Host },
            DocsPath: "hooks/modules.info.md"),
    };

    /// <summary>Счётчик загруженного/сломанного: стабильный seq снимка.</summary>
    public static long SeqOf(ModulesReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        unchecked
        {
            long hash = 17;
            foreach (ModuleInfo module in report.Modules.OrderBy(module => module.Id, StringComparer.Ordinal))
            {
                hash = (hash * 31) + module.Id.GetHashCode(StringComparison.Ordinal);
                hash = (hash * 31) + (int)module.Status;
                // T146: lifecycle входит в seq — иначе переход pending→running (и обратно)
                // не менял бы ETag, и клиент до истечения ttl видел бы старое тело.
                hash = (hash * 31) + (int)module.Lifecycle;
                hash = (hash * 31) + (module.Error?.GetHashCode(StringComparison.Ordinal) ?? 0);
            }

            return Math.Abs(hash);
        }
    }
}

/// <summary>Хук <c>system.health</c>: одна карточка «жив ли хост и модули».</summary>
public sealed class SystemHealthHookProvider(ModulesReport report, TimeProvider time) : IHookProvider
{
    /// <inheritdoc />
    public string HookName => HostHooks.SystemHealth;

    /// <inheritdoc />
    public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
    {
        IReadOnlyList<ModuleInfo> modules = report.Modules;
        int failed = modules.Count(module => module.Status == ModuleLoadStatus.Failed);
        JsonObject data = new()
        {
            ["status"] = failed == 0 ? "ok" : "degraded",
            ["modules"] = new JsonObject
            {
                ["total"] = modules.Count,
                ["loaded"] = modules.Count(module => module.Status == ModuleLoadStatus.Loaded),
                ["failed"] = failed,
            },
        };

        HookDescriptor descriptor = HostHooks.Descriptors[0];
        return ValueTask.FromResult(new HookEnvelope(
            descriptor.Name,
            descriptor.Owner,
            descriptor.Version,
            descriptor.Mode,
            time.GetUtcNow(),
            Seq: HostHooks.SeqOf(report),
            NextCursor: null,
            HasMore: false,
            descriptor.TtlMs,
            data));
    }
}

/// <summary>Хук <c>modules.info</c>: состав модулей без предметных данных.</summary>
public sealed class ModulesInfoHookProvider(ModulesReport report, TimeProvider time) : IHookProvider
{
    /// <inheritdoc />
    public string HookName => HostHooks.ModulesInfo;

    /// <inheritdoc />
    public ValueTask<HookEnvelope> ReadAsync(HookQuery query, CancellationToken cancellationToken)
    {
        var array = new JsonArray();
        foreach (ModuleInfo module in report.Modules.OrderBy(module => module.Id, StringComparer.Ordinal))
        {
            array.Add(new JsonObject
            {
                ["id"] = module.Id,
                ["version"] = module.Version?.ToString(3),
                ["status"] = module.Status switch
                {
                    ModuleLoadStatus.Loaded => "loaded",
                    ModuleLoadStatus.Failed => "failed",
                    _ => "skipped",
                },
                ["error"] = module.Error,
                ["lifecycle"] = module.Lifecycle.ToWireName(),
            });
        }

        JsonObject data = new()
        {
            ["count"] = report.Modules.Count,
            ["loaded"] = report.Modules.Count(module => module.Status == ModuleLoadStatus.Loaded),
            ["failed"] = report.Modules.Count(module => module.Status == ModuleLoadStatus.Failed),
            ["modules"] = array,
        };

        HookDescriptor descriptor = HostHooks.Descriptors[1];
        return ValueTask.FromResult(new HookEnvelope(
            descriptor.Name,
            descriptor.Owner,
            descriptor.Version,
            descriptor.Mode,
            time.GetUtcNow(),
            Seq: HostHooks.SeqOf(report),
            NextCursor: null,
            HasMore: false,
            descriptor.TtlMs,
            data));
    }
}
