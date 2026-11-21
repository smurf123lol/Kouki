using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kouki.Kagedama.Contracts.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Kouki.PluginHost;

/// <summary>
/// Правила головы конверта хука (T144): что ядро проверяет у любого провайдера.
/// </summary>
/// <remarks>
/// Тело (<see cref="HookEnvelope.Data"/>) — предметные правила модуля; голова —
/// правила ядра. Проверка идёт по типизированному конверту и по его JSON-форме:
/// JSON-вариант нужен, чтобы правила были проверяемы снаружи (тесты §4.1) и чтобы
/// «неизвестное поле головы» отвергалось даже в ручном ответе.
/// </remarks>
public static class HookEnvelopes
{
    /// <summary>Максимальный размер тела в байтах (1 MiB после сериализации).</summary>
    public const int MaxDataBytes = 1024 * 1024;

    /// <summary>Максимальная глубина вложенности тела.</summary>
    public const int MaxDataDepth = 8;

    /// <summary>Допустимые поля головы конверта.</summary>
    public static readonly IReadOnlyList<string> HeadFields = new[]
    {
        "hook", "owner", "version", "mode", "generatedAt", "seq", "nextCursor", "hasMore", "ttlMs", "data",
    };

    /// <summary>
    /// Проверяет типизированный конверт провайдера против дескриптора.
    /// </summary>
    /// <param name="descriptor">Дескриптор хука.</param>
    /// <param name="envelope">Конверт, который вернул провайдер.</param>
    /// <exception cref="HookException">Конверт нарушает правила головы.</exception>
    public static void Validate(HookDescriptor descriptor, HookEnvelope? envelope)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (envelope is null)
        {
            throw Invalid($"{descriptor.Name}: провайдер вернул null вместо конверта.");
        }

        if (!string.Equals(envelope.Hook, descriptor.Name, StringComparison.Ordinal))
        {
            throw Invalid($"{descriptor.Name}: в конверте hook '{envelope.Hook}' не совпадает с дескриптором.");
        }

        if (!string.Equals(envelope.Owner, descriptor.Owner, StringComparison.Ordinal))
        {
            throw Invalid($"{descriptor.Name}: в конверте owner '{envelope.Owner}' не совпадает с дескриптором '{descriptor.Owner}'.");
        }

        if (envelope.Version != descriptor.Version)
        {
            throw Invalid($"{descriptor.Name}: в конверте version {envelope.Version} не совпадает с дескриптором {descriptor.Version}.");
        }

        if (envelope.Mode != descriptor.Mode)
        {
            throw Invalid($"{descriptor.Name}: в конверте mode {envelope.Mode} не совпадает с дескриптором {descriptor.Mode}.");
        }

        // Snapshot обязан нести seq (T144 П2, N1): ETag строится по голове, и «снимок
        // без seq» дал бы 304 со старым телом, хотя данные провайдер уже обновил.
        if (descriptor.Mode == HookMode.Snapshot && envelope.Seq is null)
        {
            throw Invalid($"{descriptor.Name}: snapshot-конверт обязан содержать seq.");
        }

        if (envelope.TtlMs != descriptor.TtlMs)
        {
            throw Invalid($"{descriptor.Name}: в конверте ttlMs {envelope.TtlMs} не совпадает с дескриптором {descriptor.TtlMs}.");
        }

        if (envelope.GeneratedAt == default)
        {
            throw Invalid($"{descriptor.Name}: в конверте не задан generatedAt.");
        }

        if (envelope.Data is null)
        {
            throw Invalid($"{descriptor.Name}: в конверте нет data.");
        }

        JsonObject? json = JsonSerializer.SerializeToNode(envelope, HookJson.Options) as JsonObject;
        if (json is null)
        {
            throw Invalid($"{descriptor.Name}: конверт не сериализуется в JSON-объект.");
        }

        ValidateJson(descriptor, json);
    }

    /// <summary>
    /// Проверяет JSON-форму конверта: неизвестные поля головы, совпадение головы с
    /// дескриптором, размер и глубину тела.
    /// </summary>
    /// <param name="descriptor">Дескриптор хука.</param>
    /// <param name="envelope">JSON-объект конверта.</param>
    /// <exception cref="HookException">Конверт нарушает правила головы.</exception>
    public static void ValidateJson(HookDescriptor descriptor, JsonObject? envelope)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (envelope is null)
        {
            throw Invalid($"{descriptor.Name}: конверт не является JSON-объектом.");
        }

        foreach (KeyValuePair<string, JsonNode?> property in envelope)
        {
            if (!HeadFields.Contains(property.Key, StringComparer.Ordinal))
            {
                throw Invalid($"{descriptor.Name}: неизвестное поле головы '{property.Key}'.");
            }
        }

        RequireString(descriptor, envelope, "hook", descriptor.Name);
        RequireString(descriptor, envelope, "owner", descriptor.Owner);
        RequireInt(descriptor, envelope, "version", descriptor.Version);
        RequireInt(descriptor, envelope, "ttlMs", descriptor.TtlMs);
        RequireString(descriptor, envelope, "mode", descriptor.Mode.ToString().ToLowerInvariant());
        RequireString(descriptor, envelope, "generatedAt", null);

        // N1 (T144 П2): снимок без seq дал бы 304 со старым телом — seq обязателен.
        if (descriptor.Mode == HookMode.Snapshot
            && (envelope["seq"] is not JsonValue seqValue
                || seqValue.GetValueKind() != System.Text.Json.JsonValueKind.Number))
        {
            throw Invalid($"{descriptor.Name}: snapshot-конверт обязан содержать целое seq.");
        }

        if (envelope["generatedAt"] is not JsonValue generatedAt ||
            !generatedAt.TryGetValue(out string? generatedAtText) ||
            !DateTimeOffset.TryParse(
                generatedAtText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out _))
        {
            throw Invalid($"{descriptor.Name}: generatedAt не разбирается как дата-время.");
        }

        if (envelope["data"] is not JsonObject data)
        {
            throw Invalid($"{descriptor.Name}: data должен быть JSON-объектом.");
        }

        int size = JsonSerializer.SerializeToUtf8Bytes(data, HookJson.Options).Length;
        if (size > MaxDataBytes)
        {
            throw Invalid($"{descriptor.Name}: data {size} байт — больше лимита {MaxDataBytes}.");
        }

        int depth = DepthOf(data);
        if (depth > MaxDataDepth)
        {
            throw Invalid($"{descriptor.Name}: глубина data {depth} — больше лимита {MaxDataDepth}.");
        }
    }

    /// <summary>Глубина вложенности JSON-узла: объект/массив — 1 + максимум по детям.</summary>
    /// <param name="node">Узел.</param>
    /// <returns>Глубина; скаляр — 0.</returns>
    public static int DepthOf(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                int objectDepth = 0;
                foreach (KeyValuePair<string, JsonNode?> property in obj)
                {
                    objectDepth = Math.Max(objectDepth, DepthOf(property.Value));
                }

                return objectDepth + 1;
            case JsonArray array:
                int arrayDepth = 0;
                foreach (JsonNode? item in array)
                {
                    arrayDepth = Math.Max(arrayDepth, DepthOf(item));
                }

                return arrayDepth + 1;
            default:
                return 0;
        }
    }

    private static void RequireString(HookDescriptor descriptor, JsonObject envelope, string field, string? expected)
    {
        if (envelope[field] is not JsonValue value || !value.TryGetValue(out string? actual))
        {
            throw Invalid($"{descriptor.Name}: поле головы '{field}' отсутствует или не строка.");
        }

        if (expected is not null && !string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw Invalid($"{descriptor.Name}: поле головы '{field}' — '{actual}', ожидалось '{expected}'.");
        }
    }

    private static void RequireInt(HookDescriptor descriptor, JsonObject envelope, string field, int expected)
    {
        if (envelope[field] is not JsonValue value || !value.TryGetValue(out int actual))
        {
            throw Invalid($"{descriptor.Name}: поле головы '{field}' отсутствует или не целое.");
        }

        if (actual != expected)
        {
            throw Invalid($"{descriptor.Name}: поле головы '{field}' — {actual}, ожидалось {expected}.");
        }
    }

    private static HookException Invalid(string message)
        => new(HookErrorCodes.InvalidEnvelope, message);
}

/// <summary>ETag конверта: стабилен для одинакового содержимого головы.</summary>
public static class HookETags
{
    /// <summary>Считает ETag по голове конверта.</summary>
    /// <param name="envelope">Конверт хука.</param>
    /// <returns>Сильный ETag в кавычках.</returns>
    public static string Of(HookEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        string canonical = string.Join(
            '|',
            envelope.Hook,
            envelope.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            envelope.Mode.ToString(),
            envelope.Seq?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            envelope.NextCursor ?? string.Empty,
            envelope.HasMore ? "1" : "0");

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"\"{Convert.ToHexString(hash, 0, 8).ToLowerInvariant()}\"";
    }
}

/// <summary>
/// Реестр хуков: дескрипторы загруженных модулей и чтение с проверками ядра.
/// </summary>
/// <remarks>
/// <para>
/// Реестр — одна из точек обмена модулей через ядро: провайдеров ядро берёт из DI
/// (<see cref="IHookProvider"/>), читателей — через keyed <see cref="IHookReader"/>,
/// который внедряется только модулям с <c>capabilities.hooks.read</c>.
/// </para>
/// <para>
/// Ответ кэшируется на <see cref="HookDescriptor.TtlMs"/>; кэш живёт в памяти реестра
/// и не переживает перезапуск хоста.
/// </para>
/// </remarks>
public sealed class HookRegistry : IHookRegistry
{
    private readonly ModulesReport _report;
    private readonly Dictionary<string, IHookProvider> _providers;
    private readonly IReadOnlyList<HookDescriptor> _descriptors;
    private readonly IReadOnlyList<string> _providerFailures;
    private readonly TimeProvider _time;
    private readonly ILogger<HookRegistry>? _logger;
    /// <summary>Предел числа записей TTL-кэша: ключ включает пользовательский ввод.</summary>
    private const int MaxCacheEntries = 512;

    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);

    /// <summary>Создаёт реестр хуков.</summary>
    /// <param name="report">Отчёт загрузки: дескрипторы модулей.</param>
    /// <param name="providers">Провайдеры хуков из DI (могут отсутствовать в тестах).</param>
    /// <param name="timeProvider">Часы для TTL-кэша; по умолчанию системные.</param>
    /// <param name="hostHooks">
    /// Дескрипторы хуков самого ядра (T144 П4: <c>system.health</c>, <c>modules.info</c>).
    /// Они объявлены не модулем, а хостом, поэтому не проходят через загрузчик.
    /// </param>
    /// <param name="logger">Логгер реестра.</param>
    /// <param name="providerFailures">
    /// Имена провайдеров, которые не создались в DI (T157). Реестр живёт без них:
    /// их хуки отвечают 503, остальные работают. Пусто — все провайдеры создались.
    /// </param>
    public HookRegistry(
        ModulesReport report,
        IEnumerable<IHookProvider>? providers = null,
        TimeProvider? timeProvider = null,
        IEnumerable<HookDescriptor>? hostHooks = null,
        ILogger<HookRegistry>? logger = null,
        IReadOnlyList<string>? providerFailures = null)
    {
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger;
        _providerFailures = providerFailures ?? Array.Empty<string>();

        _descriptors = _report.Hooks
            .Concat(hostHooks ?? Array.Empty<HookDescriptor>())
            .ToArray();
        _providers = new Dictionary<string, IHookProvider>(StringComparer.Ordinal);
        foreach (IHookProvider provider in providers ?? Array.Empty<IHookProvider>())
        {
            if (provider.HookName is { Length: > 0 } name)
            {
                _providers[name] = provider;
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HookDescriptor> Descriptors => _descriptors;

    /// <inheritdoc />
    public async ValueTask<HookEnvelope> ReadAsync(
        string hook,
        string caller,
        HookQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hook);
        ArgumentException.ThrowIfNullOrWhiteSpace(caller);
        query ??= new HookQuery();

        HookDescriptor descriptor = Descriptors.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, hook, StringComparison.Ordinal))
            ?? throw new HookException(HookErrorCodes.Unknown, $"Хук '{hook}' не объявлен загруженным модулем.");

        EnsureReaderAllowed(descriptor, caller);
        ValidateQuery(descriptor, query);

        // Модуль, упавший на жизненном цикле, не публикует данные: хук остаётся
        // объявленным (реестр строится по отчёту), но чтение честно отвечает 503,
        // а не отдаёт снимок полуработающего модуля.
        ModuleInfo? ownerModule = _report.Find(descriptor.Owner);
        if (ownerModule is { Status: ModuleLoadStatus.Failed })
        {
            throw new HookException(
                HookErrorCodes.Unavailable,
                $"Хук '{descriptor.Name}' недоступен: модуль '{descriptor.Owner}' в состоянии failed " +
                $"({ownerModule.Error}).");
        }

        int limit = Math.Clamp(query.Limit ?? descriptor.MaxLimit, 1, descriptor.MaxLimit);
        HookQuery effective = query with { Limit = limit };
        string cacheKey = string.Join(
            '\u0001',
            descriptor.Name,
            effective.Since ?? string.Empty,
            effective.Cursor ?? string.Empty,
            limit.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (!query.Force && descriptor.TtlMs > 0 && _cache.TryGetValue(cacheKey, out CacheEntry? cached))
        {
            if (cached.ExpiresAt > _time.GetUtcNow())
            {
                return cached.Envelope;
            }

            _cache.TryRemove(cacheKey, out _);
        }

        if (!_providers.TryGetValue(descriptor.Name, out IHookProvider? provider))
        {
            // T157: провайдер мог не создаться (например, модуль не смог открыть свою БД).
            // Это 503 только для хуков упавшего владельца, а не 500 для всего /api/hooks.
            string reason = _providerFailures.Count == 0
                ? "провайдер хука не зарегистрирован (ни модулем, ни хостом)"
                : $"провайдер не создался ({string.Join(", ", _providerFailures)})";
            throw new HookException(
                HookErrorCodes.Unavailable,
                $"У хука '{descriptor.Name}' нет провайдера: {reason}.");
        }

        HookEnvelope envelope = await provider.ReadAsync(effective, cancellationToken).ConfigureAwait(false);
        HookEnvelopes.Validate(descriptor, envelope);

        if (descriptor.TtlMs > 0)
        {
            // Снимок и лента кэшируются одинаково: ответ определяется параметрами запроса,
            // а свежесть ограничена ttlMs дескриптора.
            Remember(cacheKey, new CacheEntry(
                envelope,
                _time.GetUtcNow().AddMilliseconds(descriptor.TtlMs)));
        }

        _logger?.LogDebug("Хук {Hook} прочитан для {Caller}: seq={Seq}, cursor={Cursor}.",
            descriptor.Name, caller, envelope.Seq, envelope.NextCursor);
        return envelope;
    }

    /// <summary>Кладёт ответ в кэш, не давая ему расти без предела (T144 П2, N3).</summary>
    /// <remarks>
    /// Ключ включает произвольные <c>since</c>/<c>cursor</c> из запроса, поэтому без
    /// ограничения кэш — это утечка памяти от внешнего ввода. При переполнении сначала
    /// выбрасываются истёкшие записи, затем самые близкие к истечению.
    /// </remarks>
    private void Remember(string cacheKey, CacheEntry entry)
    {
        if (_cache.Count >= MaxCacheEntries)
        {
            PruneCache();
        }

        _cache[cacheKey] = entry;
    }

    private void PruneCache()
    {
        DateTimeOffset now = _time.GetUtcNow();

        foreach (KeyValuePair<string, CacheEntry> item in _cache)
        {
            if (item.Value.ExpiresAt <= now)
            {
                _cache.TryRemove(item.Key, out _);
            }
        }

        while (_cache.Count >= MaxCacheEntries)
        {
            KeyValuePair<string, CacheEntry> oldest = default;
            bool found = false;
            foreach (KeyValuePair<string, CacheEntry> item in _cache)
            {
                if (!found || item.Value.ExpiresAt < oldest.Value.ExpiresAt)
                {
                    oldest = item;
                    found = true;
                }
            }

            if (!found)
            {
                break;
            }

            _cache.TryRemove(oldest.Key, out _);
        }
    }

    /// <summary>Проверяет, что читатель указан в дескрипторе: host читает всё.</summary>
    private static void EnsureReaderAllowed(HookDescriptor descriptor, string caller)    {
        if (string.Equals(caller, HookCallers.Host, StringComparison.Ordinal))
        {
            return;
        }

        bool allowed = descriptor.Readers.Any(reader =>
            string.Equals(reader, HookCallers.Any, StringComparison.Ordinal) ||
            string.Equals(reader, caller, StringComparison.Ordinal));

        if (!allowed)
        {
            throw new HookException(
                HookErrorCodes.Forbidden,
                $"Читатель '{caller}' не указан в readers хука '{descriptor.Name}'.");
        }
    }

    /// <summary>Курсор применим только к ленте; снимку курсор не нужен.</summary>
    private static void ValidateQuery(HookDescriptor descriptor, HookQuery query)
    {
        if (query.Cursor is { Length: > 0 } cursor)
        {
            if (descriptor.Mode == HookMode.Snapshot)
            {
                throw new HookException(
                    HookErrorCodes.BadCursor,
                    $"Хук '{descriptor.Name}' — снимок: курсор не применим.");
            }

            if (cursor.Length > 512 || cursor.Any(char.IsWhiteSpace))
            {
                throw new HookException(
                    HookErrorCodes.BadCursor,
                    $"Хук '{descriptor.Name}': курсор не разбирается (пустой, длиннее 512 или с пробелами).");
            }
        }

        if (query.Cursor is { Length: 0 })
        {
            throw new HookException(HookErrorCodes.BadCursor, $"Хук '{descriptor.Name}': пустой курсор.");
        }
    }

    private sealed record CacheEntry(HookEnvelope Envelope, DateTimeOffset ExpiresAt);
}

/// <summary>
/// Создание провайдеров хуков по одному, терпимо к падению отдельного провайдера (T157).
/// </summary>
/// <remarks>
/// <para>
/// Обычный <c>GetServices&lt;IHookProvider&gt;()</c> конструирует все реализации в одном
/// перечислении: исключение из конструктора любого модуля валит создание реестра, и тогда
/// 500 отвечают ВСЕ хуки, включая хуки ядра и живых модулей (инцидент 19.11.2026 с
/// модулем obsidian: SQLite Error 14 в его конструкторе).
/// </para>
/// <para>
/// Здесь каждый дескриптор регистрации разрешается отдельно: упавший провайдер попадает
/// в список отказов, остальные продолжают работать, а хуки упавшего владельца честно
/// отвечают 503 <c>hook_unavailable</c>.
/// </para>
/// </remarks>
internal static class HookProviderResolution
{
    /// <summary>Создаёт провайдеров, не давая одному исключению обрушить остальные.</summary>
    /// <param name="provider">Контейнер хоста.</param>
    /// <param name="descriptors">Регистрации <see cref="IHookProvider"/> из DI.</param>
    /// <param name="logger">Логгер реестра (может отсутствовать).</param>
    /// <returns>Созданные провайдеры и имена тех, что не создались.</returns>
    public static (IHookProvider[] Providers, string[] Failures) Resolve(
        IServiceProvider provider,
        IReadOnlyList<ServiceDescriptor> descriptors,
        ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(descriptors);

        List<IHookProvider> providers = new(descriptors.Count);
        List<string> failures = new();

        foreach (ServiceDescriptor descriptor in descriptors)
        {
            string name = descriptor.ImplementationType?.FullName
                ?? descriptor.ImplementationInstance?.GetType().FullName
                ?? descriptor.ServiceType.FullName
                ?? "IHookProvider";
            try
            {
                object? instance = descriptor.ImplementationInstance;
                if (instance is null && descriptor.ImplementationFactory is { } factory)
                {
                    instance = factory(provider);
                }

                if (instance is null && descriptor.ImplementationType is { } implementationType)
                {
                    instance = ActivatorUtilities.GetServiceOrCreateInstance(provider, implementationType);
                }

                if (instance is IHookProvider hookProvider)
                {
                    providers.Add(hookProvider);
                }
                else if (instance is not null)
                {
                    failures.Add(name);
                    logger?.LogError(
                        "Регистрация {Provider} вернула {Type}, а не IHookProvider — провайдер не используется.",
                        name, instance.GetType().FullName);
                }
            }
            catch (Exception exception)
            {
                failures.Add(name);
                logger?.LogError(
                    exception,
                    "Провайдер хука {Provider} не создался: его хуки отвечают 503, остальные хуки работают.",
                    name);
            }
        }

        return (providers.ToArray(), failures.ToArray());
    }
}

/// <summary>
/// Читалка хуков для модуля-читателя: подставляет свой caller и проверки ядра.
/// </summary>
/// <remarks>
/// Внедряется только модулям с <c>capabilities.hooks.read</c> (keyed по id модуля).
/// Право на конкретный хук всё равно проверяет реестр по <see cref="HookDescriptor.Readers"/>:
/// объявленной возможности модуля недостаточно, владелец хука решает сам.
/// </remarks>
public sealed class HookReader : IHookReader
{
    private readonly IHookRegistry _registry;
    private readonly string _moduleId;

    /// <summary>Создаёт читалку для модуля.</summary>
    /// <param name="registry">Реестр хуков.</param>
    /// <param name="moduleId">id модуля-читателя.</param>
    public HookReader(IHookRegistry registry, string moduleId)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        _moduleId = moduleId;
    }

    /// <inheritdoc />
    public ValueTask<HookEnvelope> ReadAsync(string hook, HookQuery query, CancellationToken cancellationToken)
        => _registry.ReadAsync(hook, HookCallers.Module(_moduleId), query, cancellationToken);
}

/// <summary>Регистрация реестра хуков в DI хоста.</summary>
public static class HookServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет <see cref="IHookRegistry"/> по отчёту загрузки: дескрипторы модулей и
    /// провайдеры из контейнера.
    /// </summary>
    /// <param name="services">Коллекция сервисов хоста.</param>
    /// <param name="report">Отчёт загрузки модулей.</param>
    /// <param name="timeProvider">Часы для TTL-кэша; по умолчанию из DI или системные.</param>
    /// <param name="hostHooks">Дескрипторы хуков самого хоста; доставляются в <see cref="IHookRegistry.Descriptors"/> вместе с модульными.</param>
    /// <returns>Та же коллекция для цепочки вызовов.</returns>
    public static IServiceCollection AddHookRegistry(
        this IServiceCollection services,
        ModulesReport report,
        TimeProvider? timeProvider = null,
        IEnumerable<HookDescriptor>? hostHooks = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(report);

        // N5 (T144 П2): общий IHookRegistry модулям не отдаётся — иначе модуль мог бы
        // подставить caller=host и обойти readers. Хост получает его keyed, модули —
        // только HookReader со своим id (регистрируется в ApplyServices).
        // T157: регистрации IHookProvider создаём по одной, чтобы исключение в конструкторе
        // одного модуля не валило реестр целиком. Снимок регистраций НЕ берём здесь: хостовые
        // провайдеры (system.health, modules.info) регистрируются ПОСЛЕ AddHookRegistry
        // (`Kouki.Kagedama.Api/Program.cs`), поэтому список читается в момент создания реестра.
        IServiceCollection captured = services;
        services.TryAddSingleton(provider =>
        {
            ILogger<HookRegistry>? logger = provider.GetService<ILogger<HookRegistry>>();
            ServiceDescriptor[] providerDescriptors = captured
                .Where(descriptor => descriptor.ServiceType == typeof(IHookProvider))
                .ToArray();
            (IHookProvider[] providers, string[] failures) =
                HookProviderResolution.Resolve(provider, providerDescriptors, logger);
            return new HookRegistry(
                report,
                providers,
                timeProvider ?? provider.GetService<TimeProvider>(),
                hostHooks,
                logger,
                failures);
        });
        services.TryAddKeyedSingleton<IHookRegistry>(
            HookCallers.Host,
            (provider, _) => provider.GetRequiredService<HookRegistry>());

        return services;
    }
}
