using Kouki.Kagedama.Contracts.Modules;
using Kouki.Mugura.Dispatcher;
using Kouki.Mugura.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.PluginHost;

/// <summary>
/// Владелец команд по отчёту загрузки: сборка хендлера → id модуля.
/// </summary>
/// <remarks>
/// Сборки, которых нет в отчёте, принадлежат хосту: команды ядра и тестовые сборки
/// (например, <c>ping</c>) остаются доступны из любого места — гейт проверяет только
/// межмодульные вызовы.
/// </remarks>
public sealed class CommandCallOwnerResolver : ICommandCallOwnerResolver
{
    private readonly ModulesReport _report;

    /// <summary>Создаёт резолвер по отчёту загрузки.</summary>
    /// <param name="report">Отчёт загрузки модулей.</param>
    public CommandCallOwnerResolver(ModulesReport report)
    {
        _report = report ?? throw new ArgumentNullException(nameof(report));
    }

    /// <inheritdoc />
    public string OwnerOf(Type handlerType)
    {
        ArgumentNullException.ThrowIfNull(handlerType);

        return _report.AssemblyOwners.TryGetValue(handlerType.Assembly, out string? moduleId)
            ? moduleId
            : CommandCallScope.DefaultCaller;
    }
}

/// <summary>
/// Гейт доступа к командам: политика <see cref="ICommandAccessPolicy"/> поверх отчёта загрузки.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>хост (<c>host</c>) вызывает всё — он и есть точка входа;</item>
/// <item>владелец вызывает свои команды;</item>
/// <item>чужой модуль — только команды с эффективной поверхностью <see cref="CommandSurfaces.Public"/>,
/// где эффективность = объявленное атрибутом, суженное <c>module.json.surfaces</c>;</item>
/// <item>модуль, не найденный в отчёте, считается хостом только если он сам не заявлен
/// владельцем — иначе fail-closed.</item>
/// </list>
/// </remarks>
public sealed class CommandAccessGuard : ICommandCallGuard
{
    private readonly ICommandAccessPolicy _policy;
    private readonly ICommandCallOwnerResolver _owners;
    private readonly ModulesReport _report;

    /// <summary>Создаёт гейт.</summary>
    /// <param name="policy">Политика доступа из контрактов.</param>
    /// <param name="owners">Резолвер владельцев команд.</param>
    /// <param name="report">Отчёт загрузки: ограничения поверхностей из манифестов.</param>
    public CommandAccessGuard(
        ICommandAccessPolicy policy,
        ICommandCallOwnerResolver owners,
        ModulesReport report)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        _report = report ?? throw new ArgumentNullException(nameof(report));
    }

    /// <inheritdoc />
    public bool IsAllowed(CommandEntry entry, string callerModuleId, string ownerModuleId, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(callerModuleId);

        reason = null;

        // Владелец в отчёте не нашёлся (хостовая команда) — её вызывают все: это ядро,
        // а не межмодульная граница.
        string owner = string.IsNullOrWhiteSpace(ownerModuleId) ? _owners.OwnerOf(entry.HandlerType) : ownerModuleId;

        // Failed-модуль остаётся владельцем своих сборок (AssemblyOwners не фильтрует
        // по статусу), но его команды не исполняются никем: иначе упавший на старте
        // модуль продолжал бы отвечать через /api/command и общий реестр.
        ModuleInfo? ownerInfo = _report.Find(owner);
        if (ownerInfo is { Status: ModuleLoadStatus.Failed })
        {
            reason = $"Команда '{entry.Name}' недоступна: модуль '{owner}' в состоянии failed " +
                     $"({ownerInfo.Error}).";
            return false;
        }

        if (string.Equals(callerModuleId, CommandCallScope.DefaultCaller, StringComparison.Ordinal)
            || string.Equals(callerModuleId, owner, StringComparison.Ordinal))
        {
            return true;
        }

        CommandSurfaces declared = CommandSurfaceCatalog.GetSurfaces(entry.HandlerType);
        CommandSurfaces effective = ModuleSurfacePolicy.Effective(
            declared,
            _report.ManifestSurfacesOf(entry.HandlerType.Assembly));

        if (_policy.IsCallable(effective, callerModuleId, owner))
        {
            return true;
        }

        reason = $"Команда '{entry.Name}' недоступна модулю '{callerModuleId}': " +
                 "её поверхность не открыта чужим модулям (нужен Public).";
        return false;
    }
}

/// <summary>Регистрация гейтов доступа к командам в DI хоста (T144 П2).</summary>
public static class CommandGuardServiceCollectionExtensions
{
    /// <summary>
    /// Подключает политику <see cref="ICommandAccessPolicy"/> к роутеру: владелец команд
    /// и сам гейт. Вызывается хостами после <c>AddKoukiCore</c>, до построения провайдера.
    /// </summary>
    /// <param name="services">Коллекция сервисов хоста.</param>
    /// <param name="report">Отчёт загрузки модулей.</param>
    /// <returns>Та же коллекция для цепочки вызовов.</returns>
    public static IServiceCollection AddCommandGuards(this IServiceCollection services, ModulesReport report)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(report);

        services.TryAddSingleton<ICommandAccessPolicy, DefaultCommandAccessPolicy>();
        services.TryAddSingleton<ICommandCallOwnerResolver>(new CommandCallOwnerResolver(report));
        services.TryAddSingleton<ICommandCallGuard>(provider => new CommandAccessGuard(
            provider.GetRequiredService<ICommandAccessPolicy>(),
            provider.GetRequiredService<ICommandCallOwnerResolver>(),
            report));

        return services;
    }
}
