using Kouki.Journal.Commands;
using Kouki.Mugura.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Kouki.Journal.DependencyInjection;

/// <summary>
/// Регистрация модуля журнала в общем контейнере хоста.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Добавляет команды чтения журналов и разметки.
    /// </summary>
    /// <param name="services">Контейнер хоста.</param>
    /// <remarks>
    /// <c>AddMugura</c> зовётся как страховка: реестр команд в настоящих хостах собирает
    /// композиция, и её вызов выигрывает (TryAddSingleton), а здесь остаётся пустой ход.
    /// </remarks>
    public static IServiceCollection AddJournal(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMugura(typeof(ListActionsHandler).Assembly);

        return services;
    }
}
