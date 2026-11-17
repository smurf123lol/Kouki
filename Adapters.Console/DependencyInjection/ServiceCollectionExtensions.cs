using Kouki.Shimi.ServiceAbstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kouki.Adapters.Console.DependencyInjection;

/// <summary>Регистрация консольных адаптеров окружения в <see cref="IServiceCollection"/>.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Регистрирует консольные реализации <see cref="IFileSystem"/> и <see cref="ITerminal"/>
    /// (файловая система с корневым каталогом и терминал через системную оболочку).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Использует <c>TryAddSingleton</c>, чтобы приложение могло заранее подменить адаптеры своими
    /// реализациями.
    /// </para>
    /// <para>
    /// Контексты и контекст по умолчанию этот метод не создаёт: реестр объявляет
    /// <c>AddShimiContext()</c>, а контекст по умолчанию назначает
    /// <c>KoukiHosting.InitializeKouki</c> (или <c>ConsoleContextBuilder</c>).
    /// </para>
    /// </remarks>
    public static IServiceCollection AddConsoleAdapters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IFileSystem, ConsoleFileSystem>();
        services.TryAddSingleton<ITerminal, ConsoleTerminal>();

        return services;
    }
}
