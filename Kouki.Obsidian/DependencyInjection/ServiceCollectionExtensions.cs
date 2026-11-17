using Kouki.Mugura.DependencyInjection;
using Kouki.Obsidian.Commands;
using Kouki.Shimi.Context;
using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.Obsidian.DependencyInjection;

/// <summary>Регистрация модуля Obsidian в общем DI-контейнере.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет адаптер vault, хранилище истории, контекст <c>obsidian</c> и команды модуля.
    /// </summary>
    /// <param name="services">Контейнер хоста.</param>
    /// <param name="options">Настройки vault и базы истории.</param>
    /// <returns>Контейнер для цепочки вызовов.</returns>
    /// <remarks>
    /// <para>
    /// Адаптер регистрируется и как конкретный <see cref="ObsidianFileSystem"/>, и как
    /// <see cref="IFileSystem"/>/<see cref="ITextFileSystem"/>/<see cref="IJsonFileSystem"/>:
    /// команды модуля работают с конкретным типом, а общий код хоста может взять контракт.
    /// </para>
    /// <para>
    /// <c>TryAdd</c> сохраняет реализации, которые хост зарегистрировал раньше. База модуля
    /// создаётся лениво при первом обращении к хранилищу — регистрация не трогает диск.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddObsidian(this IServiceCollection services, ObsidianOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        // Проверяем настройки сразу: пустой VaultPath — ошибка запуска, а не «тихо пишем в cwd».
        string vaultPath = options.ResolveVaultPath();
        string databasePath = options.ResolveDatabasePath();

        services.AddMugura(typeof(ObsidianListHandler).Assembly);

        services.TryAddSingleton(options);
        services.TryAddSingleton(new ObsidianFileSystem(vaultPath));
        services.TryAddSingleton<IFileSystem>(sp => sp.GetRequiredService<ObsidianFileSystem>());
        services.TryAddSingleton<ITextFileSystem>(sp => sp.GetRequiredService<ObsidianFileSystem>());
        services.TryAddSingleton<IJsonFileSystem>(sp => sp.GetRequiredService<ObsidianFileSystem>());
        services.TryAddSingleton(new ObsidianStore(databasePath));

        services.TryAddSingleton<IStateStore, InMemoryStateStore>();

        // Контекст создаётся один раз и переиспользуется и как сервис, и в реестре контекстов.
        // Отдельный holder разрывает возможный цикл «контекст → реестр → контекст».
        services.TryAddSingleton(sp => new ObsidianContextHolder(new ObsidianExecutionContext(
            sp.GetRequiredService<ObsidianFileSystem>(),
            sp.GetService<ITerminal>(),
            sp.GetService<IStateStore>(),
            sp,
            options.ResolveAuthor())));

        services.TryAddSingleton(sp => sp.GetRequiredService<ObsidianContextHolder>().Context);

        // Реестр хоста может быть зарегистрирован раньше (AddShimiContext). Тогда оборачиваем
        // его фабрику: контекст obsidian появится в реестре при первом же обращении, без
        // требования сначала разрешить конкретный ObsidianExecutionContext.
        ServiceDescriptor? hostRegistry = services.LastOrDefault(
            descriptor => descriptor.ServiceType == typeof(IContextRegistry));
        if (hostRegistry is not null)
        {
            services.Remove(hostRegistry);
            services.AddSingleton<IContextRegistry>(sp =>
            {
                IContextRegistry registry = CreateHostRegistry(sp, hostRegistry);
                registry.RegisterContext(
                    ObsidianExecutionContext.ContextName,
                    sp.GetRequiredService<ObsidianContextHolder>().Context);
                return registry;
            });
        }
        else
        {
            // Своего реестра у приложения нет: создаём минимальный вместе с контекстом obsidian.
            services.AddSingleton<IContextRegistry>(sp =>
            {
                var registry = new ContextRegistry();
                registry.RegisterContext(
                    ObsidianExecutionContext.ContextName,
                    sp.GetRequiredService<ObsidianContextHolder>().Context);
                return registry;
            });
        }

        return services;
    }

    private static IContextRegistry CreateHostRegistry(IServiceProvider provider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IContextRegistry instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return (IContextRegistry)descriptor.ImplementationFactory(provider);
        }

        if (descriptor.ImplementationType is not null)
        {
            return (IContextRegistry)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType);
        }

        throw new InvalidOperationException(
            "Регистрация IContextRegistry хоста не содержит реализации: обернуть нечего.");
    }
}

/// <summary>Один экземпляр контекста Obsidian на контейнер, без цикла с реестром контекстов.</summary>
internal sealed class ObsidianContextHolder
{
    public ObsidianContextHolder(ObsidianExecutionContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public ObsidianExecutionContext Context { get; }
}
